using Microsoft.Extensions.DependencyInjection.Extensions;
using NestStay.Api.Common;

namespace NestStay.Api.Modules.Agreements;

public enum CheckResult { Pending, Match, NoMatch, Failed }

// A provider handles its own identity collection. Its authenticated adapter must bind results to the
// tenant and request reference. Make create-or-read idempotent to recover after a lost response.
public interface IKycProvider
{
    bool Configured { get; }
    string Name { get; }
    Task<CheckResult> Check(int tenantId, Guid reference, CancellationToken cancellationToken);
}

// Kept entirely separate from ordinary acknowledgements. No request is sent on owner approval.
public interface IESignatureProvider
{
    bool Configured { get; }
    Task<string> Request(int tenantId, int agreementId, Stream document, CancellationToken cancellationToken);
}

internal sealed class DisabledVerification : IKycProvider, IESignatureProvider
{
    public bool Configured => false;
    public string Name => "";
    public Task<CheckResult> Check(int tenantId, Guid reference, CancellationToken cancellationToken) =>
        throw ApiException.Unavailable("Digital identity checks are unavailable.");
    public Task<string> Request(int tenantId, int agreementId, Stream document, CancellationToken cancellationToken) =>
        throw ApiException.Unavailable("Electronic signatures are unavailable.");
}

public static class AgreementServices
{
    public static IServiceCollection AddAgreements(this IServiceCollection services)
    {
        services.TryAddSingleton<IKycProvider, DisabledVerification>();
        services.TryAddSingleton<IESignatureProvider, DisabledVerification>();
        return services.AddScoped<AgreementService>().AddScoped<IdentityReviews>();
    }
}
