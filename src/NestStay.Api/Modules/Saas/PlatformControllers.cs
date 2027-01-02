using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Billing;

namespace NestStay.Api.Modules.Saas;

// Every action below needs a platform account with two-step verification, and the permission named on it. WorkspaceGate checks
// both. An action without a permission is for a SuperAdmin.
[ApiController, Route("api/super-admin"), Authorize(Roles = Access.Platform), PlatformPermission(PlatformPermissions.Overview)]
public sealed class PlatformOverviewController(PlatformAnalytics analytics) : ControllerBase
{
    [HttpGet("dashboard")] public async Task<IActionResult> Dashboard(CancellationToken ct) => Ok(await analytics.Dashboard(ct));
    [HttpGet("analytics")] public async Task<IActionResult> Analytics([FromQuery] ListQuery query, CancellationToken ct) => Ok(await analytics.Get(query, ct));
    [HttpGet("analytics/revenue")] public async Task<IActionResult> Revenue([FromQuery] ListQuery query, string? format, CancellationToken ct)
    {
        var table = await analytics.Revenue(query, ct);
        return string.IsNullOrEmpty(format) ? Ok(table) : Tabular.File(Response, table, format, "NestStay-subscription-revenue");
    }
}

[ApiController, Route("api/super-admin/businesses"), Authorize(Roles = Access.Platform), PlatformPermission(PlatformPermissions.Businesses)]
public sealed class BusinessesController(PlatformBusinesses businesses) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, string? plan, CancellationToken ct) => businesses.List(query, plan).ToResult(query, "businesses", ct);
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id, CancellationToken ct) => Ok(await businesses.Get(id, ct));
    [HttpPost("{id:int}/approve")] public async Task<IActionResult> Approve(int id, CancellationToken ct) { await businesses.Move(id, "Approve business", "Active", "Approved", ct); return NoContent(); }
    [HttpPost("{id:int}/reject")] public async Task<IActionResult> Reject(int id, StatusChange input, CancellationToken ct) { await businesses.Move(id, "Reject business", "Rejected", input.Reason, ct); return NoContent(); }
    [HttpPost("{id:int}/suspend")] public async Task<IActionResult> Suspend(int id, StatusChange input, CancellationToken ct) { await businesses.Move(id, "Suspend business", "Suspended", input.Reason, ct); return NoContent(); }
    [HttpPost("{id:int}/reactivate")] public async Task<IActionResult> Reactivate(int id, StatusChange input, CancellationToken ct) { await businesses.Move(id, "Reactivate business", "Active", input.Reason, ct); return NoContent(); }
    [HttpPost("{id:int}/archive")] public async Task<IActionResult> Archive(int id, StatusChange input, CancellationToken ct) { await businesses.Move(id, "Archive business", "Archived", input.Reason, ct); return NoContent(); }
    [HttpPost("{id:int}/verification")] public async Task<IActionResult> Verify(int id, VerificationInput input, CancellationToken ct) { await businesses.Verify(id, input, ct); return NoContent(); }
    [HttpPost("{id:int}/domain")] public async Task<IActionResult> Domain(int id, CancellationToken ct) { await businesses.VerifyDomain(id, ct); return NoContent(); }
    [HttpPost("{id:int}/extend-trial")] public async Task<IActionResult> Extend(int id, TrialExtension input, CancellationToken ct) { await businesses.ExtendTrial(id, input, ct); return NoContent(); }
    [HttpPost("{id:int}/give-plan"), PlatformPermission(PlatformPermissions.Billing)] public async Task<IActionResult> Give(int id, PlanGrant input, CancellationToken ct) { await businesses.Give(id, input, ct); return NoContent(); }
    [HttpPost("{id:int}/sign-out")] public async Task<IActionResult> SignOut(int id, StatusChange input, CancellationToken ct) { await businesses.SignOut(id, input.Reason, ct); return NoContent(); }
    [HttpGet("{id:int}/records/{kind}"), PlatformPermission(PlatformPermissions.Support)] public async Task<IActionResult> Records(int id, string kind, CancellationToken ct) => Ok(await businesses.Records(id, kind, ct));
}

[ApiController, Route("api/super-admin"), Authorize(Roles = Access.Platform), PlatformPermission(PlatformPermissions.Billing)]
public sealed class PlatformMoneyController(PlatformMoney money) : ControllerBase
{
    [HttpGet("invoices")] public Task<IActionResult> Invoices([FromQuery] ListQuery query, CancellationToken ct) => money.Invoices(query).ToResult(query, "subscription-invoices", ct);
    [HttpGet("payments")] public Task<IActionResult> Payments([FromQuery] ListQuery query, CancellationToken ct) => money.Payments(query).ToResult(query, "subscription-payments", ct);
    [HttpGet("businesses/{id:int}/invoices/{invoiceId:int}/pdf")] public async Task<IActionResult> Pdf(int id, int invoiceId, CancellationToken ct) { var (content, name) = await money.InvoicePdf(id, invoiceId, ct); return FileRules.Private(Response, content, "application/pdf", name); }
    [HttpPost("businesses/{id:int}/invoices/{invoiceId:int}/payment")] public async Task<IActionResult> Record(int id, int invoiceId, OfflinePayment input, CancellationToken ct) { await money.Record(id, invoiceId, input, ct); return NoContent(); }
    [HttpPost("businesses/{id:int}/invoices/{invoiceId:int}/void")] public async Task<IActionResult> Void(int id, int invoiceId, CancellationToken ct) { await money.Void(id, invoiceId, ct); return NoContent(); }
    [HttpPost("businesses/{id:int}/credit")] public async Task<IActionResult> Credit(int id, CreditInput input, CancellationToken ct) { await money.Credit(id, input, ct); return NoContent(); }
    [HttpPost("businesses/{id:int}/payments/{paymentId:int}/refund")] public async Task<IActionResult> Refund(int id, int paymentId, RefundInput input, CancellationToken ct) => Ok(await money.Refund(id, paymentId, input, IdempotencyKey.From(Request), ct));
}

[ApiController, Route("api/super-admin"), Authorize(Roles = Access.Platform), PlatformPermission(PlatformPermissions.Plans)]
public sealed class PlansController(PlanService plans, PlatformBusinesses businesses) : ControllerBase
{
    [HttpGet("plans")] public async Task<IActionResult> List(CancellationToken ct) => Ok(await plans.List(ct));
    [HttpPost("plans"), Transactional("Create plan", "plans")] public async Task<IActionResult> Create(PlanInput input, CancellationToken ct) => StatusCode(StatusCodes.Status201Created, await plans.Create(input, ct));
    [HttpPut("plans/{id:int}"), Transactional("Change plan", "plans")] public async Task<IActionResult> Update(int id, PlanInput input, CancellationToken ct) => Ok(await plans.Update(id, input, ct));
    [HttpPost("plans/{id:int}/archive"), Transactional("Archive plan", "plans")] public async Task<IActionResult> Archive(int id, CancellationToken ct) { await plans.Archive(id, true, ct); return NoContent(); }
    [HttpPost("plans/{id:int}/restore"), Transactional("Restore plan", "plans")] public async Task<IActionResult> Restore(int id, CancellationToken ct) { await plans.Archive(id, false, ct); return NoContent(); }
    [HttpGet("promos")] public async Task<IActionResult> Promos(CancellationToken ct) => Ok(await plans.Promos(ct));
    [HttpPost("promos"), Transactional("Create promo code", "promos")] public async Task<IActionResult> AddPromo(PromoInput input, CancellationToken ct) => StatusCode(StatusCodes.Status201Created, await plans.SavePromo(null, input, ct));
    [HttpPut("promos/{id:int}"), Transactional("Change promo code", "promos")] public async Task<IActionResult> SavePromo(int id, PromoInput input, CancellationToken ct) => Ok(await plans.SavePromo(id, input, ct));
    [HttpGet("referrals")] public Task<IActionResult> Referrals([FromQuery] ListQuery query, CancellationToken ct) => businesses.Referrals(query).ToResult(query, "referrals", ct);
}

[ApiController, Route("api/super-admin/tickets"), Authorize(Roles = Access.Platform), PlatformPermission(PlatformPermissions.Support)]
public sealed class TicketsController(PlatformTickets tickets, PlatformTeam team) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, string? priority, CancellationToken ct, bool mine = false) => tickets.List(query, priority, mine).ToResult(query, "support-tickets", ct);
    [HttpGet("people")] public async Task<IActionResult> People(CancellationToken ct) => Ok(await team.SupportPeople(ct));
    [HttpGet("{business:int}/{id:int}")] public async Task<IActionResult> Get(int business, int id, CancellationToken ct) => Ok(await tickets.Get(business, id, ct));
    [HttpPost("{business:int}/{id:int}/messages")] public async Task<IActionResult> Reply(int business, int id, TicketReply input, CancellationToken ct) => Ok(await tickets.Reply(business, id, input, ct));
    [HttpPut("{business:int}/{id:int}")] public async Task<IActionResult> Change(int business, int id, TicketChange input, CancellationToken ct) { await tickets.Change(business, id, input, ct); return NoContent(); }
    [HttpPost("{business:int}/{id:int}/messages/{messageId:int}/files"), RequestSizeLimit(6 * 1024 * 1024)] public async Task<IActionResult> Attach(int business, int id, int messageId, IFormFile? file, CancellationToken ct) => Ok(await tickets.Attach(business, id, messageId, file, ct));
    [HttpGet("{business:int}/{id:int}/files/{fileId:int}")] public async Task<IActionResult> File(int business, int id, int fileId, CancellationToken ct) { var (content, type, name) = await tickets.File(business, id, fileId, ct); return FileRules.Private(Response, content, type, name); }
}

[ApiController, Route("api/super-admin"), Authorize(Roles = Access.Platform), PlatformPermission(PlatformPermissions.Marketing)]
public sealed class OutreachController(AnnouncementService announcements, PlatformTeam team) : ControllerBase
{
    [HttpGet("announcements")] public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken ct) => announcements.List(query).ToResult(query, "announcements", ct);
    [HttpPost("announcements"), Transactional("Write announcement", "announcements")] public async Task<IActionResult> Create(AnnouncementInput input, CancellationToken ct) => StatusCode(StatusCodes.Status201Created, await announcements.Save(null, input, ct));
    [HttpPut("announcements/{id:int}"), Transactional("Change announcement", "announcements")] public async Task<IActionResult> Update(int id, AnnouncementInput input, CancellationToken ct) => Ok(await announcements.Save(id, input, ct));
    [HttpPost("announcements/{id:int}/withdraw"), Transactional("Withdraw announcement", "announcements")] public async Task<IActionResult> Withdraw(int id, CancellationToken ct) { await announcements.Withdraw(id, ct); return NoContent(); }
    [HttpGet("leads")] public Task<IActionResult> Leads([FromQuery] ListQuery query, CancellationToken ct) => team.Leads(query).ToResult(query, "enquiries", ct);
    [HttpPut("leads/{id:int}"), Transactional("Change enquiry", "leads")] public async Task<IActionResult> SaveLead(int id, LeadChange input, CancellationToken ct) { await team.SaveLead(id, input, ct); return NoContent(); }
}

[ApiController, Route("api/super-admin/health"), Authorize(Roles = Access.Platform), PlatformPermission(PlatformPermissions.Health)]
public sealed class PlatformHealthController(PlatformHealth health, PlatformRetry retry) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await health.Get(ct));
    [HttpPost("test-email")] public async Task<IActionResult> Email(CancellationToken ct) => Ok(await health.TestEmail(ct));
    [HttpPost("runs/{id:int}/retry")] public async Task<IActionResult> Run(int id, CancellationToken ct) { await retry.Run(id, ct); return NoContent(); }
    [HttpPost("deliveries/{id:int}/retry")] public async Task<IActionResult> Delivery(int id, CancellationToken ct) { await retry.Delivery(id, ct); return NoContent(); }
}

[ApiController, Route("api/super-admin/audit"), Authorize(Roles = Access.Platform), PlatformPermission(PlatformPermissions.Audit)]
public sealed class PlatformAuditController(PlatformBusinesses businesses) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken ct) => Ok(await businesses.Audit(query, ct));
}

// Who works here and what the rules are: for a SuperAdmin only.
[ApiController, Route("api/super-admin"), Authorize(Roles = Access.Platform)]
public sealed class PlatformSettingsController(PlatformTeam team, PlatformRulesService rules) : ControllerBase
{
    [HttpGet("team")] public async Task<IActionResult> Team(CancellationToken ct) => Ok(await team.List(ct));
    [HttpPost("team"), Transactional("Add team member", "team")] public async Task<IActionResult> Add(TeamMember input) => StatusCode(StatusCodes.Status201Created, await team.Add(input));
    [HttpPut("team/{id:int}"), Transactional("Change team member", "team")] public async Task<IActionResult> Change(int id, TeamChange input) { await team.Change(id, input); return NoContent(); }
    [HttpGet("settings")] public async Task<IActionResult> Settings(CancellationToken ct) => Ok(await rules.Get(ct));
    [HttpPut("settings"), Transactional("Change platform settings", "settings")] public async Task<IActionResult> Save([Required] PlatformRules input, CancellationToken ct) { await rules.Save(input, ct); return NoContent(); }
}
