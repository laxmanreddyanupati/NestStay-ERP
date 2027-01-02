using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Payments;
using NestStay.Api.Modules.Identity;
using NestStay.Api.Modules.Operations;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Residents;

// The full picture of one resident, staff notes, and the two kinds of access that outlive ordinary sign-in rules:
// a change of mobile number, and a former resident's receipts.
public sealed class ResidentAccessService(NestStayDbContext db, ITenantContext tenant, OtpService otp, UserManager<AppUser> users, WorkspaceScopes scopes, IMailSender mail, IConfiguration config, AfterCommit afterCommit, ILogger<ResidentAccessService> logger)
{
    bool IsOwner => StaffPermissions.IsOwner(tenant.Role);

    public async Task<object> Profile(int id)
    {
        var now = DateTimeOffset.UtcNow;
        var r = await db.Residents.AsNoTracking().Where(x => x.Id == id).Select(x => new
        {
            x.Id, x.Name, x.Phone, x.Email, x.Status, x.JoinedOn, x.ExpectedVacating, x.CheckoutDate, x.Rent, x.RentPlan, x.Deposit, x.Damage, x.ApplyRent, x.Refund, x.Organization, x.EmergencyContact, x.PhotoUrl, x.DateOfBirth, x.Address, x.Occupation, x.GuardianName, x.GuardianPhone,
            x.RoomId, Room = x.Room!.Number, x.Bed, x.Room.PropertyId, Property = x.Room.Property!.Name, x.ReceiptTokenExpiresAt, Portal = x.User == null ? "Not set up" : x.User.LockoutEnd > now ? "Turned off" : x.User.MustChangePassword || x.User.PasswordHash == null && !x.User.PhoneNumberConfirmed ? "Waiting for first sign-in" : "Active",
            SignsInWith = x.User == null ? "" : x.User.Email == null ? "Mobile" : "Email", LoginPhone = x.User == null ? null : x.User.PhoneNumber
        }).SingleOrDefaultAsync() ?? throw ApiException.NotFound("Resident not found.");
        var documents = await db.ResidentDocuments.AsNoTracking().Where(d => d.ResidentId == id && d.IsCurrent).Select(d => new { d.Id, d.DocumentType, d.Status, d.ExpiresOn, d.CreatedAt }).ToListAsync();
        var required = (await db.AllDocumentKinds()).Where(k => k.Required).Select(k => k.Type).ToList();
        return new
        {
            code = $"RES-{id:D6}", profile = r, portal = r.Portal, signsInWith = r.SignsInWith,
            // Staff corrected the number in the profile. Login keeps to the approved one until the owner resets it.
            loginNumberDiffers = r.SignsInWith == "Mobile" && OtpService.Normalize(r.LoginPhone ?? "") != OtpService.Normalize(r.Phone),
            verification = documents.Any(d => d.Status == "Rejected") ? "Rejected" : required.All(t => documents.Any(d => d.DocumentType == t && d.Status == "Verified")) ? "Verified" : documents.Count == 0 ? "No documents" : "Pending",
            agreement = documents.Where(d => d.DocumentType == "Agreement").Select(d => new { d.Id, d.Status, d.ExpiresOn, d.CreatedAt }).FirstOrDefault(),
            stays = await db.Occupancies.AsNoTracking().Where(o => o.ResidentId == id).OrderByDescending(o => o.Id).Select(o => new { o.Id, o.FromDate, o.ToDate, o.Bed, o.Rent, o.Reason, Room = db.Rooms.Where(x => x.Id == o.RoomId).Select(x => x.Number).FirstOrDefault(), Property = db.Rooms.Where(x => x.Id == o.RoomId).Select(x => x.Property!.Name).FirstOrDefault() }).ToListAsync(),
            invoices = await db.Invoices.AsNoTracking().Where(i => i.ResidentId == id).OrderByDescending(i => i.Month).Take(60).Select(i => new { i.Id, i.Month, i.DueDate, i.Amount, paid = i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m, payments = i.Payments.OrderByDescending(p => p.PaidOn).Select(p => new { p.Id, p.Amount, p.Method, p.PaidOn }) }).ToListAsync(),
            requests = (await db.Records.AsNoTracking().Where(x => x.ResidentId == id && x.Module != "activation").OrderByDescending(x => x.Id).Take(100).Select(x => new { x.Id, x.Module, x.Status, x.RecordDate, x.DataJson }).ToListAsync())
                .Select(x => { var data = RecordService.Read(x.DataJson); return new { x.Id, x.Module, x.Status, x.RecordDate, subject = data.GetValueOrDefault("subject") ?? data.GetValueOrDefault("reason") ?? data.GetValueOrDefault("name") ?? data.GetValueOrDefault("details") ?? "" }; }),
            notes = await (from n in db.ResidentNotes.AsNoTracking() join u in db.Users on new { n.TenantId, Id = n.UserId } equals new { u.TenantId, Id = (int?)u.Id } into people from u in people.DefaultIfEmpty() where n.ResidentId == id && (IsOwner || !n.OwnerOnly) orderby n.Id descending select new { n.Id, n.Text, n.OwnerOnly, n.CreatedAt, author = u.Name ?? "" }).ToListAsync()
        };
    }

    public async Task AddNote(int id, ResidentNoteInput input)
    {
        if (!await db.Residents.AnyAsync(r => r.Id == id)) throw ApiException.NotFound("Resident not found.");
        if (input.OwnerOnly && !IsOwner) throw ApiException.Forbidden("Only the owner can write owner-only notes.");
        db.ResidentNotes.Add(new ResidentNote { ResidentId = id, Text = input.Text.Trim(), OwnerOnly = input.OwnerOnly, UserId = tenant.UserId });
        await db.SaveChangesAsync();
    }

    // ---- Mobile number ----

    public async Task<object> RequestPhoneChange(Resident resident, string phone, CancellationToken cancellationToken) => await otp.SendPhoneChange(tenant.UserId, resident.Phone, phone, cancellationToken);

    // The number moves only after a code sent to the new one comes back.
    public async Task ConfirmPhoneChange(Resident resident, string code)
    {
        var phone = await otp.ConfirmPhoneChange(tenant.UserId, code);
        var user = await users.FindByIdAsync(tenant.UserId.ToString()) ?? throw ApiException.NotFound();
        resident.Phone = phone;
        MobileAccounts.Move(user, phone);
        AccountService.Check(await users.UpdateAsync(user), conflict: true);
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = "Change mobile number", Entity = "residents", EntityId = resident.Id });
        await db.SaveChangesAsync();
    }

    // ---- Receipts after moving out ----

    public async Task<ReceiptLink> ShareReceipts(int id)
    {
        var resident = await db.Residents.SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Resident not found.");
        if (resident.Status == "Active") throw ApiException.Conflict("Current residents can see their receipts in the resident portal.");
        var token = Tokens.New();
        (resident.ReceiptTokenHash, resident.ReceiptTokenExpiresAt) = (Tokens.Hash(token), DateTimeOffset.UtcNow.AddDays(30));
        await db.SaveChangesAsync();
        var result = new ReceiptLink { Link = $"{AppLinks.Origin(config) ?? "http://localhost:5173"}/#/receipts/{token}", ExpiresAt = resident.ReceiptTokenExpiresAt.Value };
        if (mail.Configured && resident.Email is { Length: > 0 } email) afterCommit.Add(async () =>
        {
            try { result.EmailSent = await mail.Send(email, "Your payment receipts", $"{MailText.Greeting(resident.Name)}\n\nYou can download the receipts from your stay here for the next 30 days:\n\n{result.Link}", CancellationToken.None); }
            catch (Exception error) { logger.LogWarning(error, "Receipt link for resident {ResidentId} could not be emailed", id); }
        });
        return result;
    }

    public async Task StopSharing(int id)
    {
        var resident = await db.Residents.SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Resident not found.");
        (resident.ReceiptTokenHash, resident.ReceiptTokenExpiresAt) = (null, null);
        await db.SaveChangesAsync();
    }

    async Task<(int Tenant, int Id, string Name)> Former(string? token)
    {
        var hash = Tokens.Hash(token);
        var found = string.IsNullOrWhiteSpace(token) || token.Length > 100 ? null : await db.Residents.IgnoreQueryFilters().AsNoTracking().Where(r => r.ReceiptTokenHash == hash && r.ReceiptTokenExpiresAt > DateTimeOffset.UtcNow && r.Status == "Checked out").Select(r => new { r.TenantId, r.Id, r.Name }).SingleOrDefaultAsync();
        return found == null ? throw ApiException.NotFound("This link is invalid or has expired. Ask your property for a new one.") : (found.TenantId, found.Id, found.Name);
    }

    public async Task<object> Receipts(string? token)
    {
        var (workspace, id, name) = await Former(token);
        await using var scope = scopes.For(workspace);
        var own = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
        return new { name, payments = await own.Payments.AsNoTracking().Where(p => p.Invoice!.ResidentId == id).OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.Id).Select(p => new { p.Id, p.Amount, p.Method, p.PaidOn, p.Invoice!.Month }).ToListAsync(),
            settlement = await scope.ServiceProvider.GetRequiredService<ResidentMoney>().Settlement(id, default), refunds = await scope.ServiceProvider.GetRequiredService<ResidentMoney>().Refunds(id, default) };
    }

    public async Task<(byte[] Content, string Name)> Settlement(string? token, int settlementId, CancellationToken cancellationToken)
    {
        var (workspace, id, _) = await Former(token);
        await using var scope = scopes.For(workspace);
        return await scope.ServiceProvider.GetRequiredService<SettlementService>().Statement(settlementId, id, cancellationToken);
    }

    public async Task<(byte[] Content, string Name)> Receipt(string? token, int paymentId, CancellationToken cancellationToken)
    {
        var (workspace, id, _) = await Former(token);
        await using var scope = scopes.For(workspace);
        return await scope.ServiceProvider.GetRequiredService<BillingDocumentService>().Receipt(paymentId, id, cancellationToken);
    }
}

public sealed class ReceiptLink
{
    public string Link { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }
    public bool EmailSent { get; set; }
}
public sealed record ResidentNoteInput([Required, MaxLength(1000)] string Text, bool OwnerOnly = false);
public sealed record PhoneChange([Required, MaxLength(30)] string Phone);
public sealed record PhoneCode([Required, MaxLength(10)] string Code);
