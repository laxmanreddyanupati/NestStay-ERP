using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using NestStay.Infrastructure;

namespace NestStay.Api.Common;

// Secret links. The raw token is shown once and only its hash is stored, so a copy of the database opens nothing.
public static class Tokens
{
    public static string New() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string? token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? "")));
}

// Work for someone without an account, whose link has already been matched to one workspace. The services in the scope
// see that workspace and nothing else, exactly as a signed-in member would.
public sealed class WorkspaceScopes(IServiceScopeFactory scopes)
{
    public AsyncServiceScope For(int tenantId)
    {
        if (tenantId <= 0) throw new InvalidOperationException("A workspace is required.");
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().UseBackgroundTenant(tenantId);
        return scope;
    }
}
