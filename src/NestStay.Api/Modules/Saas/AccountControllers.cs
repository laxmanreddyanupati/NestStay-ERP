using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Payments;

namespace NestStay.Api.Modules.Saas;

public sealed record NextPlan(int PlanId, string Cycle);
public sealed record CancelInput([System.ComponentModel.DataAnnotations.MaxLength(300)] string? Reason);

// What a business pays NestStay. Nothing here touches a resident's rent.
[ApiController, Route("api/subscription"), Authorize(Roles = Access.Owners), AlwaysOpen]
public sealed class SubscriptionController(SubscriptionService subscriptions, SubscriptionBilling billing, PlanService plans) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await subscriptions.View(ct));
    [HttpGet("plans")] public async Task<IActionResult> Plans(CancellationToken ct) => Ok(await plans.Public(ct));
    [HttpGet("quote")] public async Task<IActionResult> Quote(int planId, string cycle, string? promoCode, CancellationToken ct) => Ok(await subscriptions.Quote(planId, cycle, promoCode, ct));
    [HttpPost("order"), RetryOnConflict] public async Task<IActionResult> Order(PlanOrder input, CancellationToken ct) => Ok(await billing.Order(input, IdempotencyKey.From(Request), ct));
    [HttpPost("next"), Transactional("Choose next plan", "subscription")] public async Task<IActionResult> Next(NextPlan input, CancellationToken ct) { await subscriptions.PlanNext(input.PlanId, input.Cycle, ct); return NoContent(); }
    [HttpPost("cancel"), Transactional("Cancel plan", "subscription")] public async Task<IActionResult> Cancel(CancelInput input, CancellationToken ct) { await subscriptions.Cancel(input.Reason ?? "", ct); return NoContent(); }
    [HttpPost("resume"), Transactional("Continue plan", "subscription")] public async Task<IActionResult> Resume(CancellationToken ct) { await subscriptions.Resume(ct); return NoContent(); }
    [HttpGet("history")] public Task<IActionResult> History([FromQuery] ListQuery query, CancellationToken ct) => subscriptions.History().ToResult(query, "subscription-history", ct);
    [HttpGet("invoices")] public async Task<IActionResult> Invoices(CancellationToken ct) => Ok(await billing.List(ct));
    [HttpGet("invoices/{id:int}/pdf")] public async Task<IActionResult> Pdf(int id, CancellationToken ct) { var (content, name) = await billing.InvoicePdf(id, ct); return FileRules.Private(Response, content, "application/pdf", name); }
    [HttpPost("invoices/{id:int}/pay"), EnableRateLimiting("accounts")] public async Task<IActionResult> Pay(int id, CancellationToken ct) => Ok(await billing.Pay(id, ct));
    [HttpPost("payments/{id:int}/verify")] public async Task<IActionResult> Verify(int id, PaymentProof input, CancellationToken ct) => Ok(await billing.Verify(id, input, ct));
    [HttpGet("payments/{id:int}/receipt")] public async Task<IActionResult> Receipt(int id, CancellationToken ct) { var (content, name) = await billing.ReceiptPdf(id, ct); return FileRules.Private(Response, content, "application/pdf", name); }
}

[ApiController, Route("api/account"), Authorize(Roles = Access.Owners), AlwaysOpen]
public sealed class AccountController(BusinessAccount account) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await account.Get(ct));
    [HttpPut, Transactional("Change business details", "account")] public async Task<IActionResult> Save(BusinessInput input, CancellationToken ct) { await account.Save(input, ct); return NoContent(); }
    [HttpPost("support-access"), Transactional("Allow support access", "account")] public async Task<IActionResult> Grant(AccessGrant input, CancellationToken ct) => Ok(await account.Grant(input, ct));
    [HttpDelete("support-access"), Transactional("End support access", "account")] public async Task<IActionResult> Withdraw(CancellationToken ct) { await account.Withdraw(ct); return NoContent(); }
    [HttpGet("export"), EnableRateLimiting("public")] public async Task<IActionResult> Export(CancellationToken ct) => FileRules.Private(Response, await account.Export(ct), "application/zip", $"NestStay-records-{Clock.Today:yyyy-MM-dd}.zip");
}

// Everyone who signs in asks this first: what the workspace may use, and whether it is open.
[ApiController, Route("api/account-state"), Authorize(Roles = Access.Staff + "," + Access.Resident), AlwaysOpen]
public sealed class AccountStateController(BusinessAccount account) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await account.State(ct));
}

[ApiController, Route("api/branding")]
public sealed class BrandingController(BrandingService branding) : ControllerBase
{
    [Authorize(Roles = Access.Staff + "," + Access.Resident), AlwaysOpen, HttpGet] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await branding.Public(ct));
    [Authorize(Roles = Access.Staff + "," + Access.Resident), AlwaysOpen, HttpGet("logo")] public async Task<IActionResult> Logo(CancellationToken ct) { var (content, type) = await branding.Logo(ct); return FileRules.Private(Response, content, type, null); }
    [Authorize(Roles = Access.Owners), HttpGet("settings")] public async Task<IActionResult> Settings(CancellationToken ct) => Ok(await branding.Settings(ct));
    [Authorize(Roles = Access.Owners), HttpPut, Transactional("Change branding", "account")] public async Task<IActionResult> Save(BrandInput input, CancellationToken ct) { await branding.Save(input, ct); return NoContent(); }
    [Authorize(Roles = Access.Owners), HttpPut("logo"), RequestSizeLimit(512 * 1024)] public async Task<IActionResult> SaveLogo(IFormFile? file, CancellationToken ct) { await branding.SaveLogo(file, ct); return NoContent(); }
    [Authorize(Roles = Access.Owners), HttpPut("domain"), Transactional("Change domain", "account")] public async Task<IActionResult> Domain(DomainInput input, CancellationToken ct) { await branding.SaveDomain(input, ct); return NoContent(); }
}

[ApiController, Route("api/usage"), Authorize(Roles = Access.Owners), AlwaysOpen]
public sealed class UsageController(UsageService usage) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await usage.Get(ct));
}

[ApiController, Route("api/setup"), Authorize(Roles = Access.Owners)]
public sealed class SetupController(SetupGuide guide) : ControllerBase
{
    [HttpGet, AlwaysOpen] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await guide.Get(ct));
    [HttpPost("steps"), Transactional("Finish setup step", "account")] public async Task<IActionResult> Mark(StepInput input, CancellationToken ct) { await guide.Mark(input.Step, ct); return NoContent(); }
    [HttpPost("finish"), Transactional("Finish setup", "account")] public async Task<IActionResult> Finish(CancellationToken ct) { await guide.Finish(ct); return NoContent(); }
    [HttpPost("contact/code"), AlwaysOpen, EnableRateLimiting("accounts"), Transactional("Ask for contact code", "account")] public async Task<IActionResult> Code(ContactCode input, CancellationToken ct) => Accepted(await guide.SendCode(input.Channel, ct));
    [HttpPost("contact/confirm"), AlwaysOpen, EnableRateLimiting("accounts")] public async Task<IActionResult> Confirm(ContactCode input, CancellationToken ct) { await guide.ConfirmCode(input.Channel, input.Code ?? "", ct); return NoContent(); }
}

[ApiController, Route("api/support"), Authorize(Roles = Access.Owners), AlwaysOpen]
public sealed class SupportController(SupportService support) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken ct) => support.List(query).ToResult(query, "support-tickets", ct);
    [HttpPost, Transactional("Open support ticket", "support")] public async Task<IActionResult> Create(TicketInput input, CancellationToken ct) => StatusCode(StatusCodes.Status201Created, await support.Create(input, await support.Customer(ct), ct));
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id, CancellationToken ct) => Ok(await support.Get(id, false, ct));
    [HttpPost("{id:int}/messages"), Transactional("Reply to support ticket", "support")] public async Task<IActionResult> Reply(int id, TicketReply input, CancellationToken ct) => Ok(new { id = await support.Reply(id, input, await support.Customer(ct), ct) });
    [HttpPost("{id:int}/messages/{messageId:int}/files"), RequestSizeLimit(6 * 1024 * 1024), EnableRateLimiting("public-files")] public async Task<IActionResult> Attach(int id, int messageId, IFormFile? file, CancellationToken ct) => Ok(await support.Attach(id, messageId, file, await support.Customer(ct), ct));
    [HttpGet("{id:int}/files/{fileId:int}")] public async Task<IActionResult> File(int id, int fileId, CancellationToken ct) { var (content, type, name) = await support.File(id, fileId, false, ct); return FileRules.Private(Response, content, type, name); }
    [HttpPost("{id:int}/close"), Transactional("Close support ticket", "support")] public async Task<IActionResult> Close(int id, CancellationToken ct) { await support.Close(id, await support.Customer(ct), ct); return NoContent(); }
    [HttpPost("{id:int}/open"), Transactional("Open support ticket again", "support")] public async Task<IActionResult> Open(int id, CancellationToken ct) { await support.Open(id, await support.Customer(ct), ct); return NoContent(); }
    [HttpPost("{id:int}/rating"), Transactional("Rate support", "support")] public async Task<IActionResult> Rate(int id, TicketFeedback input, CancellationToken ct) { await support.Rate(id, input, ct); return NoContent(); }
}

[ApiController, Route("api/announcements"), Authorize(Roles = Access.Owners), AlwaysOpen]
public sealed class AnnouncementsController(AnnouncementService announcements) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Mine(CancellationToken ct) => Ok(await announcements.Mine(ct));
}

// For the website, before anyone signs in.
[ApiController, Route("api/public"), AllowAnonymous]
public sealed class WebsiteController(PlanService plans, PlatformTeam team) : ControllerBase
{
    [HttpGet("plans"), EnableRateLimiting("public-files")] public async Task<IActionResult> Plans(CancellationToken ct) => Ok(await plans.Public(ct));
    [HttpPost("leads"), EnableRateLimiting("public")] public async Task<IActionResult> Enquire(LeadInput input, CancellationToken ct) => Accepted(await team.Enquire(input, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", ct));
}

// The payment provider reports subscription payments here. Messages about residents' rent have their own address and keys.
[ApiController, Route("api/public/platform-gateway"), AllowAnonymous, EnableRateLimiting("gateway")]
public sealed class PlatformGatewayController(SubscriptionBilling billing, WorkspaceScopes scopes) : ControllerBase
{
    [HttpPost, RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        using var stream = new MemoryStream();
        await Request.Body.CopyToAsync(stream, ct);
        var body = stream.ToArray();
        // The same answer for a wrong signature and for an address that is not in use.
        if (!billing.Genuine(body, Request.Headers["X-Razorpay-Signature"].ToString())) throw ApiException.NotFound();
        await billing.Receive(body, Request.Headers["X-Razorpay-Event-Id"].ToString(), scopes, ct);
        return Ok(new { received = true });
    }
}
