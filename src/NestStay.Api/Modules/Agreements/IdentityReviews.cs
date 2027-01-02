using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Agreements;

public sealed record IdentityConsent(bool Consent, string Method, int? DocumentId = null);
public sealed record ReviewDecision(int DocumentId, string Decision);

public sealed class IdentityReviews(NestStayDbContext db, ITenantContext tenant, AuditScope audit,
    IKycProvider provider, AfterCommit after, Throttle throttle)
{
    const string Manual = "Manual";
    const string ManualConsent = "I authorize the property owner to review my selected identity document to confirm my identity for this stay.";
    string DigitalConsent => $"I authorize {provider.Name} to check my identity for this stay and share the result with my property. NestStay sends only a request reference.";
    bool Enabled => provider.Configured && provider.Name.Length is > 0 and <= 80 && provider.Name != Manual;

    async Task<int?> Evidence(int residentId) =>
        await db.ResidentDocuments.Where(x => x.ResidentId == residentId && x.DocumentType == "Identity" && x.IsCurrent && x.Status != "Rejected")
            .OrderByDescending(x => x.Id).Select(x => (int?)x.Id).FirstOrDefaultAsync();

    public async Task<object> Mine(Resident resident) => new
    {
        documentId = await Evidence(resident.Id),
        manualConsent = ManualConsent, provider = Enabled ? provider.Name : null,
        providerConsent = Enabled ? DigitalConsent : null,
        history = await db.Set<IdentityReview>().AsNoTracking().Where(x => x.ResidentId == resident.Id)
            .OrderByDescending(x => x.Id).Take(30)
            .Select(x => new { x.Id, x.Method, x.Status, x.Consent, x.CreatedAt, x.CompletedAt }).ToListAsync()
    };

    public async Task<object> List(ListQuery query, CancellationToken ct)
    {
        var rows = from check in db.Set<IdentityReview>().AsNoTracking()
                   join resident in db.Residents on check.ResidentId equals resident.Id
                   join property in db.Properties on check.PropertyId equals property.Id
                   select new { check.Id, check.PropertyId, check.ResidentId, Resident = resident.Name, Property = property.Name,
                       check.Method, check.Status, check.Consent, check.CreatedAt, check.CompletedAt,
                       DocumentId = check.Status == "Manual review" ? check.DocumentId : null };
        if (query.PropertyId is { } propertyId) rows = rows.Where(x => x.PropertyId == propertyId);
        if (query.Term is { } term) rows = rows.Where(x => x.Resident.ToLower().Contains(term));
        if (query.Status is { Length: > 0 } status) rows = rows.Where(x => x.Status == status);
        return await rows.OrderByDescending(x => x.Id).ToPage(query, ct);
    }

    public async Task<int> Request(Resident resident, IdentityConsent input)
    {
        if (!input.Consent) throw ApiException.Invalid("Your consent is required for an identity check.");
        if (input.Method == Manual)
        {
            if (input.DocumentId == null || await Evidence(resident.Id) != input.DocumentId)
                throw ApiException.Conflict("Upload an identity document or refresh to check the current document.");
        }
        else if (!Enabled || input.Method != provider.Name || input.DocumentId != null)
            throw ApiException.Unavailable("This identity provider is unavailable. You can choose manual review.");
        if (await db.Set<IdentityReview>().AnyAsync(x => x.ResidentId == resident.Id && x.CompletedAt == null))
            throw ApiException.Conflict("An identity review is already open. Withdraw it first.");
        var manual = input.Method == Manual;
        var check = new IdentityReview
        {
            PropertyId = resident.Room!.PropertyId, ResidentId = resident.Id, ConsentedBy = tenant.UserId,
            Method = input.Method, Consent = manual ? ManualConsent : DigitalConsent, DocumentId = input.DocumentId,
            Status = manual ? "Manual review" : "Pending"
        };
        db.Add(check);
        await db.SaveChangesAsync();
        audit.EntityId = check.Id;
        audit.Details = manual ? "Consent for manual review" : "Consent for provider check";
        if (manual) db.Notifications.Add(new Notification { Category = "kyc", Title = "Identity review requested",
            Body = "A resident has requested a manual document check.", Page = "Agreements" });
        else QueueCheck(check);
        return check.Id;
    }

    public async Task Update(int id, Resident resident, bool withdraw)
    {
        var request = await db.Set<IdentityReview>().SingleOrDefaultAsync(x => x.Id == id && x.ResidentId == resident.Id)
            ?? throw ApiException.NotFound();
        if (request.CompletedAt != null) throw ApiException.Conflict("This review has already closed.");
        if (withdraw)
        {
            request.Status = "Withdrawn";
            request.CompletedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            if (request.PropertyId != resident.Room!.PropertyId || request.Status != "Pending" || !Enabled || provider.Name != request.Method)
                throw ApiException.Conflict("This check cannot be refreshed. Withdraw it to request manual review.");
            QueueCheck(request);
        }
    }

    void QueueCheck(IdentityReview check)
    {
        if (!throttle.TryTake($"identity:{tenant.TenantId}:{tenant.UserId}", 6, TimeSpan.FromMinutes(5)))
            throw ApiException.TooMany("Wait a few minutes before checking again.");
        // Contact the adapter only after the consent has committed. Never overwrite a withdrawn request.
        after.Add(async () =>
        {
            if (!await db.Set<IdentityReview>().AnyAsync(x => x.Id == check.Id && x.Status == "Pending")) return;
            CheckResult result;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { result = await provider.Check(tenant.TenantId, check.Reference, timeout.Token); }
            catch (Exception) { result = CheckResult.Failed; }
            if (result == CheckResult.Pending) return;
            await using var transaction = await db.BeginExclusive(tenant.TenantId);
            var status = result switch { CheckResult.Match => "Provider match", CheckResult.NoMatch => "Provider mismatch", _ => "Provider failed" };
            if (await db.Set<IdentityReview>().Where(x => x.Id == check.Id && x.Status == "Pending" && x.Method == provider.Name)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, status).SetProperty(x => x.CompletedAt, DateTimeOffset.UtcNow)) == 1)
            {
                db.AuditEntries.Add(new AuditEntry { Action = "Provider result", Entity = "kyc", EntityId = check.Id, Details = status });
                await db.SaveChangesAsync();
            }
            await transaction.CommitAsync();
        });
    }

    public async Task Review(int id, ReviewDecision input)
    {
        var check = await db.Set<IdentityReview>().SingleOrDefaultAsync(x => x.Id == id) ?? throw ApiException.NotFound();
        if (check.Status != "Manual review" || check.Method != Manual || check.DocumentId != input.DocumentId)
            throw ApiException.Conflict("There is no open consent for this document.");
        if (input.Decision is not ("accept" or "decline")) throw ApiException.Invalid("Choose an outcome.");
        if (input.Decision == "accept" && (await Evidence(check.ResidentId) != input.DocumentId ||
            !await db.Residents.AnyAsync(r => r.Id == check.ResidentId && r.Status == "Active" && r.Room!.PropertyId == check.PropertyId)))
            throw ApiException.Conflict("The stay or document changed. Decline this request and ask for fresh consent.");
        audit.Details = check.Status = input.Decision == "accept" ? "Manually accepted" : "Manually declined";
        check.CompletedAt = DateTimeOffset.UtcNow;
        db.Notifications.Add(new Notification { Category = "kyc", Title = "Identity review complete",
            Body = "Open My Documents to see the outcome.", UserId = check.ConsentedBy, Page = "My Documents" });
    }
}
