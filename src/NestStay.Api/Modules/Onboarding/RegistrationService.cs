using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Identity;
using NestStay.Api.Modules.Properties;
using NestStay.Api.Modules.Residents;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Onboarding;

using Onboarding = NestStay.Domain.Onboarding;

// The applicant's side. The link's token is the only credential: it opens one registration, until it expires, and can
// change it only while the property is waiting for the applicant.
public sealed class RegistrationService(NestStayDbContext lookup, WorkspaceScopes scopes, IConfiguration config, Throttle throttle)
{
    const long MaxBytes = DocumentService.MaxBytes;

    async Task<(int Tenant, int Id)> Open(string? token)
    {
        var hash = Tokens.Hash(token);
        var found = string.IsNullOrWhiteSpace(token) || token.Length > 100 ? null : await lookup.Onboardings.IgnoreQueryFilters().AsNoTracking().Where(o => o.TokenHash == hash && o.ExpiresAt > DateTimeOffset.UtcNow).Select(o => new { o.TenantId, o.Id }).SingleOrDefaultAsync();
        return found == null ? throw ApiException.NotFound("This registration link is invalid or has expired. Ask your property for a new one.") : (found.TenantId, found.Id);
    }

    // What was already sent stays visible, but nothing new is taken for a property that cannot act on it.
    static async Task MustBeOpen(IServiceProvider services, CancellationToken ct)
    {
        if ((await services.GetRequiredService<EntitlementService>().Current(ct)).Mode != AccessMode.Open) throw ApiException.Conflict("This property is not taking registrations at the moment. Please contact them.");
    }

    public async Task<object> Get(string? token)
    {
        var (tenant, id) = await Open(token);
        await using var scope = scopes.For(tenant);
        return await View(scope.ServiceProvider.GetRequiredService<NestStayDbContext>(), id);
    }

    static async Task<object> View(NestStayDbContext db, int id)
    {
        var o = await db.Onboardings.AsNoTracking().SingleAsync(x => x.Id == id);
        var p = await db.Properties.AsNoTracking().Where(x => x.Id == o.PropertyId).Select(x => new { x.Name, x.Location, x.Gender, x.CheckInTime, x.CheckOutTime, x.NoticeDays, x.DepositPolicy, x.VisitorPolicy, x.HouseRules, x.Phone }).SingleAsync();
        var editable = OnboardingService.Waiting.Contains(o.Status);
        var rooms = editable ? await db.Rooms.AsNoTracking().Where(r => r.PropertyId == o.PropertyId && !r.IsArchived).Select(r => new { r.Capacity, r.IsAc }).Distinct().ToListAsync() : [];
        var kinds = (await db.AllDocumentKinds()).Where(k => k.Enabled && k.Collected);
        return new
        {
            property = p, o.Status, editable, o.ReviewNote, o.ExpiresAt, o.SubmittedAt,
            // Once sent in, the link shows progress but no longer shows what was entered.
            details = editable ? new { o.Name, o.Phone, o.Email, o.DateOfBirth, o.Address, o.Occupation, o.Organization, o.EmergencyName, o.EmergencyPhone, o.GuardianName, o.GuardianPhone, o.JoiningOn, o.RoomPreference } : null,
            roomOptions = rooms.OrderBy(r => r.Capacity).ThenBy(r => r.IsAc).Select(r => Category(r.Capacity, r.IsAc)),
            kinds = editable ? kinds.Select(k => new { k.Type, k.Label, k.Required }) : null,
            documents = await db.OnboardingDocuments.AsNoTracking().Where(d => d.OnboardingId == id).OrderBy(d => d.Id).Select(d => new { d.DocumentType, fileName = editable ? d.FileName : "", d.Status, d.Note }).ToListAsync()
        };
    }

    public static string Category(int beds, bool ac) => $"{beds switch { 1 => "Single", 2 => "Double sharing", 3 => "Triple sharing", _ => $"{beds} sharing" }}, {(ac ? "AC" : "non-AC")}";

    static async Task<Onboarding> Editable(NestStayDbContext db, int id)
    {
        var item = await db.Onboardings.SingleAsync(o => o.Id == id);
        return OnboardingService.Waiting.Contains(item.Status) ? item : throw ApiException.Conflict("Your registration has already been sent. Contact your property to change it.");
    }

    public async Task<object> AddDocument(string? token, string? type, IFormFile? file, CancellationToken cancellationToken)
    {
        var (tenant, id) = await Open(token);
        if (!throttle.TryTake($"registration-upload:{id}", 60, TimeSpan.FromDays(1))) throw ApiException.TooMany("Too many uploads today. Try again tomorrow.");
        if (file is null || file.Length == 0 || file.Length > MaxBytes || file.ContentType is not ("image/jpeg" or "image/png" or "application/pdf")) throw ApiException.Invalid("Choose a JPG, PNG or PDF file up to 10 MB.");
        await using var scope = scopes.For(tenant);
        await MustBeOpen(scope.ServiceProvider, cancellationToken);
        var (db, files) = (scope.ServiceProvider.GetRequiredService<NestStayDbContext>(), scope.ServiceProvider.GetRequiredService<FileStore>());
        await Editable(db, id);
        if (!(await db.AllDocumentKinds()).Any(k => k.Type == type && k.Enabled && k.Collected)) throw ApiException.Invalid("Choose one of the listed documents.");
        if (type == "Photo" && file.ContentType == "application/pdf") throw ApiException.Invalid("Choose a JPG or PNG photograph.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, cancellationToken);
        var bytes = stream.ToArray();
        if (!FileRules.Matches(file.ContentType, bytes)) throw ApiException.Invalid("The file content does not match its format.");
        var (key, inline) = await files.Save(tenant, "onboarding", bytes, file.ContentType, cancellationToken);
        string? replaced = null;
        try
        {
            await using var work = await db.BeginExclusive(tenant, cancellationToken);
            db.ChangeTracker.Clear();
            await Editable(db, id);
            var ceiling = await scope.ServiceProvider.GetRequiredService<EntitlementService>().RequireStorage(bytes.Length, config.GetValue<long?>("Documents:TenantQuotaBytes"), 100L * 1024 * 1024, cancellationToken);
            if (await db.DocumentBytes(tenant, cancellationToken) + bytes.Length >= ceiling) throw ApiException.Conflict("The property cannot accept more files right now. Please contact them.");
            var document = await db.OnboardingDocuments.SingleOrDefaultAsync(d => d.OnboardingId == id && d.DocumentType == type, cancellationToken);
            if (document == null) db.OnboardingDocuments.Add(document = new OnboardingDocument { OnboardingId = id, DocumentType = type! });
            replaced = document.StorageKey;
            (document.FileName, document.ContentType, document.SizeBytes, document.StorageKey, document.Content, document.Status, document.Note) = (FileRules.SafeName(file.FileName, file.ContentType), file.ContentType, bytes.Length, key, inline, "Pending", "");
            await db.SaveChangesAsync(cancellationToken);
            await work.CommitAsync(cancellationToken);
        }
        catch { await files.Discard(key); throw; }
        await files.Discard(replaced);
        return await View(db, id);
    }

    public async Task<object> Submit(string? token, RegistrationInput input, CancellationToken cancellationToken)
    {
        var (tenant, id) = await Open(token);
        await using var scope = scopes.For(tenant);
        await MustBeOpen(scope.ServiceProvider, cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
        await using var work = await db.BeginExclusive(tenant, cancellationToken);
        var item = await Editable(db, id);
        var today = Clock.Today;
        if (OtpService.Normalize(input.Phone) == null) throw ApiException.Invalid("Enter your 10 digit mobile number.");
        if (OtpService.Normalize(input.EmergencyPhone) is not { } emergency || emergency == OtpService.Normalize(input.Phone)) throw ApiException.Invalid("Enter a 10 digit emergency number that is not your own.");
        if (input.JoiningOn < today || input.JoiningOn > today.AddDays(365)) throw ApiException.Invalid("Choose a joining date within the next year.");
        if (input.DateOfBirth is { } born && (born > today.AddYears(-10) || born < today.AddYears(-100))) throw ApiException.Invalid("Check your date of birth.");
        if (input.DateOfBirth > today.AddYears(-18) && (string.IsNullOrWhiteSpace(input.GuardianName) || OtpService.Normalize(input.GuardianPhone ?? "") == null)) throw ApiException.Invalid("A parent or guardian's name and phone number are needed if you are under 18.");
        if (!input.PolicyAccepted) throw ApiException.Invalid("Read and accept the property's policies to continue.");
        var documents = await db.OnboardingDocuments.Where(d => d.OnboardingId == id).Select(d => new { d.DocumentType, d.Status }).ToListAsync(cancellationToken);
        var kinds = await db.AllDocumentKinds();
        if (OnboardingService.Missing(kinds, documents.Select(d => d.DocumentType)) is { Length: > 0 } missing) throw ApiException.Invalid($"Add these documents: {string.Join(", ", kinds.Where(k => missing.Contains(k.Type)).Select(k => k.Label.ToLowerInvariant()))}.");
        if (documents.Any(d => d.Status == "Rejected")) throw ApiException.Invalid("Replace the document your property asked you to change.");
        static string Text(string? value) => value?.Trim() ?? "";
        (item.Name, item.Phone, item.Email, item.DateOfBirth, item.Address) = (Text(input.Name), Text(input.Phone), Text(input.Email), input.DateOfBirth, Text(input.Address));
        (item.Occupation, item.Organization, item.EmergencyName, item.EmergencyPhone) = (Text(input.Occupation), Text(input.Organization), Text(input.EmergencyName), Text(input.EmergencyPhone));
        (item.GuardianName, item.GuardianPhone, item.JoiningOn, item.RoomPreference) = (Text(input.GuardianName), Text(input.GuardianPhone), input.JoiningOn, Text(input.RoomPreference));
        (item.PolicyAcceptedAt, item.SubmittedAt, item.Status, item.ReviewNote) = (DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Submitted", "");
        db.OnboardingEvents.Add(new OnboardingEvent { OnboardingId = id, Status = "Submitted", Note = "Policies accepted" });
        await db.SaveChangesAsync(cancellationToken);
        await work.CommitAsync(cancellationToken);
        return await View(db, id);
    }
}

public sealed record RegistrationInput([Required, MaxLength(150)] string Name, [Required, MaxLength(30)] string Phone, [EmailAddress, MaxLength(256)] string? Email, DateOnly? DateOfBirth, [Required, MaxLength(500)] string Address,
    [MaxLength(60)] string? Occupation, [MaxLength(200)] string? Organization, [Required, MaxLength(150)] string EmergencyName, [Required, MaxLength(30)] string EmergencyPhone, [MaxLength(150)] string? GuardianName, [MaxLength(30)] string? GuardianPhone,
    DateOnly JoiningOn, [MaxLength(60)] string? RoomPreference, bool PolicyAccepted);
