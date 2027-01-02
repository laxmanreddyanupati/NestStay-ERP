using System.ComponentModel.DataAnnotations;
using System.IO.Compression;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Identity;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record BusinessInput([Required, MaxLength(100)] string Name, [Required, MaxLength(100)] string OwnerName, [Required, MaxLength(256)] string Email, [MaxLength(30)] string? Phone, [MaxLength(150)] string? BillingName, [MaxLength(256)] string? BillingEmail, [MaxLength(30)] string? BillingPhone,
    [MaxLength(15)] string? Gstin, [MaxLength(300)] string? Address, [MaxLength(80)] string? City, [MaxLength(80)] string? State, [MaxLength(12)] string? Pincode);
public sealed record AccessGrant(int Hours, [Required, MaxLength(300)] string Reason);
public sealed record ContactCode([MaxLength(10)] string Channel, [MaxLength(10)] string? Code = null);
public sealed record StepInput([MaxLength(20)] string Step);

// The owner's own view of their business account.
public sealed class BusinessAccount(NestStayDbContext db, ITenantContext tenant, EntitlementService entitlements, AuditScope audit)
{
    public async Task<object> Get(CancellationToken ct)
    {
        var (p, name) = (await db.TenantProfiles.AsNoTracking().SingleAsync(ct), await db.Tenants.Where(t => t.Id == tenant.TenantId).Select(t => t.Name).SingleAsync(ct));
        var now = DateTimeOffset.UtcNow;
        var access = await db.SupportAccess.AsNoTracking().Where(a => a.RevokedAt == null && a.ExpiresAt > now).OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);
        return new
        {
            id = p.PublicId, name, p.Status, p.Verification, p.OwnerName, p.Email, p.Phone, p.BillingName, p.BillingEmail, p.BillingPhone, p.Gstin, p.Address, p.City, p.State, p.Pincode, emailVerified = p.EmailVerifiedAt != null, phoneVerified = p.PhoneVerifiedAt != null,
            supportAccess = access == null ? null : new { access.Id, access.Reason, access.ExpiresAt }, p.ReferralCode,
            referrals = await db.Referrals.IgnoreQueryFilters().AsNoTracking().Where(r => r.ReferrerTenantId == tenant.TenantId && r.Status != "Refused").OrderByDescending(r => r.Id).Take(100).Select(r => new { r.Id, r.Status, r.CreatedAt, r.QualifiedAt }).ToListAsync(ct)
        };
    }

    public async Task Save(BusinessInput input, CancellationToken ct)
    {
        static string T(string? s) => s?.Trim() ?? "";
        static bool Email(string value) => value == "" || MailAddress.TryCreate(value, out var m) && m.Address == value;
        static bool Phone(string value) => value == "" || OtpService.Normalize(value) != null;
        var (email, phone, gstin) = (T(input.Email), T(input.Phone), T(input.Gstin).ToUpperInvariant());
        if (T(input.Name) == "" || T(input.OwnerName) == "" || email == "") throw ApiException.Invalid("Enter the business name, the owner's name and an email address.");
        if (!Email(email) || !Email(T(input.BillingEmail))) throw ApiException.Invalid("Enter a valid email address.");
        if (!Phone(phone) || !Phone(T(input.BillingPhone))) throw ApiException.Invalid("Enter a 10 digit mobile number.");
        if (gstin != "" && (gstin.Length != 15 || !gstin.All(char.IsAsciiLetterOrDigit))) throw ApiException.Invalid("A GSTIN has 15 letters and numbers.");
        var (p, business) = (await db.TenantProfiles.SingleAsync(ct), await db.Tenants.SingleAsync(t => t.Id == tenant.TenantId, ct));
        // A changed contact has to be checked again.
        if (!string.Equals(p.Email, email, StringComparison.OrdinalIgnoreCase)) p.EmailVerifiedAt = null;
        if (OtpService.Normalize(p.Phone) != OtpService.Normalize(phone)) p.PhoneVerifiedAt = null;
        if (p.Verification == "Verified" && (business.Name != T(input.Name) || p.Gstin != gstin)) p.Verification = "Unverified";
        business.Name = T(input.Name);
        (p.OwnerName, p.Email, p.Phone, p.BillingName, p.BillingEmail, p.BillingPhone, p.Gstin) = (T(input.OwnerName), email, phone, T(input.BillingName), T(input.BillingEmail), T(input.BillingPhone), gstin);
        (p.Address, p.City, p.State, p.Pincode) = (T(input.Address), T(input.City), T(input.State), T(input.Pincode));
        await db.SaveChangesAsync(ct);
    }

    // The only way the platform's people can see a workspace's records, and it ends by itself.
    public async Task<object> Grant(AccessGrant input, CancellationToken ct)
    {
        if (input.Hours is < 1 or > 72) throw ApiException.Invalid("Allow access for 1 to 72 hours.");
        await Withdraw(ct);
        var grant = new SupportAccess { GrantedByUserId = tenant.UserId, Reason = input.Reason.Trim(), ExpiresAt = DateTimeOffset.UtcNow.AddHours(input.Hours) };
        db.SupportAccess.Add(grant);
        await db.SaveChangesAsync(ct);
        audit.Details = $"{input.Hours} hours: {grant.Reason}";
        return new { grant.Id, grant.ExpiresAt };
    }

    public async Task Withdraw(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var open in await db.SupportAccess.Where(a => a.RevokedAt == null && a.ExpiresAt > now).ToListAsync(ct)) open.RevokedAt = now;
        await db.SaveChangesAsync(ct);
    }

    // Everything a business needs to leave or to keep its own copy, as spreadsheets in one file. It works whatever the plan's state.
    public async Task<byte[]> Export(CancellationToken ct)
    {
        const int Most = 200_000;
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            async Task Add<T>(string name, IQueryable<T> rows)
            {
                var file = Csv.File(await rows.Take(Most).ToListAsync(ct), name);
                await using var entry = zip.CreateEntry(name + ".csv", CompressionLevel.Fastest).Open();
                await entry.WriteAsync(file.FileContents, ct);
            }
            await Add("properties", db.Properties.AsNoTracking().OrderBy(p => p.Id).Select(p => new { p.Id, p.Name, p.Location, p.Gender, p.Phone, p.Email, p.Address, p.City, p.State, p.Pincode, p.IsArchived }));
            await Add("rooms", db.Rooms.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.PropertyId, r.Number, r.Floor, r.Capacity, r.Rent, r.Deposit, r.IsAc, r.IsArchived }));
            await Add("residents", db.Residents.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.Name, r.Phone, r.Email, r.RoomId, r.Bed, r.JoinedOn, r.CheckoutDate, r.Status, r.Rent, r.Deposit, r.Address, r.Occupation, r.GuardianName, r.GuardianPhone }));
            await Add("stays", db.Set<Occupancy>().AsNoTracking().OrderBy(o => o.Id).Select(o => new { o.Id, o.ResidentId, o.RoomId, o.Bed, o.FromDate, o.ToDate, o.Rent, o.Reason }));
            await Add("invoices", db.Invoices.AsNoTracking().OrderBy(i => i.Id).Select(i => new { i.Id, i.ResidentId, i.Kind, i.Month, i.DueDate, i.Amount, i.CancelledAt }));
            await Add("invoice-lines", db.InvoiceLines.AsNoTracking().OrderBy(l => l.Id).Select(l => new { l.Id, l.InvoiceId, l.Kind, l.Description, l.Amount, l.OccurredOn }));
            await Add("receipts", db.Receipts.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.ResidentId, r.Amount, r.Method, r.Reference, r.ReceivedOn, r.Status }));
            await Add("payments", db.Payments.AsNoTracking().OrderBy(p => p.Id).Select(p => new { p.Id, p.InvoiceId, p.ReceiptId, p.Amount, p.Method, p.PaidOn }));
            await Add("deposits", db.Ledger.AsNoTracking().OrderBy(d => d.Id).Select(d => new { d.Id, d.ResidentId, d.Kind, d.Amount, d.Method, d.Reference, d.Note, d.OccurredOn }));
            await Add("refunds", db.Refunds.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.ResidentId, r.Source, r.Amount, r.Status, r.Reason, r.PaidOn, r.Reference }));
            await Add("records", db.Records.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.Module, r.PropertyId, r.ResidentId, r.Status, r.RecordDate, r.DataJson }));
            await Add("expenses-and-income", db.BookEntries.AsNoTracking().OrderBy(b => b.Id).Select(b => new { b.Id, b.RecordId, b.Direction, b.Category, b.Amount, b.Method, b.PaidTo }));
            await Add("documents", db.ResidentDocuments.AsNoTracking().OrderBy(d => d.Id).Select(d => new { d.Id, d.ResidentId, d.DocumentType, d.FileName, d.SizeBytes, d.Status, d.CreatedAt }));
            await Add("subscription-invoices", db.SubscriptionInvoices.AsNoTracking().OrderBy(i => i.Id).Select(i => new { i.Number, i.PlanName, i.Cycle, i.PeriodStart, i.PeriodEnd, i.Total, i.Status, i.PaidAt }));
        }
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = "Export all records", Entity = "account" });
        await db.SaveChangesAsync(ct);
        return memory.ToArray();
    }

    public async Task<object> State(CancellationToken ct)
    {
        var current = await entitlements.Current(ct);
        var isOwner = tenant.Role == "Owner";
        var onboarding = isOwner && await db.TenantProfiles.AnyAsync(p => p.OnboardedAt == null, ct);
        return new { mode = current.Mode.ToString(), message = isOwner ? current.Message : current.Mode == AccessMode.Open ? "" : "Some things are paused for this property at the moment.", plan = isOwner ? current.Terms.Plan : "", status = isOwner ? current.Status : "", current.Terms.Modules, current.Terms.Features, onboarding };
    }
}

// The steps from a new registration to a working dashboard. What a step needs is read from the records themselves, so work done
// on another screen counts, and leaving half way loses nothing.
public sealed class SetupGuide(NestStayDbContext db, ITenantContext tenant, IMailSender mail, IServiceProvider services, IConfiguration config, Throttle throttle, AfterCommit afterCommit, ILogger<SetupGuide> logger)
{
    public static readonly string[] Steps = ["business", "contact", "plan", "property", "rooms", "residents", "billing", "finish"];
    static readonly string[] Optional = ["residents"];
    ISmsSender? Sms => services.GetService<ISmsSender>();

    public async Task<object> Get(CancellationToken ct)
    {
        var p = await db.TenantProfiles.AsNoTracking().SingleAsync(ct);
        var s = await db.Subscriptions.AsNoTracking().SingleAsync(ct);
        var marked = p.OnboardingSteps.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var property = await db.Properties.AsNoTracking().Where(x => !x.IsArchived).OrderBy(x => x.Id).Select(x => new { x.Id, x.Name, x.RentDueDay }).FirstOrDefaultAsync(ct);
        var beds = await db.Rooms.Where(r => !r.IsArchived && !r.Property!.IsArchived).SumAsync(r => (int?)r.Capacity, ct) ?? 0;
        var residents = await db.Residents.CountAsync(r => r.Status == "Active", ct);
        // With neither channel set up nobody could pass this step, so it is shown as not available and does not hold anyone back.
        var (canEmail, canText) = (mail.Configured, Sms != null);
        bool Done(string step) => step switch
        {
            "business" => p.OwnerName != "" && p.City != "" && p.Phone != "", "contact" => p.EmailVerifiedAt != null || p.PhoneVerifiedAt != null || !canEmail && !canText,
            "plan" => marked.Contains("plan") || s.FirstPaidAt != null, "property" => property != null, "rooms" => beds > 0, "residents" => residents > 0 || marked.Contains("residents"), "billing" => property?.RentDueDay != null || marked.Contains("billing"), _ => p.OnboardedAt != null
        };
        var steps = Steps.Select(x => new { key = x, done = Done(x), optional = Optional.Contains(x) }).ToList();
        return new
        {
            steps, next = steps.FirstOrDefault(x => !x.done)?.key, completed = p.OnboardedAt != null, percent = steps.Count(x => x.done) * 100 / steps.Count, property, beds, residents, interestedIn = p.PlanKey,
            contact = new { p.Email, p.Phone, emailVerified = p.EmailVerifiedAt != null, phoneVerified = p.PhoneVerifiedAt != null, canEmail, canText }, trial = s.Status == "Trialing" ? new { s.EndsOn } : null
        };
    }

    // For steps that are a decision and not a record, such as staying on the trial or adding residents later.
    public async Task Mark(string step, CancellationToken ct)
    {
        if (step is not ("plan" or "residents" or "billing")) throw ApiException.Invalid("This step is finished by doing it.");
        var p = await db.TenantProfiles.SingleAsync(ct);
        p.OnboardingSteps = string.Join(',', p.OnboardingSteps.Split(',', StringSplitOptions.RemoveEmptyEntries).Append(step).Distinct());
        await db.SaveChangesAsync(ct);
    }

    public async Task Finish(CancellationToken ct)
    {
        dynamic state = await Get(ct);
        var open = new List<string>();
        foreach (var step in state.steps) if (!step.done && step.key != "finish") open.Add((string)step.key);
        if (open.Count > 0) throw ApiException.Conflict($"Finish these steps first: {string.Join(", ", open)}.");
        var p = await db.TenantProfiles.SingleAsync(ct);
        p.OnboardedAt ??= DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    string Hash(string channel, string target, string code) => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(config["Jwt:Key"]!), Encoding.UTF8.GetBytes($"contact:{channel}:{target}:{tenant.UserId}:{code}")));

    // The same table and rules as sign-in codes: five minutes, five tries, one use.
    public async Task<object> SendCode(string channel, CancellationToken ct)
    {
        var p = await db.TenantProfiles.AsNoTracking().SingleAsync(ct);
        var (target, available) = channel switch { "Email" => (p.Email, mail.Configured), "Phone" => (OtpService.Normalize(p.Phone) ?? "", Sms != null), _ => throw ApiException.Invalid("Choose email or mobile.") };
        if (!available) throw ApiException.Unavailable(channel == "Email" ? "Email is not set up yet, so no code can be sent." : "Text messages are not set up yet, so no code can be sent.");
        if (target == "") throw ApiException.Invalid("Enter the contact details first.");
        if (!throttle.TryTake($"contact-code:{tenant.TenantId}", 5, TimeSpan.FromHours(1))) throw ApiException.TooMany("You have asked for several codes. Try again in an hour.");
        var (code, now) = (RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6"), DateTimeOffset.UtcNow);
        db.OtpChallenges.Add(new OtpChallenge { UserId = tenant.UserId, Purpose = "Contact" + channel, Target = "", CodeHash = Hash(channel, target, code), CreatedAt = now, ExpiresAt = now.AddMinutes(channel == "Email" ? 15 : 5) });
        await db.SaveChangesAsync(ct);
        afterCommit.Add(() =>
        {
            // The answer does not wait for the provider.
            _ = Task.Run(async () =>
            {
                try { if (channel == "Email") await mail.Send(target, "Your NestStay verification code", $"Your code is {code}. It expires in 15 minutes.\n\nIf you did not ask for it, you can ignore this email.", CancellationToken.None); else await Sms!.Send(target, $"Your NestStay verification code is {code}. It expires in 5 minutes.", CancellationToken.None); }
                catch (Exception error) { logger.LogWarning("A contact code could not be sent ({Failure})", error.GetType().Name); }
            });
            return Task.CompletedTask;
        });
        return new { message = "A code is on its way.", developmentCode = channel == "Phone" && Sms!.RevealsCode ? code : null };
    }

    public async Task ConfirmCode(string channel, string code, CancellationToken ct)
    {
        if (channel is not ("Email" or "Phone")) throw ApiException.Invalid("Choose email or mobile.");
        var (p, now, purpose) = (await db.TenantProfiles.AsNoTracking().SingleAsync(ct), DateTimeOffset.UtcNow, "Contact" + channel);
        var target = channel == "Email" ? p.Email : OtpService.Normalize(p.Phone) ?? "";
        var wrong = ApiException.Invalid("That code is invalid or expired.");
        var challenge = await db.OtpChallenges.AsNoTracking().Where(x => x.UserId == tenant.UserId && x.Purpose == purpose).OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        // Counted outside any transaction that the wrong answer would roll back.
        if (challenge == null || challenge.ConsumedAt != null || challenge.ExpiresAt <= now || await db.OtpChallenges.Where(x => x.Id == challenge.Id && x.ConsumedAt == null && x.Attempts < 5).ExecuteUpdateAsync(u => u.SetProperty(x => x.Attempts, x => x.Attempts + 1), ct) != 1) throw wrong;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(channel, target, code.Trim())), Encoding.ASCII.GetBytes(challenge.CodeHash))) throw wrong;
        if (await db.OtpChallenges.Where(x => x.Id == challenge.Id && x.ConsumedAt == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.ConsumedAt, now), ct) != 1) throw wrong;
        var mine = db.TenantProfiles.Where(x => x.Id == p.Id);
        if (channel == "Email") await mine.Where(x => x.Email == p.Email).ExecuteUpdateAsync(u => u.SetProperty(x => x.EmailVerifiedAt, now), ct);
        else await mine.Where(x => x.Phone == p.Phone).ExecuteUpdateAsync(u => u.SetProperty(x => x.PhoneVerifiedAt, now), ct);
    }
}
