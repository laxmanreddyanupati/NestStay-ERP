using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Payments;

// Finds the workspace a message is for and checks its signature before anything else sees it.
public sealed class WebhookDoor(NestStayDbContext lookup, WorkspaceScopes scopes, ILogger<WebhookDoor> logger)
{
    public async Task Receive(string key, byte[] body, string signature, string eventId, CancellationToken cancellationToken)
    {
        var tenantId = await lookup.GatewayAccounts.IgnoreQueryFilters().Where(a => a.WebhookKey == key).Select(a => a.TenantId).SingleOrDefaultAsync(cancellationToken);
        if (tenantId == 0) throw ApiException.NotFound("Not found.");
        await using var scope = scopes.For(tenantId);
        var payments = scope.ServiceProvider.GetRequiredService<OnlinePayments>();
        if (!await payments.Genuine(body, signature)) { logger.LogWarning("A payment message for tenant {TenantId} had a wrong signature", tenantId); throw ApiException.Invalid("The signature is not valid."); }
        await payments.Receive(body, eventId, cancellationToken);
    }
}
