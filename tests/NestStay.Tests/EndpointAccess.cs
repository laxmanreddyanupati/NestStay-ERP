using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Domain;
using NestStay.Infrastructure;

public partial class Workflows
{
    static readonly string[] StaffRoles = ["Manager", "Accountant", "Warden", "Receptionist", "SecurityStaff", "HousekeepingStaff", "KitchenManager", "MaintenanceStaff"];
    static readonly string[] AllRoles = ["Anonymous", "SuperAdmin", "PlatformStaff", "Owner", .. StaffRoles, "Resident"];

    // Who may call what. This is the specification; a new endpoint without a line here fails the test.
    const string AccessTable = """
        public    POST api/auth/login, api/auth/refresh, api/auth/signup, api/auth/signup/confirm, api/auth/forgot-password, api/auth/reset-password, api/auth/resident-activation/request, api/auth/otp/request, api/auth/otp/verify, api/public/properties/{slug}/enquiries, api/public/stays/{slug}/requests, api/public/registration, api/public/registration/documents
        public    GET api/auth/otp/status, api/public/properties/{slug}, api/public/stays/{slug}, api/public/stays/{slug}/photos/{photoId}, api/public/registration, api/public/receipts, api/public/receipts/{paymentId}
        bookings  GET api/bookings, api/bookings/board, api/bookings/report, api/bookings/waitlist, api/bookings/free-beds, api/bookings/assignees, api/bookings/{id}
        bookings  POST api/bookings, api/bookings/{id}/stage, api/bookings/{id}/notes, api/bookings/{id}/reserve, api/bookings/{id}/advances, api/bookings/{id}/advances/{advanceId}/refund
        bookings  PUT api/bookings/{id}
        manage    POST api/bookings/{id}/check-in, api/onboarding, api/onboarding/{id}/link, api/onboarding/{id}/review, api/onboarding/{id}/documents/{documentId}/verify, api/onboarding/{id}/allocate, api/onboarding/{id}/check-in
        manage    GET api/onboarding, api/onboarding/{id}, api/onboarding/{id}/documents/{documentId}, api/properties/{id}, api/properties/{id}/summary, api/properties/{id}/floors, api/beds/board, api/vacancies, api/transfers, api/transfers/preview, api/transfers/{id}/events, api/move-outs/{id}, api/residents/{id}/profile, api/resident-documents/pending
        manage    PUT api/properties/{id}/profile
        manage    POST api/transfers, api/transfers/{id}/approve, api/transfers/{id}/reject, api/transfers/{id}/cancel, api/transfers/{id}/complete, api/move-outs, api/move-outs/{id}/{decision}, api/residents/{id}/notes, api/residents/{id}/receipt-link
        manage    DELETE api/residents/{id}/receipt-link
        owner     GET api/imports, api/imports/kinds, api/imports/{id}, api/imports/{id}/errors, api/imports/templates/{kind}
        owner     POST api/imports, api/imports/{id}/confirm, api/imports/{id}/discard, api/properties/{id}/bulk, api/properties/{id}/bulk/preview
        owner     PUT api/imports/{id}/mapping, api/properties/{id}/floors/{level}, api/rooms/{id}/beds/{bed}/profile, api/property-photos/{id}/public, api/resident-documents/kinds, api/staff-access/{id}/properties/{propertyId}/modules
        owner     DELETE api/properties/{id}/floors/{level}
        documents GET api/resident-documents/kinds
        resident  POST api/resident/notice/withdraw, api/resident/phone, api/resident/phone/verify
        signedin  GET api/auth/me
        signedin  POST api/auth/change-password, api/auth/logout-others, api/auth/logout
        accounts  POST api/auth/mfa/setup, api/auth/mfa/enable, api/auth/mfa/disable, api/auth/mfa/recovery-codes
        staff     POST api/records/{module}, api/maintenance/{id}/assign, api/maintenance/{id}/photos
        staff     GET api/catalog, api/properties, api/records/{module}, api/staff-work, api/maintenance/{id}, api/maintenance/{id}/assignees, api/maintenance/{id}/photos, api/maintenance/{id}/photos/{photoId}, api/maintenance/{id}/attachment
        staff     PUT api/records/{module}/{id}
        staff     PATCH api/records/{module}/{id}, api/admin/records/{module}/{id}
        finance   GET api/invoices, api/invoices/{id}/pdf, api/payments, api/payments/{id}/receipt, api/ledger, api/reports/summary
        finance   POST api/invoices/generate, api/payments
        manage    GET api/dashboard, api/dashboard/action-center, api/reports/daily-summary, api/notifications/summary, api/rooms, api/rooms/{id}/free-beds, api/rooms/{id}/history, api/residents, api/residents/lookup, api/residents/{id}/stay, api/admin/records/{module}/{id}
        manage    POST api/residents, api/residents/{id}/transfer, api/residents/{id}/deposit, api/residents/{id}/checkout
        manage    PUT api/rooms/{id}/beds/{bed}
        manage    PATCH api/admin/properties/{id}, api/admin/residents/{id}, api/residents/{id}/stay, api/resident-documents/{id}/verify
        manage    DELETE api/admin/properties/{id}, api/admin/records/{module}/{id}
        owner     GET api/workspace, api/admin/audit, api/auth/resident-activation/requests, api/automations, api/automations/runs, api/automations/deliveries, api/notifications, api/staff-access, api/staff-access/permissions
        owner     POST api/properties, api/rooms, api/residents/{id}/portal, api/auth/resident-activation/{id}/approve, api/auth/resident-activation/{id}/reject, api/automations/{key}/run, api/automations/deliveries/retry, api/notifications/read, api/staff-access, api/staff-access/{id}/reset-mfa, api/property-photos
        owner     PUT api/automations/{key}, api/staff-access/{id}/access, api/staff-access/{id}/properties
        owner     PATCH api/admin/rooms/{id}
        owner     DELETE api/admin/rooms/{id}, api/property-photos/{id}
        photos    GET api/property-photos, api/property-photos/{id}
        documents GET api/resident-documents/resident/{residentId}, api/resident-documents/{id}/download
        documents POST api/resident-documents/resident/{residentId}, api/resident-documents/{id}/link
        public    GET api/public/files/{token}
        resident  GET api/resident/dashboard, api/resident/receipts/{id}, api/resident/transfer-rooms, api/resident/transfer-rooms/{id}/free-beds, api/resident/payments/{id}/receipt, api/resident/invoices/{id}/pdf, api/resident/complaints/{id}/photos/{photoId}, api/resident/complaints/{id}/attachment
        resident  POST api/resident/ratings, api/resident/transfer-requests, api/resident/requests/{module}, api/resident/complaints/{id}/photos
        finance   GET api/billing/invoices/{id}, api/billing/items, api/billing/plans/{id}, api/billing/settings, api/receipts, api/receipts/{id}, api/receipts/{id}/pdf, api/accounts, api/accounts/{id}, api/accounts/{id}/statement
        finance   POST api/billing/preview, api/billing/confirm, api/billing/charges, api/billing/items, api/billing/items/{id}/end, api/receipts, api/accounts/{id}/apply-advance
        manage    PUT api/billing/plans/{id}
        owner     PUT api/billing/settings/{id}
        owner     POST api/billing/invoices/{id}/credit, api/billing/invoices/{id}/cancel, api/receipts/{id}/reverse
        finance   GET api/deposits, api/deposits/{id}, api/refunds, api/settlements, api/settlements/{id}, api/settlements/{id}/pdf
        finance   POST api/deposits/{id}/collect, api/refunds, api/refunds/{id}/cancel, api/refunds/{id}/pay, api/settlements, api/settlements/preview, api/settlements/{id}/cancel
        manage    POST api/settlements/{id}/complete
        owner     POST api/deposits/{id}/deduct, api/deposits/{id}/pay-dues, api/deposits/entries/{id}/reverse, api/refunds/{id}/approve, api/refunds/{id}/reject, api/settlements/{id}/approve
        finance   GET api/meters, api/meters/rooms, api/meters/readings, api/meters/readings/{id}/photos, api/meters/readings/{id}/photos/{photoId}, api/meters/bill
        finance   POST api/meters, api/meters/readings, api/meters/readings/check, api/meters/readings/{id}/cancel, api/meters/readings/{id}/photos, api/meters/bill
        finance   PUT api/meters/{id}
        finance   GET api/cashbook, api/cashbook/recurring, api/cashbook/entries/{id}/files, api/cashbook/entries/{id}/files/{fileId}, api/reconciliation, api/reconciliation/lines, api/reconciliation/lines/{id}/suggestions, api/finance/overview, api/finance/reports, api/finance/reports/{key}, api/online-payments, api/online-payments/unmatched
        finance   POST api/cashbook/recurring, api/cashbook/recurring/{id}/end, api/cashbook/entries/{id}/files, api/reconciliation/lines/{id}/match, api/reconciliation/lines/{id}/record, api/reconciliation/lines/{id}/ignore, api/reconciliation/auto-match, api/reconciliation/receipts, api/online-payments/sync
        owner     POST api/reconciliation/lines/{id}/reopen, api/payment-gateway/check, api/payment-gateway/refunds/{id}
        owner     GET api/payment-gateway
        owner     PUT api/payment-gateway
        public    POST api/public/gateway/{key}
        public    GET api/public/receipts/settlements/{id}
        resident  GET api/resident/money, api/resident/money/statement, api/resident/money/receipts/{id}, api/resident/money/settlement/{id}, api/resident/online-payments, api/resident/online-payments/{id}
        resident  POST api/resident/online-payments, api/resident/online-payments/{id}/verify, api/resident/online-payments/{id}/cancel
        staff     GET api/work, api/work/summary, api/work/people, api/work/calendar, api/work/{id}, api/work/{id}/costs, api/work/{id}/photos/{fileId}, api/operations/choices, api/operations/rules/{propertyId}, api/stock/items, api/my-work
        staff     POST api/work/{id}/check, api/work/{id}/costs, api/work/{id}/supplies, api/work/{id}/photos, api/maintenance/{id}/notes, api/my-work/check-in, api/my-work/check-out, api/my-work/leave, api/my-work/leave/{id}/cancel
        supervise POST api/work/assign, api/schedules, api/schedules/{id}/active, api/schedules/generate
        supervise GET api/schedules
        supervise PUT api/work/{id}/plan, api/schedules/{id}
        manage    POST api/schedules/cleaning-plan, api/stock/counts, api/stock/transfers, api/stock/{id}/archive, api/assets, api/assets/{id}/move, api/assets/{id}/retire, api/inspections/{id}/decision
        manage    PUT api/operations/rules/{propertyId}, api/assets/{id}
        manage    GET api/operations/reports, api/operations/reports/{key}
        stock     GET api/stock, api/stock/movements
        stock     POST api/stock, api/stock/purchases, api/stock/use/{propertyId}, api/stock/losses
        stock     PUT api/stock/{id}
        assets    GET api/assets, api/assets/find, api/assets/{id}, api/assets/{id}/photos/{fileId}, api/inspections, api/inspections/rooms, api/inspections/{id}/photos, api/inspections/{id}/photos/{fileId}
        assets    POST api/assets/{id}/reports, api/assets/{id}/photos, api/inspections, api/inspections/{id}/photos
        manage    GET api/vendors, api/vendors/names, api/vendors/{id}, api/work-orders, api/vendor-bills, api/vendor-bills/{id}/files, api/vendor-bills/{id}/files/{fileId}
        manage    POST api/vendors, api/work-orders, api/work-orders/{id}/status, api/work-orders/{id}/rating, api/vendor-bills, api/vendor-bills/{id}/payments, api/vendor-bills/{id}/files
        manage    PUT api/vendors/{id}
        owner     POST api/vendor-bills/{id}/decision
        kitchen   GET api/food/day, api/food/attendance, api/food/recipes, api/food/plans, api/food/plans/{id}/residents
        kitchen   POST api/food/cooked, api/food/waste, api/food/scan, api/food/serve/{propertyId}, api/food/recipes
        kitchen   PUT api/food/recipes/{id}
        kitchen   DELETE api/food/recipes/{id}
        manage    POST api/food/plans, api/food/plans/{id}/residents, api/food/subscriptions/{id}/end
        manage    PUT api/food/plans/{id}
        laundry   GET api/laundry/{id}
        laundry   PUT api/laundry/{id}/items
        laundry   POST api/laundry/{id}/problem, api/laundry/{id}/answer
        gate      GET api/gate, api/gate/hosts, api/gate/pass
        manage    GET api/team, api/team/accounts, api/team/shifts, api/team/attendance, api/team/leave, api/team/salaries, api/team/{id}/salaries
        manage    POST api/team, api/team/shifts, api/team/leave/{id}/decision, api/team/{id}/salaries
        manage    PUT api/team/{id}, api/team/shifts/{id}, api/team/attendance
        manage    GET api/reports/business-summary
        owner     GET api/integrations, api/agreements, api/agreements/templates/{id}, api/agreements/prepare/{id}, api/kyc, api/communications/templates, api/integrations/storage
        owner     PUT api/agreements/templates/{id}, api/communications/templates/{key}
        owner     POST api/automations/runs/{id}/retry, api/agreements, api/agreements/{id}/approve, api/kyc/{id}/review, api/communications/broadcast, api/integrations/{key}/test
        resident  GET api/resident/agreements
        resident  POST api/resident/agreements/{id}/acknowledge, api/resident/agreements/{id}/renew, api/resident/kyc, api/resident/kyc/{id}/refresh, api/resident/kyc/{id}/withdraw
        members   GET api/push/subscription, api/communications/preferences, api/account-state, api/branding, api/branding/logo
        members   PUT api/push/subscription, api/communications/preferences
        members   DELETE api/push/subscription
        public    GET api/public/delivery/whatsapp
        signed    POST api/public/delivery/whatsapp, api/public/delivery/email
        signedin  GET api/notifications/mine
        signedin  POST api/notifications/mine/read
        resident  GET api/resident/services, api/resident/complaints/{id}, api/resident/laundry/{id}, api/resident/visitors/{id}, api/resident/meals, api/resident/meals/pass
        resident  POST api/resident/complaints/{id}/confirm, api/resident/complaints/{id}/reopen, api/resident/services/{id}/rating, api/resident/laundry, api/resident/laundry/{id}/problem, api/resident/visitors/{id}/answer, api/resident/meals
        owner     GET api/subscription, api/subscription/plans, api/subscription/quote, api/subscription/history, api/subscription/invoices, api/subscription/invoices/{id}/pdf, api/subscription/payments/{id}/receipt
        owner     POST api/subscription/order, api/subscription/next, api/subscription/cancel, api/subscription/resume, api/subscription/invoices/{id}/pay, api/subscription/payments/{id}/verify
        owner     GET api/account, api/account/export, api/branding/settings, api/usage, api/setup, api/announcements
        owner     PUT api/account, api/branding, api/branding/logo, api/branding/domain
        owner     POST api/account/support-access, api/setup/steps, api/setup/finish, api/setup/contact/code, api/setup/contact/confirm
        owner     DELETE api/account/support-access
        owner     GET api/support, api/support/{id}, api/support/{id}/files/{fileId}
        owner     POST api/support, api/support/{id}/messages, api/support/{id}/messages/{messageId}/files, api/support/{id}/close, api/support/{id}/open, api/support/{id}/rating
        manage    GET api/analytics, api/analytics/{section}
        public    GET api/public/plans
        public    POST api/public/leads, api/public/platform-gateway
        platform  GET api/super-admin/overview, api/super-admin/dashboard, api/super-admin/analytics, api/super-admin/analytics/revenue
        platform  POST api/super-admin/reset-mfa
        platform  GET api/super-admin/businesses, api/super-admin/businesses/{id}
        granted   GET api/super-admin/businesses/{id}/records/{kind}
        platform  POST api/super-admin/businesses/{id}/approve, api/super-admin/businesses/{id}/reject, api/super-admin/businesses/{id}/suspend, api/super-admin/businesses/{id}/reactivate, api/super-admin/businesses/{id}/archive, api/super-admin/businesses/{id}/verification
        platform  POST api/super-admin/businesses/{id}/domain, api/super-admin/businesses/{id}/extend-trial, api/super-admin/businesses/{id}/give-plan, api/super-admin/businesses/{id}/sign-out
        platform  GET api/super-admin/invoices, api/super-admin/payments, api/super-admin/businesses/{id}/invoices/{invoiceId}/pdf
        platform  POST api/super-admin/businesses/{id}/invoices/{invoiceId}/payment, api/super-admin/businesses/{id}/invoices/{invoiceId}/void, api/super-admin/businesses/{id}/credit, api/super-admin/businesses/{id}/payments/{paymentId}/refund
        platform  GET api/super-admin/plans, api/super-admin/promos, api/super-admin/referrals
        platform  POST api/super-admin/plans, api/super-admin/plans/{id}/archive, api/super-admin/plans/{id}/restore, api/super-admin/promos
        platform  PUT api/super-admin/plans/{id}, api/super-admin/promos/{id}
        platform  GET api/super-admin/tickets, api/super-admin/tickets/people, api/super-admin/tickets/{business}/{id}, api/super-admin/tickets/{business}/{id}/files/{fileId}
        platform  POST api/super-admin/tickets/{business}/{id}/messages, api/super-admin/tickets/{business}/{id}/messages/{messageId}/files
        platform  PUT api/super-admin/tickets/{business}/{id}
        platform  GET api/super-admin/announcements, api/super-admin/leads, api/super-admin/health, api/super-admin/audit, api/super-admin/team, api/super-admin/settings
        platform  POST api/super-admin/announcements, api/super-admin/announcements/{id}/withdraw, api/super-admin/health/test-email, api/super-admin/health/runs/{id}/retry, api/super-admin/health/deliveries/{id}/retry, api/super-admin/team
        platform  PUT api/super-admin/announcements/{id}, api/super-admin/leads/{id}, api/super-admin/team/{id}, api/super-admin/settings
        """;

    static bool Allowed(string group, string role) => group switch
    {
        "public" => true,
        // Only the provider's signature opens these. No account does, whatever its role.
        "signed" => false,
        "signedin" => role != "Anonymous",
        // Platform accounts look after NestStay and reach no hostel's pages. A PlatformStaff account without permissions reaches nothing.
        "accounts" => role is not ("Anonymous" or "Resident"),
        "members" => role is not ("Anonymous" or "SuperAdmin" or "PlatformStaff"),
        "staff" => role is not ("Anonymous" or "Resident" or "SuperAdmin" or "PlatformStaff"),
        "finance" => role is "Owner" or "Manager" or "Accountant",
        "bookings" => role is "Owner" or "Manager" or "Receptionist",
        "manage" => role is "Owner" or "Manager",
        "owner" => role is "Owner",
        "supervise" => role is "Owner" or "Manager" or "Warden",
        "stock" => role is "Owner" or "Manager" or "KitchenManager" or "MaintenanceStaff",
        "assets" => role is "Owner" or "Manager" or "MaintenanceStaff" or "Warden",
        "kitchen" => role is "Owner" or "Manager" or "KitchenManager",
        "laundry" => role is "Owner" or "Manager" or "Receptionist" or "HousekeepingStaff" or "Warden",
        "gate" => role is "Owner" or "Manager" or "SecurityStaff" or "Warden" or "Receptionist",
        "photos" => role is "Owner" or "Resident",
        "documents" => role is "Owner" or "Manager" or "Resident",
        "resident" => role == "Resident",
        "platform" or "granted" => role == "SuperAdmin",
        _ => throw new InvalidOperationException(group)
    };

    static string Template(string raw) => System.Text.RegularExpressions.Regex.Replace(raw.TrimStart('/'), @"\{(\w+)(:\w+)?\}", "{$1}");

    List<(string Method, string Path)> Endpoints() => api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() != null)
        .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => (m, Template(e.RoutePattern.RawText!)))).Distinct().ToList();

    // Has no default credentials, so requests for different people can run at the same time.
    HttpClient? bare;

    async Task<HttpResponseMessage> Send(string method, string path, string? token, object? body = null, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), "/api/" + path);
        if (body is HttpContent content) request.Content = content;
        else if (body != null || method is "POST" or "PUT" or "PATCH") request.Content = JsonContent.Create(body ?? new { });
        if (token != null) request.Headers.Authorization = new("Bearer", token);
        if (idempotencyKey != null) request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await (bare ??= api.CreateClient()).SendAsync(request);
    }

    async Task<string> TokenFor(string email, string password = "NestStay@123")
    {
        var response = await Send("POST", "auth/login", null, new { email, password });
        Assert.True(response.IsSuccessStatusCode, $"sign in {email}: {(int)response.StatusCode}");
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["accessToken"]!.ToString();
    }

    // A staff account assigned to one property, past its first password change.
    async Task<(int Id, string Email, string Token)> Staff(string owner, string role, params int[] properties)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@example.test";
        var created = await Send("POST", "staff-access", owner, new { name = role + " person", email, temporaryPassword = "NestStay@123", role });
        Assert.Equal(201, (int)created.StatusCode);
        var id = (int)(await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
        Assert.Equal(204, (int)(await Send("PUT", $"staff-access/{id}/properties", owner, properties)).StatusCode);
        var first = await TokenFor(email);
        Assert.Equal(204, (int)(await Send("POST", "auth/change-password", first, new { currentPassword = "NestStay@123", newPassword = "Changed@12345" })).StatusCode);
        return (id, email, await TokenFor(email, "Changed@12345"));
    }

    async Task<string> ResidentToken()
    {
        var first = await TokenFor("resident@neststay.local", "Resident@123");
        Assert.Equal(204, (int)(await Send("POST", "auth/change-password", first, new { currentPassword = "Resident@123", newPassword = "Changed@12345" })).StatusCode);
        return await TokenFor("resident@neststay.local", "Changed@12345");
    }

    async Task<string> PlatformToken()
    {
        using (var scope = api.Services.CreateScope())
        {
            var (users, db) = (scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>(), scope.ServiceProvider.GetRequiredService<NestStayDbContext>());
            var tenant = db.Tenants.SingleOrDefault(t => t.Slug == "platform");
            if (tenant == null) { db.Tenants.Add(tenant = new Tenant { Name = "NestStay platform", Slug = "platform" }); db.SaveChanges(); }
            Assert.True((await users.CreateAsync(new AppUser { UserName = "platform@example.test", Email = "platform@example.test", Name = "Platform", Role = "SuperAdmin", TenantId = tenant.Id, EmailConfirmed = true }, "NestStay@123")).Succeeded);
        }
        return await WithTwoStep(await TokenFor("platform@example.test"), "NestStay@123");
    }

    // A platform account can do nothing else until this is on.
    async Task<string> WithTwoStep(string token, string password)
    {
        Assert.Equal(403, await Status("GET", "super-admin/overview", token));
        var key = (await Ok("POST", "auth/mfa/setup", token, new { password }))["key"]!.ToString();
        await Ok("POST", "auth/mfa/enable", token, new { code = Totp(key) });
        return token;
    }

    async Task<string> PlatformStaff(string platform, params string[] permissions)
    {
        var email = $"team-{Guid.NewGuid():N}@example.test";
        await Ok("POST", "super-admin/team", platform, new { name = "Team person", email, temporaryPassword = "NestStay@123", permissions });
        var first = await TokenFor(email);
        // The temporary password goes first, then two-step verification.
        Assert.Equal(403, await Status("POST", "auth/mfa/setup", first, new { password = "NestStay@123" }));
        Assert.Equal(204, await Status("POST", "auth/change-password", first, new { currentPassword = "NestStay@123", newPassword = "Changed@12345" }));
        return await WithTwoStep(await TokenFor(email, "Changed@12345"), "Changed@12345");
    }

    [Fact]
    public async Task EveryEndpointEnforcesItsDeclaredRoles()
    {
        var table = AccessTable.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).SelectMany(line =>
        {
            var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            return parts[2].Split(',', StringSplitOptions.TrimEntries).Select(path => (Key: parts[1] + " " + path, Group: parts[0]));
        }).ToDictionary(x => x.Key, x => x.Group);
        var actual = Endpoints();
        Assert.Empty(actual.Select(e => $"{e.Method} {e.Path}").Except(table.Keys));
        Assert.Empty(table.Keys.Except(actual.Select(e => $"{e.Method} {e.Path}")));

        var owner = await TokenFor("owner@neststay.local");
        var tokens = new Dictionary<string, string?> { ["Anonymous"] = null, ["Owner"] = owner, ["SuperAdmin"] = await PlatformToken(), ["Resident"] = await ResidentToken() };
        tokens["PlatformStaff"] = await PlatformStaff(tokens["SuperAdmin"]!, "audit");
        Database(db => db.PlatformMembers.ExecuteUpdate(u => u.SetProperty(m => m.Permissions, "")));
        foreach (var role in StaffRoles) tokens[role] = (await Staff(owner, role, 1)).Token;

        var demo = TenantOf(owner);
        var wrong = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(AllRoles, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (role, _) =>
        {
            // Sign-out ends the session being tested, so it goes last.
            foreach (var (method, path) in actual.OrderBy(e => e.Path.EndsWith("auth/logout")))
            {
                var url = path["api/".Length..].Replace("businesses/{id}/records/{kind}", $"businesses/{demo}/records/residents").Replace("{module}", "notices").Replace("{slug}", "neststay-demo").Replace("{key}", "none").Replace("{bed}", "1");
                var upload = path == "api/branding/logo" || method == "POST" && (path.EndsWith("photos") || path.EndsWith("/files") || path.StartsWith("api/resident-documents") || path == "api/imports" || path.EndsWith("registration/documents"));
                var status = (int)(await Send(method, System.Text.RegularExpressions.Regex.Replace(url, @"\{\w+\}", "999999"), tokens[role], upload ? new MultipartFormDataContent { { new StringContent("x"), "x" } } : path.EndsWith("/modules") || path.EndsWith("/kinds") ? Array.Empty<object>() : null)).StatusCode;
                // Department staff can read notices but not manage them, which the module test below covers.
                var moduleRule = path.Contains("records/{module}") && status == 403 && Allowed("staff", role) && !StaffPermissions.CanManageModule(role, "notices");
                var expected = Allowed(table[$"{method} {path}"], role);
                // Asking for someone else's documents is refused with 403 by design, whatever the role.
                var ownership = path.StartsWith("api/resident-documents/resident") && status == 403 && expected;
                var maintenance = path.StartsWith("api/maintenance") && status == 403 && expected && !StaffPermissions.CanReadModule(role, "complaints");
                // A customer's records also need the owner's permission, which nobody gave here.
                if (table[$"{method} {path}"] == "granted") expected = false;
                var denied = status is 401 or 403;
                if (denied == expected && !moduleRule && !ownership && !maintenance) wrong.Add($"{role} {method} {path} -> {status}");
                if (role == "Anonymous" && !expected && status != 401) wrong.Add($"Anonymous {method} {path} -> {status}, expected 401");
                if (status >= 500) wrong.Add($"{role} {method} {path} -> {status}");
            }
        });
        Assert.True(wrong.IsEmpty, string.Join("\n", wrong));
    }

    [Fact]
    public async Task ApiDocumentationListsEveryEndpoint()
    {
        var document = await Body(await (bare ??= api.CreateClient()).GetAsync("/swagger/v1/swagger.json"));
        var described = document["paths"]!.AsObject().SelectMany(p => p.Value!.AsObject().Select(m => $"{m.Key.ToUpperInvariant()} {p.Key.TrimStart('/')}")).ToHashSet();
        Assert.Empty(Endpoints().Select(e => $"{e.Method} {e.Path}").Except(described));
    }

    [Fact]
    public async Task EveryRoleReachesOnlyItsModules()
    {
        var owner = await TokenFor("owner@neststay.local");
        var wrong = new List<string>();
        foreach (var role in StaffRoles)
        {
            var token = (await Staff(owner, role, 1)).Token;
            var catalog = (await (await Send("GET", "catalog", token)).Content.ReadFromJsonAsync<JsonObject>())!.Select(x => x.Key).ToHashSet();
            foreach (var module in NestStay.Api.Modules.Operations.RecordCatalog.Modules.Keys)
            {
                bool read = StaffPermissions.CanReadModule(role, module), manage = StaffPermissions.CanManageModule(role, module);
                var get = (int)(await Send("GET", "records/" + module, token)).StatusCode;
                var patch = (int)(await Send("PATCH", $"records/{module}/999999", token, new { status = "Resolved" })).StatusCode;
                var post = (int)(await Send("POST", "records/" + module, token, new { data = new { }, propertyId = 1 })).StatusCode;
                if (get != (read ? 200 : 403) || patch != (manage ? 404 : 403) || post != (manage ? 400 : 403) || catalog.Contains(module) != read)
                    wrong.Add($"{role} {module}: read {get}, change {patch}, create {post}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void ControllersStayThinAndExplicitlyProtected()
    {
        var controllers = typeof(Program).Assembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        Assert.NotEmpty(controllers);
        // Business rules and data access belong to services.
        Assert.Empty(controllers.Where(c => c.GetConstructors().SelectMany(x => x.GetParameters()).Any(p => p.ParameterType == typeof(NestStayDbContext))).Select(c => c.Name));
        Assert.All(controllers, c => Assert.StartsWith("NestStay.Api.Modules.", c.Namespace));
        var open = controllers.SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.GetCustomAttributes().Any(a => a is Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute))
            .Where(m => !m.GetCustomAttributes().Concat(c.GetCustomAttributes()).Any(a => a is IAuthorizeData or IAllowAnonymous)).Select(m => c.Name + "." + m.Name));
        Assert.Empty(open);
    }

    [Fact]
    public async Task ErrorsShareOneShape()
    {
        var owner = await TokenFor("owner@neststay.local");
        async Task Shape(HttpResponseMessage response, int status)
        {
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal(status, (int)body["status"]!);
            Assert.False(string.IsNullOrWhiteSpace(body["message"]?.ToString()));
            Assert.Equal(response.Headers.GetValues("X-Correlation-ID").Single(), body["correlationId"]!.ToString());
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        }
        await Shape(await Send("GET", "properties", null), 401);
        await Shape(await Send("GET", "super-admin/overview", owner), 403);
        await Shape(await Send("GET", "rooms/999999/history", owner), 404);
        await Shape(await Send("GET", "no-such-route", owner), 404);
        await Shape(await Send("POST", "properties", owner, new { name = "", location = "", gender = "Men" }), 400);
        await Shape(await Send("POST", "auth/signup", null, new { name = "x" }), 400);
        await Shape(await Send("DELETE", "admin/properties/1", owner), 409);
    }
}
