using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Residents;

namespace NestStay.Api.Modules.Payments;

[ApiController, Route("api/payment-gateway"), Authorize(Roles = Access.Owners)]
public sealed class GatewayController(OnlinePayments payments) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get() => Ok(await payments.Settings());
    [HttpPut, Transactional("Payment gateway", "workspace")] public async Task<IActionResult> Save(GatewaySettings input) => Ok(await payments.SaveSettings(input));
    [HttpPost("check")] public async Task<IActionResult> Check(CancellationToken cancellationToken) => Ok(await payments.CheckSettings(cancellationToken));
    [HttpPost("refunds/{id:int}")] public async Task<IActionResult> Refund(int id, CancellationToken cancellationToken) => Ok(await payments.SendRefund(id, cancellationToken));
}

[ApiController, Route("api/online-payments"), Authorize(Roles = Access.Finance)]
public sealed class OnlinePaymentsController(OnlinePayments payments) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => payments.Orders(query).ToResult(query, "online-payments", cancellationToken);
    [HttpGet("unmatched")] public async Task<IActionResult> Unmatched() => Ok(await payments.Unmatched());
    [HttpPost("sync")] public async Task<IActionResult> Sync(CancellationToken cancellationToken) => Ok(await payments.Sync(cancellationToken));
}

// Whoever sends a message must sign it. Until the signature is checked, nothing in the message is used.
[ApiController, Route("api/public/gateway"), AllowAnonymous, EnableRateLimiting("gateway")]
public sealed class GatewayMessagesController(WebhookDoor door) : ControllerBase
{
    [HttpPost("{key}"), RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> Receive(string key, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        await Request.Body.CopyToAsync(stream, cancellationToken);
        await door.Receive(key, stream.ToArray(), Request.Headers["X-Razorpay-Signature"].ToString(), Request.Headers["X-Razorpay-Event-Id"].ToString(), cancellationToken);
        return Ok(new { received = true });
    }
}

[ApiController, Route("api/resident/online-payments"), Authorize(Roles = Access.Resident), Saas.OpenWhenExpired]
public sealed class ResidentPaymentsController(OnlinePayments payments, PortalService portal) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List() => Ok(await payments.Mine((await portal.Current()).Id));
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id) => Ok(await payments.Status(id, (await portal.Current()).Id));
    [HttpPost, EnableRateLimiting("accounts")] public async Task<IActionResult> Start(PayOnline input, CancellationToken cancellationToken) => Ok(await payments.Start((await portal.Current()).Id, input, IdempotencyKey.From(Request), cancellationToken));
    [HttpPost("{id:int}/verify")] public async Task<IActionResult> Verify(int id, PaymentProof input, CancellationToken cancellationToken) => Ok(await payments.Verify(id, (await portal.Current()).Id, input, cancellationToken));
    [HttpPost("{id:int}/cancel"), RetryOnConflict] public async Task<IActionResult> Cancel(int id) { await payments.Cancel(id, (await portal.Current()).Id); return NoContent(); }
}
