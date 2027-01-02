using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Npgsql;
using NestStay.Domain;
using NestStay.Infrastructure;
public class SqlFixture:WebApplicationFactory<Program>{
 readonly string name="NestStay_Tests_"+Guid.NewGuid().ToString("N");
 readonly string files=Path.Combine(Path.GetTempPath(),"neststay-test-files");
 bool copied;
 // Each test class instance owns a database. Remove it afterwards so runs leave nothing behind.
 protected override void Dispose(bool disposing){
  if(disposing)try{using var scope=Services.CreateScope();scope.ServiceProvider.GetRequiredService<NestStayDbContext>().Database.EnsureDeleted();}catch(Exception error){Console.WriteLine("Test database was not removed: "+error.Message);}
  base.Dispose(disposing);
 }
 protected override void ConfigureWebHost(IWebHostBuilder b){
 b.UseSetting("Automation:Enabled","false");
 b.UseSetting("Storage:LocalRoot",files);
 if(Environment.GetEnvironmentVariable("NESTSTAY_TEST_PROVIDER")!="SqlServer"){
  var pg=new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("NESTSTAY_TEST_CONNECTION")??"Host=127.0.0.1;Port=55432;Username=postgres;Password=localtest;Database=postgres");
  if(pg.Host is not ("localhost" or "127.0.0.1"))throw new Exception("Local PostgreSQL required for integration tests");
  pg.Database=name.ToLowerInvariant();
  // With one connection, a request that holds it and asks for a second one waits until it fails. Production uses a small pool.
  if(int.TryParse(Environment.GetEnvironmentVariable("NESTSTAY_TEST_POOL"),out var pool)){pg.MaxPoolSize=pool;pg.Timeout=20;}
  // A copy of an already migrated, empty database, when the script made one. Migrating again for every test takes most of the time.
  if(Environment.GetEnvironmentVariable("NESTSTAY_TEST_TEMPLATE")is{Length:>0}template&&!copied){
   copied=true;
   var server=new NpgsqlConnectionStringBuilder(pg.ConnectionString){Database="postgres"};
   using var connection=new NpgsqlConnection(server.ConnectionString);connection.Open();
   using var copy=new NpgsqlCommand($"CREATE DATABASE \"{pg.Database}\" TEMPLATE \"{template}\"",connection){CommandTimeout=120};copy.ExecuteNonQuery();
  }
  b.UseEnvironment("Development").UseSetting("Database:Provider","PostgreSQL").UseSetting("ConnectionStrings:Default",pg.ConnectionString);
  return;
 }
 var sql=new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("ConnectionStrings__Default")??throw new Exception("Supply local SQL Server connection"));
 if(!new[]{"localhost,1433","localhost","127.0.0.1,1433"}.Contains(sql.DataSource,StringComparer.OrdinalIgnoreCase))throw new Exception("Local SQL Server required");
 sql.InitialCatalog=name;
 b.UseEnvironment("Development").UseSetting("Database:Provider","SqlServer").UseSetting("ConnectionStrings:Default",sql.ConnectionString);
 }
}
public partial class Workflows : IDisposable {
 readonly SqlFixture api = new();
 sealed class TestMailbox : HttpMessageHandler
 {
     public string Text { get; private set; } = "";
     public List<string> Texts { get; } = new();
     public string Recipient { get; private set; } = "";
     protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
     {
         var payload = await request.Content!.ReadFromJsonAsync<JsonObject>(ct);
         Text = payload!["text"]!.ToString();
         Texts.Add(Text);
         Recipient = payload["to"]!.AsArray()[0]!.ToString();
         return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
     }
 }

 [Fact]
 public async Task OwnerSignupAndEmailRecovery()
 {
     var mailbox = new TestMailbox();
     using var server = api.WithWebHostBuilder(builder => builder
         .UseSetting("Mail:ApiKey", "fake")
         .UseSetting("Mail:From", "test@example.com")
         .UseSetting("Cors:AllowedOrigin", "https://portal.example.com")
         .ConfigureServices(services => services.AddHttpClient("mail").ConfigurePrimaryHttpMessageHandler(() => mailbox)));
     using var http = server.CreateClient();
     var email = $"signup-{Guid.NewGuid():N}@example.com";
     var password = "Original@1234";
     var signup = new { name = "Test Owner", workspace = "Test PG", email, password };
    var signupResponse = await http.PostAsJsonAsync("/api/auth/signup", signup);
    Assert.Equal(202, (int)signupResponse.StatusCode);
    await Until(() => mailbox.Texts.Any(text => text.Contains("#signup=")), "sign-up message is sent");
    var signupLink = mailbox.Texts.Single(text => text.Contains("#signup=")).Split('\n').Single(line => line.StartsWith("https://portal.example.com/#signup="));
    var signupToken = Uri.UnescapeDataString(signupLink["https://portal.example.com/#signup=".Length..].Trim());
    Assert.Equal(200, (int)(await http.PostAsJsonAsync("/api/auth/signup/confirm", new { token = signupToken, password })).StatusCode);
     var login = await http.PostAsJsonAsync("/api/auth/login", new { email, password });
     var session = await login.Content.ReadFromJsonAsync<JsonObject>();
     http.DefaultRequestHeaders.Authorization = new("Bearer", session!["accessToken"]!.ToString());
     var dashboard = await http.GetFromJsonAsync<JsonObject>("/api/dashboard");
     Assert.Equal(0, dashboard!["residents"]?.GetValue<int>() ?? dashboard["activeResidents"]!.GetValue<int>());
     (await http.PostAsJsonAsync("/api/auth/forgot-password", new { email })).EnsureSuccessStatusCode();
    await Until(() => mailbox.Texts.Any(text => text.Contains("#reset=")), "password reset message is sent");
    var link = mailbox.Texts.Last(text => text.Contains("#reset=")).Split('\n').Single(line => line.StartsWith("https://portal.example.com/#reset="));
     var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(link).Fragment[1..]);
     var reset = new { id = int.Parse(query["id"].ToString()), token = query["reset"].ToString(), password = "Updated@1234" };
     (await http.PostAsJsonAsync("/api/auth/reset-password", reset)).EnsureSuccessStatusCode();
     Assert.Equal(401, (int)(await http.GetAsync("/api/auth/me")).StatusCode);
     Assert.Equal(400, (int)(await http.PostAsJsonAsync("/api/auth/reset-password", reset)).StatusCode);
     Assert.Equal(401, (int)(await http.PostAsJsonAsync("/api/auth/login", new { email, password })).StatusCode);
     (await http.PostAsJsonAsync("/api/auth/login", new { email, reset.password })).EnsureSuccessStatusCode();
 }

 [Fact]
 public async Task OwnerEmailsTemporaryResidentCredentialsForAdmissionAndReset()
 {
     var mailbox = new TestMailbox();
     using var server = api.WithWebHostBuilder(builder => builder
         .UseSetting("Mail:ApiKey", "fake")
         .UseSetting("Mail:From", "test@example.com")
         .UseSetting("Cors:AllowedOrigin", "https://portal.example.com")
         .ConfigureServices(services => services.AddHttpClient("mail").ConfigurePrimaryHttpMessageHandler(() => mailbox)));
     using var owner = server.CreateClient();
     var ownerLogin = await owner.PostAsJsonAsync("/api/auth/login", new
     {
         email = "owner@neststay.local",
         password = "NestStay@123"
     });
     ownerLogin.EnsureSuccessStatusCode();
     var ownerSession = await ownerLogin.Content.ReadFromJsonAsync<JsonObject>();
     owner.DefaultRequestHeaders.Authorization = new("Bearer", ownerSession!["accessToken"]!.ToString());

     var propertyResponse = await owner.PostAsJsonAsync("/api/properties", new
     {
         name = "Portal test " + Guid.NewGuid().ToString("N"),
         location = "Hyderabad"
     });
     propertyResponse.EnsureSuccessStatusCode();
     var property = await propertyResponse.Content.ReadFromJsonAsync<JsonObject>();
     var roomResponse = await owner.PostAsJsonAsync("/api/rooms", new
     {
         propertyId = property!["id"]!.GetValue<int>(),
         number = "T-" + Guid.NewGuid().ToString("N")[..8],
         floor = 1,
         capacity = 2,
         rent = 1000,
         isAc = false
     });
     roomResponse.EnsureSuccessStatusCode();
     var room = await roomResponse.Content.ReadFromJsonAsync<JsonObject>();
     var email = $"resident-{Guid.NewGuid():N}@example.test";
     var admissionResponse = await owner.PostAsJsonAsync("/api/residents", new
     {
         name = "Portal Test Resident",
         phone = "9876543210",
         email,
         roomId = room!["id"]!.GetValue<int>(),
         bed = 1,
         joinedOn = DateTime.UtcNow.AddMinutes(330).ToString("yyyy-MM-dd"),
         rent = 1000,
         deposit = 1500,
         portalEnabled = true
     });
     Assert.Equal(System.Net.HttpStatusCode.Created, admissionResponse.StatusCode);
     var admission = await admissionResponse.Content.ReadFromJsonAsync<JsonObject>();
     Assert.True(admission!["emailSent"]!.GetValue<bool>());
     Assert.False(admission.ContainsKey("temporaryPassword"));
     Assert.Equal(email, mailbox.Recipient);
     var initialPassword = MailPassword(mailbox.Text);

     using var resident = server.CreateClient();
     var initialLogin = await resident.PostAsJsonAsync("/api/auth/login", new { email, password = initialPassword });
     initialLogin.EnsureSuccessStatusCode();
     var initialSession = await initialLogin.Content.ReadFromJsonAsync<JsonObject>();
     resident.DefaultRequestHeaders.Authorization = new("Bearer", initialSession!["accessToken"]!.ToString());
     Assert.True((await resident.GetFromJsonAsync<JsonObject>("/api/auth/me"))!["mustChangePassword"]!.GetValue<bool>());

     var residentId = admission["id"]!.GetValue<int>();
     var resetResponse = await owner.PostAsJsonAsync($"/api/residents/{residentId}/portal", new { enabled = true });
     resetResponse.EnsureSuccessStatusCode();
     var reset = await resetResponse.Content.ReadFromJsonAsync<JsonObject>();
     Assert.True(reset!["emailSent"]!.GetValue<bool>());
     Assert.Equal(2, mailbox.Texts.Count);
     var resetPassword = MailPassword(mailbox.Texts[1]);
     Assert.NotEqual(initialPassword, resetPassword);
     Assert.Equal(System.Net.HttpStatusCode.Unauthorized,
         (await resident.PostAsJsonAsync("/api/auth/login", new { email, password = initialPassword })).StatusCode);
     resident.DefaultRequestHeaders.Authorization = null;
     var resetLogin = await resident.PostAsJsonAsync("/api/auth/login", new { email, password = resetPassword });
     resetLogin.EnsureSuccessStatusCode();
     var resetSession = await resetLogin.Content.ReadFromJsonAsync<JsonObject>();
     resident.DefaultRequestHeaders.Authorization = new("Bearer", resetSession!["accessToken"]!.ToString());
     Assert.True((await resident.GetFromJsonAsync<JsonObject>("/api/auth/me"))!["mustChangePassword"]!.GetValue<bool>());
 }

 static string MailPassword(string text) =>
     text.Split('\n').Single(line => line.StartsWith("Temporary password: ", StringComparison.Ordinal))
         ["Temporary password: ".Length..].Trim();

 [Fact] public async Task ResidentDocumentsPrivateLifecycle()
 {
  await Login();
  var resident = (await Call("residents")).AsArray().Single(r => r!["email"]!.ToString() == "resident@neststay.local");
  var pdf = new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\nNestStay test\n"));
  pdf.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
  using var form = new MultipartFormDataContent(); form.Add(pdf, "file", "identity.pdf"); form.Add(new StringContent("Identity"), "documentType");
  var upload = await client.PostAsync($"/api/resident-documents/resident/{resident!["id"]}", form);
  Assert.Equal(201, (int)upload.StatusCode); var uploaded = await upload.Content.ReadFromJsonAsync<JsonObject>();
  var list = await Call($"resident-documents/resident/{resident["id"]}"); Assert.Single(list.AsArray());
  var download = await client.GetAsync($"/api/resident-documents/{uploaded!["id"]}/download"); Assert.Equal(200, (int)download.StatusCode); Assert.Equal("application/pdf", download.Content.Headers.ContentType!.MediaType);
  await Call($"resident-documents/{uploaded["id"]}/verify", new { status = "Verified", notes = "Matched" }, 200, "PATCH");
  var replacement = new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\nreplacement\n")); replacement.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
  using var form2 = new MultipartFormDataContent(); form2.Add(replacement, "file", "identity-2.pdf"); form2.Add(new StringContent("Identity"), "documentType");
  Assert.Equal(201, (int)(await client.PostAsync($"/api/resident-documents/resident/{resident["id"]}", form2)).StatusCode);
  Assert.Equal(2, (await Call($"resident-documents/resident/{resident["id"]}")).AsArray().Count);
  using var invalid = new MultipartFormDataContent(); var fake = new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes("not a pdf")); fake.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf"); invalid.Add(fake, "file", "fake.pdf"); invalid.Add(new StringContent("Supporting"), "documentType"); Assert.Equal(400, (int)(await client.PostAsync($"/api/resident-documents/resident/{resident["id"]}", invalid)).StatusCode);
  using var oversized = new MultipartFormDataContent(); var large = new ByteArrayContent(new byte[10 * 1024 * 1024 + 1]); large.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf"); oversized.Add(large, "file", "large.pdf"); oversized.Add(new StringContent("Supporting"), "documentType"); Assert.Equal(400, (int)(await client.PostAsync($"/api/resident-documents/resident/{resident["id"]}", oversized)).StatusCode);
 }

 HttpClient client;
 public Workflows() => client = api.CreateClient();
 public void Dispose() { client.Dispose(); api.Dispose(); }
 static string today=>DateTime.UtcNow.AddMinutes(330).ToString("yyyy-MM-dd");
 async Task<JsonNode> Call(string path,object? body=null,int code=200,string? method=null){
 var res=await client.SendAsync(new HttpRequestMessage(new HttpMethod(method??(body==null?"GET":"POST")),"/api/"+path){Content=body==null?null:JsonContent.Create(body)});
 Assert.True((int)res.StatusCode==code,$"{path} expected {code} got {res.StatusCode}");
 return code>=400||code==204?new JsonObject():JsonNode.Parse(await res.Content.ReadAsStringAsync())!;
 }
 async Task<string> Login(string email="owner@neststay.local"){
 var j=await Call("auth/login",new{email,password="NestStay@123"});
 client.DefaultRequestHeaders.Authorization=new("Bearer",j["accessToken"]!.ToString());
 return j["refreshToken"]!.ToString();
 }
 [Fact]public async Task ResidentPortal(){
 var auth=await Call("auth/login",new{email="resident@neststay.local",password="Resident@123"});
 Assert.Equal("Resident",auth["user"]!["role"]!.ToString());
 client.DefaultRequestHeaders.Authorization=new("Bearer",auth["accessToken"]!.ToString());
 var me=await Call("auth/me");Assert.True((bool)me["mustChangePassword"]!);
 await Call("resident/dashboard",null,403);await Call("notifications",null,403);
 await Call("auth/change-password",new{currentPassword="Resident@123",newPassword="ResidentChanged@123"},204);
 await Call("resident/dashboard");await Call("dashboard",null,403);await Call("residents",null,403);await Call("admin/audit",null,403);
 var complaint=await Call("resident/requests/complaints",new{data=new{subject="Tap leak",priority="High",details="Bathroom"}},201);
 Assert.Equal("complaints",(await Call("resident/dashboard"))["complaints"]![0]!["module"]!.ToString());
 await Call("resident/requests/laundry",new{data=new{subject="Laundry",date=today,details="Pick up"}},201);
 await Call("resident/requests/vacating",new{data=new{date=DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd"),details="Moving"}},201);
 var rooms=(await Call("resident/transfer-rooms")).AsArray();var target=rooms.First(x=>(int)x!["available"]!>0);
 await Call("resident/transfer-requests",new{roomId=(int)target!["id"]!,bed=3,reason="Closer to office"},201);
 var own=(await Call("resident/dashboard"))["transfers"]!.AsArray();Assert.NotEmpty(own);
 }
 [Fact]public async Task Anonymous()=>await Call("properties",null,401);
 [Fact]
 public async Task UpgradeRetainsExistingBed()
 {
     using var scope = api.Services.CreateScope();
     var source = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
     var options = new DbContextOptionsBuilder<NestStayDbContext>();
     string database = "neststay_upgrade_" + Guid.NewGuid().ToString("N");
     if (source.Database.IsNpgsql())
     {
         var pg = new NpgsqlConnectionStringBuilder(source.Database.GetConnectionString()) { Database = database };
         options.UseNpgsql(pg.ConnectionString, sql => sql.MigrationsAssembly("NestStay.PostgresMigrations"));
     }
     else
     {
         var sql = new SqlConnectionStringBuilder(source.Database.GetConnectionString()) { InitialCatalog = database };
         options.UseSqlServer(sql.ConnectionString);
     }
     await using var db = new NestStayDbContext(options.Options,
         scope.ServiceProvider.GetRequiredService<NestStay.Application.ITenantContext>());
     try {
     await db.Database.MigrateAsync(source.Database.IsNpgsql() ? "InitialPostgres" : "ResidentPortal");
     await db.Database.ExecuteSqlInterpolatedAsync($"""
         INSERT INTO "Properties" ("Name", "Location", "Gender", "TenantId", "IsArchived")
             VALUES ('Court', 'City', 'Co-living', 1, {false});
         INSERT INTO "Rooms" ("Number", "Floor", "PropertyId", "Capacity", "Rent", "IsAc", "TenantId", "IsArchived")
             VALUES ('101', 1, 1, 3, 9000, {true}, 1, {false});
         INSERT INTO "Residents" ("Name", "Phone", "RoomId", "Bed", "JoinedOn", "Rent", "Deposit", "Status",
             "Organization", "EmergencyContact", "Damage", "ApplyRent", "Refund", "TenantId")
             VALUES ('Current resident', '9000000000', 1, 2, '2025-01-01', 9000, 15000, 'Active', '', '', 0, 0, 0, 1);
         INSERT INTO "Records" ("Module", "ResidentId", "DataJson", "Status", "RecordDate", "TenantId")
             VALUES ('complaints', 1, {"{}"}, 'Open', '2025-01-01', 1);
         """);
     await db.Database.MigrateAsync();
     var resident = await db.Residents.IgnoreQueryFilters().SingleAsync();
     Assert.Equal(2, resident.Bed);
     Assert.Equal(15000m, resident.Deposit);
     Assert.Equal(1, (await db.Records.IgnoreQueryFilters().SingleAsync()).PropertyId);
     var room = await db.Rooms.IgnoreQueryFilters().SingleAsync();
     Assert.Equal(room.Id, resident.RoomId);
     Assert.Equal("Auto", room.Layout);
     var entry = await db.BedEvents.IgnoreQueryFilters().SingleAsync();
     Assert.Equal(resident.Id, entry.ResidentId);
     Assert.Equal(resident.Bed, entry.Bed);
     } finally { await db.Database.EnsureDeletedAsync(); }
 }
 [Fact]
 public async Task FloorPlanLifecycle()
 {
     // Keep the financial assertions independent of the shared demo tenant.
     const string email = "beds@example.test";
     await Call("auth/signup", new { name="Owner", workspace="Garden", email, password="NestStay@123" }, 204);
     await Login(email);
     int propertyId = (int)(await Call("properties", new { name="Garden", location="City" }, 201))["id"]!;
     var room = new { propertyId, number="301", floor=3, capacity=6, rent=5000, isAc=true };
     int roomId = (int)(await Call("rooms", room, 201))["id"]!;
     var admission = new { name="Guest", phone="1234567890", roomId, bed=1, joinedOn=today, deposit=5000 };
     var attempts = await Task.WhenAll(Enumerable.Range(0,2)
         .Select(_ => client.PostAsJsonAsync("/api/residents", admission)));
     Assert.Equal(new[] { 201,409 }, attempts.Select(x => (int)x.StatusCode).Order().ToArray());
     var created = await attempts.Single(x => x.IsSuccessStatusCode).Content.ReadFromJsonAsync<JsonNode>();
     var id = (int)created!["id"]!;
     var transferRequest = await Call("records/transfers", new
     {
         residentId = id,
         data = new { roomId=roomId.ToString(), bed="2", reason="More light" }
     }, 201);
     var changes = new[] { "Maintenance", "Inactive", "Reserved" };
     for (int i=0; i<changes.Length; i++)
     {
         int bed = i+2;
         await Call($"rooms/{roomId}/beds/{bed}", new { status=changes[i], note="Test", previousStatus="Available", previousNote="" },204,"PUT");
         await Call("residents", admission with { bed = bed },409);
         await Call($"residents/{id}/transfer", new { roomId,bed,rent=5000 },409);
     }
     await Call("records/transfers/" + transferRequest["id"],new { status="Approved" },409,"PATCH");
     await Call($"rooms/{roomId}/beds/4",new { status="Available", note="", previousStatus="Reserved", previousNote="Old" },409,"PUT");
     await Call($"admin/rooms/{roomId}",room with { capacity=3 },409,"PATCH");
     await Call($"admin/rooms/{roomId}",new { propertyId, number="302", floor=4, capacity=6, rent=5500,
         isAc=true, side="North", position=2, layout="Paired", amenities="WiFi", photos=new[]{"https://example.test/room.jpg"} },200,"PATCH");
     var dashboard = await Call("dashboard");
     var plan = dashboard["floorPlan"]!;
     Assert.Equal(2,(int)dashboard["available"]!);
     Assert.Equal(16.7m,(decimal)dashboard["occupancy"]!);
     Assert.Equal(5000,(decimal)plan["expectedRent"]!);
     Assert.Equal(5000,(decimal)plan["outstanding"]!);
     Assert.Equal(2, (int)(await Call("rooms"))[0]!["available"]!);
     Assert.Equal("North",plan["rooms"]![0]!["side"]!.ToString());
     Assert.Equal(id,(int)plan["rooms"]![0]!["beds"]![0]!["residentId"]!);
     var departure = DateTime.UtcNow.AddDays(10).ToString("yyyy-MM-dd");
     await Call($"residents/{id}/stay",new { expectedVacating=departure },204,"PATCH");
     Assert.Equal(departure,(await Call($"residents/{id}/stay"))["expectedVacating"]!.ToString());
     await Call($"rooms/{roomId}/beds/4",new { status="Available", note="", previousStatus="Reserved", previousNote="Test" },204,"PUT");
     await Call($"residents/{id}/transfer",new {roomId,bed=4,rent=5500});
     await Call($"residents/{id}/checkout",new { checkoutDate=today, applyRent=5000,refund=0 });
     Assert.Equal(4,(int)(await Call("dashboard"))["available"]!);
     var history = await Call($"rooms/{roomId}/history");
     Assert.Equal("Checked out", history[0]!["action"]!.ToString());
     Assert.Equal(8, history.AsArray().Count);
     Assert.NotEmpty((await Call("admin/audit?module=rooms"))["items"]!.AsArray());
     var race = await Task.WhenAll(
         client.PostAsJsonAsync("/api/residents",admission),
         client.PutAsJsonAsync($"/api/rooms/{roomId}/beds/1", new { status="Reserved", note="Hold", previousStatus="Available", previousNote="" }));
     Assert.Single(race, x => x.IsSuccessStatusCode);
     Assert.Single(race, x => (int)x.StatusCode == 409);
     await Login();
     await Call($"rooms/{roomId}/history",null,404);
     await Call($"residents/{id}/stay",null,404);
     await Call($"rooms/{roomId}/beds/5", new { status="Inactive", note="", previousStatus="Available", previousNote="" },404,"PUT");
     Assert.DoesNotContain((await Call("dashboard"))["floorPlan"]!["rooms"]!.AsArray(), x => (int)x!["id"]! == roomId);
 }
 [Fact]public async Task ResidentPortalAndIsolation(){
 var response=await client.PostAsJsonAsync("/api/auth/login",new{email="resident@neststay.local",password="Resident@123"});
 if(response.StatusCode==System.Net.HttpStatusCode.Unauthorized)response=await client.PostAsJsonAsync("/api/auth/login",new{email="resident@neststay.local",password="ResidentChanged@123"});
 Assert.Equal(System.Net.HttpStatusCode.OK,response.StatusCode);
 var auth=await response.Content.ReadFromJsonAsync<JsonNode>();client.DefaultRequestHeaders.Authorization=new("Bearer",auth!["accessToken"]!.ToString());
 Assert.Equal("Resident",(await Call("auth/me"))["role"]!.ToString());
 await Call("rooms/1/history",null,403);
 await Call("residents/1/stay",null,403);
 await Call("rooms/1/beds/2",new { status="Inactive",note="",previousStatus="Available",previousNote="" },403,"PUT");
 await Call("dashboard",null,403);await Call("residents",null,403);await Call("admin/audit",null,403);
 if((bool)auth["user"]!["mustChangePassword"]!)await Call("resident/dashboard",null,403);
 }
 [Fact]public async Task Rotation(){
 var refreshToken=await Login();await Call("auth/me");
 var next=await Call("auth/refresh",new{refreshToken});
 await Call("auth/refresh",new{refreshToken},401);
 var body=new{refreshToken=next["refreshToken"]!.ToString()};
 await Call("auth/logout",body,204);await Call("auth/refresh",body,401);}
 [Fact]public async Task Isolation(){
 await Login();
 var id=(await Call("properties",new{name="Isolation",location="Kondapur",gender="Men"},201))["id"];
 Assert.NotEmpty((await Call("admin/audit?action=Create"))["items"]!.AsArray());
 using var scope=api.Services.CreateScope();
 var db=scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
 var t=new Tenant{Name="Other",Slug="other"};db.Tenants.Add(t);await db.SaveChangesAsync();
 var users=scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
 foreach(var role in new[]{"Owner","Resident"}){
 var email=role+"@other.local";
 Assert.True((await users.CreateAsync(new AppUser{Email=email,UserName=email,TenantId=t.Id,Role=role},"NestStay@123")).Succeeded);
 if(role=="Resident"){await Call("auth/login",new{email,password="NestStay@123"},401);continue;}
 await NestStay.Api.Modules.Saas.SaasSetup.Prepare(db);
 await Login(email);
 Assert.Empty((await Call("admin/audit"))["items"]!.AsArray());
 Assert.Empty((await Call("properties")).AsArray());
 await Call("admin/properties/"+id,new{name="Wrong",location="X",gender="Men"},404,"PATCH");
 }}
 [Fact]public async Task ManagerPropertyIsolation(){
 await Login();
 var me=await Call("auth/me");
 var p=await Call("properties",new{name="Assigned "+Guid.NewGuid(),location="Hyderabad",gender="Men"},201);
 var hidden=await Call("properties",new{name="Hidden "+Guid.NewGuid(),location="Hyderabad",gender="Men"},201);
 var email="manager-"+Guid.NewGuid()+"@example.test";
 var manager=await Call("staff-access",new{name="Property Manager",email,temporaryPassword="NestStay@123"},201);
 var managerId=(int)manager["id"]!;
 await Login(email);
 await Call("properties",null,403);
 await Call("auth/change-password",new{currentPassword="NestStay@123",newPassword="ManagerChanged@123"},204);
 Assert.Empty((await Call("properties")).AsArray());
 await Call("staff-access",null,403);
 await Login();
 await Call($"staff-access/{managerId}/properties",new[]{(int)p["id"]!},204,"PUT");
 var auth=await Call("auth/login",new{email,password="ManagerChanged@123"});
 client.DefaultRequestHeaders.Authorization=new("Bearer",auth["accessToken"]!.ToString());
 var visible=(await Call("properties")).AsArray();
 Assert.Single(visible);Assert.Equal((int)p["id"]!,(int)visible[0]!["id"]!);
 Assert.Equal(1,(int)(await Call("dashboard"))["properties"]!);
 await Call("admin/properties/"+hidden["id"],new{name="Denied",location="X",gender="Men"},404,"PATCH");
 await Login();
 await Call($"staff-access/{managerId}/properties",Array.Empty<int>(),204,"PUT");
 client.DefaultRequestHeaders.Authorization=new("Bearer",auth["accessToken"]!.ToString());
 Assert.Empty((await Call("properties")).AsArray());
 }
 [Theory]
 [InlineData("Accountant","electricity,expenses","expenses")]
 [InlineData("Receptionist","bookings,visitors,complaints,laundry","bookings")]
 [InlineData("SecurityStaff","visitors","visitors")]
 [InlineData("HousekeepingStaff","housekeeping,laundry","housekeeping")]
 [InlineData("KitchenManager","menu,inventory","menu")]
 [InlineData("MaintenanceStaff","complaints,inventory","complaints")]
 [InlineData("Warden","complaints,visitors,incidents,housekeeping,laundry,parcels","visitors")]
 public async Task DepartmentAccess(string role,string allowed,string module){
 await Login();
 var ownerToken=client.DefaultRequestHeaders.Authorization;
 var property=await Call("properties",new{name="Role "+Guid.NewGuid(),location="Hyderabad",gender="Men"},201);
 var hidden=await Call("properties",new{name="Hidden "+Guid.NewGuid(),location="Hyderabad",gender="Men"},201);
 var email="staff-"+Guid.NewGuid()+"@example.test";
 var account=await Call("staff-access",new{name="Department staff",email,temporaryPassword="NestStay@123",role},201);
 var uid=(int)account["id"]!;var pid=(int)property["id"]!;
 await Call($"staff-access/{uid}/properties",new[]{pid},204,"PUT");
 var catalog=(await Call("catalog"))[module]!;
 var fields=catalog["fields"]!.AsArray().ToDictionary(f=>f!.ToString(),f=>f!.ToString() switch {"date"=>today,"amount" or "quantity" or "previous" or "current" or "rate"=>"1","priority"=>"High",_=>"Test"});
 var blocked=await Call("records/"+module,new{propertyId=(int)hidden["id"]!,data=fields},201);
 var otherEmail="other-"+Guid.NewGuid()+"@example.test";
 await Call("auth/signup",new{name="Other Owner",workspace="Other tenant",email=otherEmail,password="OtherOwner@123"},204);
 var otherSession=await Call("auth/login",new{email=otherEmail,password="OtherOwner@123"});
 client.DefaultRequestHeaders.Authorization=new("Bearer",otherSession["accessToken"]!.ToString());
 var foreignProperty=await Call("properties",new{name="Other Property",location="Hyderabad",gender="Men"},201);
 var foreignRecord=await Call("records/"+module,new{propertyId=(int)foreignProperty["id"]!,data=fields},201);
 client.DefaultRequestHeaders.Authorization=ownerToken;
 await Call($"staff-access/{uid}/properties",new[]{(int)foreignProperty["id"]!},400,"PUT");
 var token=await Call("auth/login",new{email,password="NestStay@123"});
 client.DefaultRequestHeaders.Authorization=new("Bearer",token["accessToken"]!.ToString());
 await Call("staff-work",null,403);
 await Call("auth/change-password",new{currentPassword="NestStay@123",newPassword="StaffChanged@123"},204);
 var dashboard=await Call("staff-work");Assert.Single(dashboard["properties"]!.AsArray());
 foreach(var name in new[]{"complaints","menu","electricity","visitors","laundry","housekeeping","inventory","expenses","bookings","notices","staff","vacating","transfers"}){
 var canWrite=allowed.Split(',').Contains(name);
 await Call("records/"+name,null,canWrite||name=="notices"?200:403);
 if(!canWrite)await Call("records/"+name,new{propertyId=pid,data=fields},403);
 }
 Assert.Empty((await Call("records/"+module)).AsArray());
 await Call("records/"+module,new{propertyId=(int)hidden["id"]!,data=fields},400);
 await Call("records/"+module+"/"+blocked["id"],new{propertyId=pid,data=fields},404,"PUT");
 await Call("records/"+module+"/"+foreignRecord["id"],new{propertyId=pid,data=fields},404,"PUT");
 await Call("records/"+module,new{propertyId=(int)foreignProperty["id"]!,data=fields},400);
 var created=await Call("records/"+module,new{propertyId=pid,data=fields},201);
 Assert.Equal(pid,(int)created["propertyId"]!);
 await Call("staff-access",null,403);await Call("residents",null,403);
 await Call("invoices",null,role=="Accountant"?200:403);
 client.DefaultRequestHeaders.Authorization=ownerToken;
 await Call($"staff-access/{uid}/access",new{role="Owner",enabled=true},400,"PUT");
 await Call($"staff-access/{uid}/access",new{role,enabled=false},204,"PUT");
 client.DefaultRequestHeaders.Authorization=new("Bearer",token["accessToken"]!.ToString());
 await Call("staff-work",null,401);
 await Call("auth/refresh",new{refreshToken=token["refreshToken"]!.ToString()},401);
 await Call("auth/login",new{email,password="StaffChanged@123"},401);
 }
 [Fact]public async Task Branch(){
 await Login();
 var p=await Call("properties",new{name="Palm",location="Madhapur",gender="Men"},201);
 var result=await Call("admin/properties/"+p["id"],new{name="Palm 2",location="Madhapur",gender="Men"},200,"PATCH");
 Assert.Equal("Palm 2",result["name"]!.ToString());}
 [Fact]public async Task Stay(){
 await Login();
 var admission=new{name="Demo",roomId=1,bed=2,joinedOn=today,phone="9999999999",deposit=9000};
 var id=(await Call("residents",admission,201))["id"];
 await Call("residents",admission,409);
 await Call($"residents/{id}/transfer",new{roomId=2,bed=2,rent=8500});
 var due=DateTime.Parse(today).AddMonths(1).ToString("yyyy-MM-dd");
 var bill=new{month=due[..7],dueDate=due};
 foreach(var n in new[]{2,0})Assert.Equal(n,(int)(await Call("invoices/generate",bill))["added"]!);
 var invoice=(await Call("invoices")).AsArray().Single(i=>i!["residentId"]!.ToString()==id!.ToString()&&i["month"]!.ToString()==today[..7]);
 var payment=new{invoiceId=(int)invoice!["id"]!,amount=5000,method="Cash",paidOn=today};
 await Call("payments",payment,201);await Call("payments",payment,400);
 await Call($"residents/{id}/deposit",new{amount=5000});
 await Call($"residents/{id}/checkout",new{checkoutDate=today,damage=500,applyRent=13000,refund=501},400);
 var checkout=new{checkoutDate=today,damage=500,applyRent=13000,refund=500};
 await Call($"residents/{id}/checkout",checkout);
 await Call($"residents/{id}/checkout",checkout,404);
 Assert.All((await Call("invoices")).AsArray().Where(i=>i!["residentId"]!.ToString()==id!.ToString()),i=>Assert.Equal(0m,(decimal)i!["balance"]!));
 Assert.All((await Call("rooms")).AsArray().Where(r=>(int)r!["id"]! == 2),r=>Assert.Equal(0,(int)r!["occupied"]!));
 Assert.Equal(5,(await Call("ledger")).AsArray().Count);}
 [Fact]public async Task History(){
 await Login();const string path="records/complaints";
 var id=(await Call(path,new{data=new{subject="Tap",priority="High",details="Leak"}},201))["id"];
 var url=path+"/"+id;
 await Call(url,new{data=new{subject="Tap",priority="High",details="Leak upstairs"}},200,"PUT");
 await Call(url,new{status="Resolved"},200,"PATCH");
 await Call("admin/"+url,null,204,"DELETE");
 Assert.Equal("Archived",(await Call("admin/"+url))["status"]!.ToString());
 var filtered=await Call("admin/audit?module=complaints&action=Archive&pageSize=1");
 Assert.Equal("Archive",filtered["items"]![0]!["action"]!.ToString());
 var logs=(await Call("admin/audit?module=complaints&search=Ravi"))["items"]!.AsArray();
 Assert.Equal("Archive,Status,Edit,Create",string.Join(",",logs.Select(x=>x!["action"])));
 Assert.All(logs,x=>Assert.Equal(id!.ToString(),x!["entityId"]!.ToString()));}
 [Theory]
 [InlineData("menu","day=Monday|breakfast=Idli|lunch=Rice|dinner=Roti","Published")]
 [InlineData("staff","name=Rani|role=Cook|phone=9876543210|salary=20000","Inactive")]
 [InlineData("visitors","name=Kumar|resident=Ravi|phone=9876543210|date=TODAY","Checked out")]
 [InlineData("housekeeping","room=101|subject=Clean|assignee=Sam|date=TODAY","In progress|Completed")]
 [InlineData("laundry","subject=Shirts|details=Blue|date=TODAY","Collected|Delivered")]
 [InlineData("inventory","subject=Desk|category=Furniture|quantity=2|location=101","Allocated")]
 [InlineData("bookings","name=Ravi|phone=9876543210|property=NestStay|sharing=Double|date=TODAY","Contacted|Confirmed")]
 public async Task Operations(string module,string values,string steps){
 await Login();
 var data=values.Replace("TODAY",today).Split('|').Select(pair=>pair.Split('=')).ToDictionary(a=>a[0],a=>a[1]);
 var path="records/"+module;
 var created=await Call(path,new{data},201);
 path+="/"+created["id"];
 foreach(var status in steps.Split('|')){
 await Call(path,new{status},200,"PATCH");
 Assert.Equal(status,(await Call("admin/"+path))["status"]!.ToString());
 }
 }
}
