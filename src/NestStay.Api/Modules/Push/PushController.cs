using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NestStay.Api.Common;

namespace NestStay.Api.Modules.Push;

public static class PushModule
{
    public static IServiceCollection AddPush(this IServiceCollection services)
    {
        // The endpoint path is a capability and must never appear in HTTP client logs.
        services.AddHttpClient("push", c => c.Timeout = TimeSpan.FromSeconds(8)).RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        return services.AddScoped<PushService>();
    }
}

public sealed record PushInput(string Endpoint);

[ApiController, Route("api/push/subscription"), Authorize(Roles = Access.Staff + "," + Access.Resident), Saas.OpenWhenExpired]
public sealed class PushController(PushService push) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> State(CancellationToken ct) => Ok(await push.State(ct));

    [HttpPut, EnableRateLimiting("accounts"), Transactional("Subscribe", "Web push")]
    public async Task<IActionResult> Subscribe(PushInput input, CancellationToken ct)
    {
        await push.Subscribe(input, ct);
        return NoContent();
    }

    [HttpDelete, Transactional("Unsubscribe", "Web push")]
    public async Task<IActionResult> Unsubscribe(CancellationToken ct)
    {
        await push.Unsubscribe(ct);
        return NoContent();
    }
}
