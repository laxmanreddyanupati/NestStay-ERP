using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Automation;
using NestStay.Api.Modules.Residents;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Agreements;

public sealed record TermsInput(int Revision, [Required, MaxLength(6000)] string Terms,
    [Required, MaxLength(3000)] string Rules, [Range(0, 365)] int NoticeDays);
public sealed record IssueAgreement(int ResidentId, int PropertyId, int PreviousVersion, int Revision,
    DateOnly StartsOn, DateOnly EndsOn);
public sealed record Confirmation(bool Confirmed);
public sealed record AgreementPreparation(int ResidentId, int PropertyId, string Details, TermsInput Template,
    DateOnly JoinedOn, int PreviousVersion, string? PreviousStatus);

public sealed class AgreementService(NestStayDbContext db, ITenantContext tenant, AuditScope audit, FileStore store,
    IConfiguration config, CommunicationService messages, EntitlementService entitlements, BrandingService branding)
{
    public async Task<TermsInput> Template(int propertyId)
    {
        var property = await db.Properties.AsNoTracking().SingleOrDefaultAsync(x => x.Id == propertyId && !x.IsArchived)
            ?? throw ApiException.NotFound("Property not found.");
        var saved = await db.Set<AgreementTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.PropertyId == propertyId);
        return saved == null ? new(0, "", property.HouseRules, property.NoticeDays)
            : new(saved.Revision, saved.Terms, saved.Rules, saved.NoticeDays);
    }

    // The PDF writer uses built-in fonts. Never silently replace unsupported characters in a contract.
    static string Printable(string text)
    {
        var normalized = text.Trim().ReplaceLineEndings("\n").Replace('’', '\'').Replace('‘', '\'')
            .Replace('“', '"').Replace('”', '"').Replace('–', '-').Replace('—', '-').Replace("₹", "INR ").Replace('\t', ' ');
        if (normalized.Any(c => c != '\n' && (c < ' ' || c is >= '\u007f' and <= '\u009f' or > '\u00ff')))
            throw ApiException.Invalid("The PDF font supports Latin text only. Use the document vault for a multilingual agreement.");
        if (normalized.Count(c => c == '\n') > 250) throw ApiException.Invalid("Use fewer than 250 paragraph breaks.");
        return normalized;
    }

    public async Task SaveTemplate(int propertyId, TermsInput input)
    {
        var terms = Printable(input.Terms);
        var rules = Printable(input.Rules);
        if (terms.Length is 0 or > 6000 || rules.Length is 0 or > 3000) throw ApiException.Invalid("Enter terms and rules within the character limits.");
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived)) throw ApiException.NotFound();
        var row = await db.Set<AgreementTemplate>().SingleOrDefaultAsync(t => t.PropertyId == propertyId);
        if (row == null) db.Add(row = new AgreementTemplate { PropertyId = propertyId });
        if (row.Revision != input.Revision) throw ApiException.Conflict("The template changed. Reload before saving.");
        (row.Terms, row.Rules, row.NoticeDays) = (terms, rules, input.NoticeDays);
        audit.Details = $"Property {propertyId}, revision {++row.Revision}";
    }

    public async Task<AgreementPreparation> Prepare(int residentId)
    {
        var r = await db.Residents.AsNoTracking().Include(x => x.Room).ThenInclude(x => x!.Property)
            .SingleOrDefaultAsync(x => x.Id == residentId && x.Status == "Active" && x.RoomId != null)
            ?? throw ApiException.NotFound("Active stay not found.");
        var property = r.Room!.Property!;
        var template = await Template(property.Id);
        var prior = await db.Set<RentalAgreement>().AsNoTracking().Where(x => x.ResidentId == residentId)
            .OrderByDescending(x => x.Version).Select(x => new { x.Version, x.Status }).FirstOrDefaultAsync();
        var details = Printable($"Resident  {r.Name} (RES-{r.Id:D6})\nProperty  {property.Name}\nRoom  {r.Room.Number}    Bed  {r.Bed}\n" +
            $"Rent  {Pdf.Amount(r.Rent)} ({r.RentPlan})\n" +
            (r.DepositAgreed is { } agreed ? $"Deposit agreed  {Pdf.Amount(agreed)}" : $"Deposit received  {Pdf.Amount(r.Deposit)}"));
        return new(r.Id, property.Id, details, template, r.JoinedOn, prior?.Version ?? 0, prior?.Status);
    }

    public async Task<object> Issue(IssueAgreement input, CancellationToken ct)
    {
        var data = await Prepare(input.ResidentId);
        if (data.PropertyId != input.PropertyId || data.PreviousVersion != input.PreviousVersion || data.Template.Revision != input.Revision)
            throw ApiException.Conflict("The stay, terms or previous version changed. Reopen this agreement.");
        if (input.Revision == 0) throw ApiException.Conflict("Save a template for this property first.");
        if (input.StartsOn < data.JoinedOn || input.EndsOn <= input.StartsOn || input.EndsOn < Clock.Today)
            throw ApiException.Invalid("Start on or after move-in and choose a later end date that has not passed.");
        var version = data.PreviousVersion + 1;
        var terms = data.Template;
        var text = $"{data.Details}\nFrom  {input.StartsOn:yyyy-MM-dd}    Until  {input.EndsOn:yyyy-MM-dd}\nNotice period  {terms.NoticeDays} days" +
            $"\n\nProperty terms\n{terms.Terms}\n\nHouse rules\n{terms.Rules}";
        var pdf = Pdf.Paragraphs("Rental agreement", $"Version {version}   /   Property template {terms.Revision}",
            text, "Check the approval history in NestStay. Acknowledgement does not constitute a verified electronic signature.", await branding.ForDocuments(ct));
        var (key, inline) = await store.Save(tenant.TenantId, "documents", pdf, "application/pdf", ct);
        try
        {
            await using var transaction = await db.BeginExclusive(tenant.TenantId, ct);
            if (await Prepare(data.ResidentId) != data) throw ApiException.Conflict("The stay or agreement changed. Reopen this agreement.");
            if (!(await db.AllDocumentKinds()).Any(k => k.Type == "Agreement" && k.Enabled))
                throw ApiException.Conflict("Enable rental agreements in document settings first.");
            await db.CheckDocumentSpace(tenant.TenantId, data.ResidentId, pdf.Length, config, ct, entitlements);
            var prior = await db.Set<RentalAgreement>().SingleOrDefaultAsync(a => a.ResidentId == data.ResidentId && a.Version == data.PreviousVersion, ct);
            if (prior is { Status: "Awaiting resident" or "Awaiting owner" })
            {
                prior.Status = "Superseded";
                await Record(prior, prior.Status, "Replaced before approval");
            }
            var document = new ResidentDocument
            {
                ResidentId = data.ResidentId, DocumentType = "Agreement", FileName = $"Agreement-{data.ResidentId}-v{version}.pdf",
                ContentType = "application/pdf", SizeBytes = pdf.Length, Content = inline, StorageKey = key,
                Status = "Issued", IsCurrent = false, ExpiresOn = input.EndsOn, UploadedByUserId = tenant.UserId
            };
            db.ResidentDocuments.Add(document);
            await db.SaveChangesAsync(ct);
            var agreement = new RentalAgreement
            {
                ResidentId = data.ResidentId, PropertyId = data.PropertyId, DocumentId = document.Id, Version = version,
                StartsOn = input.StartsOn, EndsOn = input.EndsOn, Text = text
            };
            db.Add(agreement);
            await db.SaveChangesAsync(ct);
            await Record(agreement, "Issued", "Sent for resident acknowledgement");
            db.AuditEntries.Add(new AuditEntry { Action = "Issue agreement", Entity = "agreements", EntityId = agreement.Id, UserId = tenant.UserId, Details = $"Version {version}" });
            await NotifyResident(agreement, "Your new rental agreement is ready to review in My Documents.", ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new { agreement.Id, agreement.Version, agreement.DocumentId };
        }
        catch { await store.Discard(key); throw; }
    }

    async Task NotifyResident(RentalAgreement a, string detail, CancellationToken ct)
    {
        var userId = await db.Users.Where(u => u.TenantId == tenant.TenantId && u.ResidentId == a.ResidentId && u.Role == "Resident")
            .Select(u => (int?)u.Id).SingleOrDefaultAsync(ct);
        if (userId is { } user)
            await messages.Queue("agreement", $"agreement:{a.Id}:{a.Status}", a.PropertyId, user, detail, ["InApp", "Email"], "My Documents", ct: ct);
    }

    async Task<ResidentDocument> Record(RentalAgreement a, string status, string note)
    {
        var doc = await db.ResidentDocuments.SingleAsync(x => x.Id == a.DocumentId && x.ResidentId == a.ResidentId);
        doc.Status = status;
        db.DocumentEvents.Add(new DocumentEvent { DocumentId = doc.Id, Status = status, Note = note, UserId = tenant.UserId });
        return doc;
    }

    public async Task Respond(int id, Resident resident, bool renewal, Confirmation input)
    {
        if (!input.Confirmed) throw ApiException.Invalid("Confirm your choice.");
        var a = await db.Set<RentalAgreement>().SingleOrDefaultAsync(x => x.Id == id && x.ResidentId == resident.Id && x.PropertyId == resident.Room!.PropertyId)
            ?? throw ApiException.NotFound();
        if (renewal)
        {
            if (a.Status != "Approved" || !await db.ResidentDocuments.AnyAsync(x => x.Id == a.DocumentId && x.IsCurrent))
                throw ApiException.Conflict("Only the current agreement can be renewed.");
            a.Status = "Renewal requested";
            a.RenewalRequestedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            if (a.Status != "Awaiting resident" || a.EndsOn < Clock.Today) throw ApiException.Conflict("This version cannot be acknowledged.");
            a.Status = "Awaiting owner";
            a.AcknowledgedAt = DateTimeOffset.UtcNow;
            await Record(a, "Acknowledged", "Resident acknowledged the agreement");
        }
        db.Notifications.Add(new Notification { Category = "agreement", Title = renewal ? "Renewal requested" : "Agreement ready for approval",
            Body = $"Review version {a.Version} for {resident.Name}.", Page = "Agreements" });
    }

    public async Task Approve(int id, Confirmation input, CancellationToken ct)
    {
        if (!input.Confirmed) throw ApiException.Invalid("Confirm approval of this version.");
        var a = await db.Set<RentalAgreement>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound();
        if (a.Status != "Awaiting owner" || a.EndsOn < Clock.Today ||
            !await db.Residents.AnyAsync(x => x.Id == a.ResidentId && x.Status == "Active" && x.Room!.PropertyId == a.PropertyId, ct))
            throw ApiException.Conflict("Approval requires a current stay and an acknowledged, unexpired version.");
        var docs = await db.ResidentDocuments.Where(x => x.ResidentId == a.ResidentId && x.DocumentType == "Agreement" && x.IsCurrent).ToListAsync(ct);
        foreach (var doc in docs) doc.IsCurrent = false;
        foreach (var old in await db.Set<RentalAgreement>().Where(x => x.ResidentId == a.ResidentId &&
                     (x.Status == "Approved" || x.Status == "Renewal requested")).ToListAsync(ct))
            old.Status = "Superseded";
        var approved = await Record(a, "Approved", "Owner approved the acknowledged version");
        approved.IsCurrent = true;
        approved.ReplacedDocumentId = docs.Max(x => (int?)x.Id);
        a.Status = "Approved";
        a.ApprovedAt = DateTimeOffset.UtcNow;
        await NotifyResident(a, "Your rental agreement has been approved. View it in My Documents.", ct);
    }

    public async Task<object> List(ListQuery q, CancellationToken ct)
    {
        var rows = from a in db.Set<RentalAgreement>().AsNoTracking()
                   join r in db.Residents on a.ResidentId equals r.Id
                   join p in db.Properties on a.PropertyId equals p.Id
                   join d in db.ResidentDocuments on a.DocumentId equals d.Id
                   select new { a.Id, a.Version, a.ResidentId, a.PropertyId, a.DocumentId, a.StartsOn, a.EndsOn,
                       a.AcknowledgedAt, a.ApprovedAt, a.RenewalRequestedAt, a.CreatedAt, a.Text,
                       Status = a.ApprovedAt != null && !d.IsCurrent ? "Superseded" : a.Status,
                       Resident = r.Name, Property = p.Name, d.IsCurrent };
        if (q.Term is { } term) rows = rows.Where(x => x.Resident.ToLower().Contains(term));
        if (q.PropertyId is { } property) rows = rows.Where(x => x.PropertyId == property);
        if (q.ResidentId is { } resident) rows = rows.Where(x => x.ResidentId == resident);
        if (q.Status is "Expiring" or "Expired")
        {
            var today = Clock.Today;
            var horizon = today.AddDays(30);
            rows = q.Status == "Expired" ? rows.Where(x => x.IsCurrent && x.EndsOn < today) :
                rows.Where(x => x.IsCurrent && x.EndsOn >= today && x.EndsOn <= horizon);
        }
        else if (q.Status is { Length: > 0 } status) rows = rows.Where(x => x.Status == status);
        return await rows.OrderByDescending(x => x.Id).ToPage(q, ct);
    }
}
