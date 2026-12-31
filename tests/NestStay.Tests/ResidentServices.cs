using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

public partial class Workflows
{
    [Fact]
    public async Task PropertyGalleryAndResidentServicesIsolation()
    {
        await Login();
        var resident = (await Call("residents")).AsArray().Single(r => r!["email"]?.ToString() == "resident@neststay.local")!;
        var residentId = (int)resident["id"]!;
        var roomId = (int)resident["roomId"]!;
        var rooms = (await Call("rooms")).AsArray();
        var propertyId = (int)rooms.Single(r => (int)r!["id"]! == roomId)!["propertyId"]!;
        var otherRoom = (int)rooms.First(r => (int)r!["id"]! != roomId)!["id"]!;
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "room.jpg"));
        async Task<int> Upload(string kind, int? target = null, int expected = 201, byte[]? bytes = null)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(propertyId.ToString()), "propertyId");
            form.Add(new StringContent(kind), "kind");
            form.Add(new StringContent("Gallery test"), "caption");
            if (target.HasValue) form.Add(new StringContent(target.ToString()!), "targetId");
            var content = new ByteArrayContent(bytes ?? image);
            content.Headers.ContentType = new("image/jpeg");
            form.Add(content, "file", "room.jpg");
            var response = await client.PostAsync("/api/property-photos", form);
            Assert.Equal(expected, (int)response.StatusCode);
            return expected == 201 ? (int)(await response.Content.ReadFromJsonAsync<JsonObject>())!["id"]! : 0;
        }
        var sharedPhoto = await Upload("Property");
        var ownRoomPhoto = await Upload("Room", roomId);
        var otherPhoto = await Upload("Room", otherRoom);
        await Upload("Room", int.MaxValue, 400);
        await Upload("Property", expected: 400, bytes: Encoding.UTF8.GetBytes("invalid jpeg"));
        var menu = await Call("records/menu", new {propertyId, data = new {day="Monday",breakfast="Idli",lunch="Rice",dinner="Roti"}}, 201);
        var menuId = (int)menu["id"]!;
        var draftPhoto = await Upload("Menu", menuId);
        var auth = await Call("auth/login", new {email="resident@neststay.local",password="Resident@123"});
        client.DefaultRequestHeaders.Authorization = new("Bearer", auth["accessToken"]!.ToString());
        Assert.Empty((await Call("property-photos")).AsArray());
        await Call("auth/change-password",new {currentPassword="Resident@123",newPassword="ResidentChanged@123"},204);
        var visible = (await Call("property-photos")).AsArray().Select(p => (int)p!["id"]!).ToArray();
        Assert.Contains(sharedPhoto, visible); Assert.Contains(ownRoomPhoto, visible);
        Assert.DoesNotContain(otherPhoto, visible); Assert.DoesNotContain(draftPhoto, visible);
        Assert.Equal(404, (int)(await client.GetAsync("/api/property-photos/"+otherPhoto)).StatusCode);
        Assert.Equal(200, (int)(await client.GetAsync("/api/property-photos/"+ownRoomPhoto)).StatusCode);
        await Upload("Property", expected:403);
        await Call("property-photos/"+sharedPhoto,null,403,"DELETE");
        await Call("resident/ratings",new {menuId,meal="lunch",stars=5},404);
        await Call("resident/requests/housekeeping",new {data=new {subject="Clean room",date=today,details="After lunch"}},201);
        await Call("resident/requests/complaints",new {data=new {subject="Tap",priority="High",details="Leak",attachment="AAAA",attachmentType="image/jpeg",attachmentName="fake.jpg"}},400);
        var snap = await Call("resident/dashboard");
        Assert.Single(snap["housekeeping"]!.AsArray());
        using var document = new MultipartFormDataContent();
        var pdf = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.7\nResident upload\n"));
        pdf.Headers.ContentType = new("application/pdf");
        document.Add(pdf,"file","resident.pdf"); document.Add(new StringContent("Supporting"),"documentType");
        var upload = await client.PostAsync($"/api/resident-documents/resident/{residentId}",document);
        Assert.Equal(201,(int)upload.StatusCode);
        var docId = (int)(await upload.Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
        await Call($"resident-documents/{docId}/verify",new {status="Verified",notes="Self verification"},403,"PATCH");
        await Call($"resident-documents/resident/{int.MaxValue}",null,403);
        await Login();
        await Call("records/menu/"+menuId,new {status="Published"},200,"PATCH");
        await Call("property-photos/"+sharedPhoto,null,204,"DELETE");
        Assert.DoesNotContain((await Call("property-photos")).AsArray(),p => (int)p!["id"]! == sharedPhoto);
        // A different tenant cannot list or download gallery content or resident documents.
        // Signup intentionally returns 204 because the API does not expose an access token
        // until the newly-created owner explicitly signs in.
        await Call("auth/signup",new {name="Other owner",workspace="Other gallery",email="gallery-other@example.test",password="OtherGallery@123"},204);
        var otherAuth=await Call("auth/login",new {email="gallery-other@example.test",password="OtherGallery@123"});
        client.DefaultRequestHeaders.Authorization=new("Bearer",otherAuth["accessToken"]!.ToString());
        Assert.Empty((await Call("property-photos")).AsArray());
        Assert.Equal(404,(int)(await client.GetAsync("/api/property-photos/"+ownRoomPhoto)).StatusCode);
        await Call($"resident-documents/{docId}/download",null,404);
    }
}
