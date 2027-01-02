using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Identity;
using NestStay.Api.Modules.Properties;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Residents;

// Admission through settlement. Every write here runs inside the caller's transaction, under the workspace lock.
public sealed class ResidentService(NestStayDbContext db, UserManager<AppUser> users, SessionService sessions, IMailSender mail,
    IConfiguration config, ITenantContext tenant, AfterCommit afterCommit, AuditScope audit, MobileAccounts mobiles, RentRun rent, InvoiceService invoices, ReceiptService receipts, ILogger<ResidentService> logger)
{
    const string MailMissing = "Resident login email is not configured. Contact your NestStay administrator.";

    public IQueryable<ResidentRow> List(ListQuery query)
    {
        var source = db.Residents.AsNoTracking();
        if (query.Status is { Length: > 0 } status) source = source.Where(r => r.Status == status);
        if (query.PropertyId is { } property) source = source.Where(r => r.Room!.PropertyId == property);
        if (query.ResidentId is { } id) source = source.Where(r => r.Id == id);
        if (query.Term is { } term)
            source = source.Where(r => r.Name.ToLower().Contains(term) || r.Phone.Contains(term) || r.Email != null && r.Email.ToLower().Contains(term) || r.Room!.Number.ToLower().Contains(term));
        var now = DateTimeOffset.UtcNow;
        var rows = source.Select(r => new ResidentRow
        {
            Id = r.Id, Name = r.Name, Phone = r.Phone, Email = r.Email, PropertyId = r.Room!.PropertyId, Property = r.Room.Property!.Name, RoomId = r.RoomId, Room = r.Room.Number, Bed = r.Bed,
            JoinedOn = r.JoinedOn, ExpectedVacating = r.ExpectedVacating, Rent = r.Rent, Deposit = r.Deposit, Status = r.Status, Organization = r.Organization, EmergencyContact = r.EmergencyContact,
            CheckoutDate = r.CheckoutDate, Damage = r.Damage, ApplyRent = r.ApplyRent, Refund = r.Refund, PortalEnabled = r.User != null && (r.User.LockoutEnd == null || r.User.LockoutEnd < now),
            Balance = (db.Invoices.Where(i => i.ResidentId == r.Id).Sum(i => (decimal?)i.Amount) ?? 0m) - (db.Payments.Where(p => p.Invoice!.ResidentId == r.Id).Sum(p => (decimal?)p.Amount) ?? 0m)
        });
        return query.Sort switch
        {
            "phone" => rows.By(r => r.Phone, query.Descending),
            "property" => rows.By(r => r.Property, query.Descending).ThenBy(r => r.Name),
            "room" => rows.By(r => r.Room, query.Descending).ThenBy(r => r.Bed),
            "joinedOn" => rows.By(r => r.JoinedOn, query.Descending).ThenBy(r => r.Id),
            "rent" => rows.By(r => r.Rent, query.Descending).ThenBy(r => r.Name),
            "deposit" => rows.By(r => r.Deposit, query.Descending).ThenBy(r => r.Name),
            "balance" => rows.By(r => r.Balance, query.Descending).ThenBy(r => r.Name),
            "status" => rows.By(r => r.Status, query.Descending).ThenBy(r => r.Name),
            _ => rows.By(r => r.Name, query.Descending).ThenBy(r => r.Id)
        };
    }

    // Small payload for pickers.
    public async Task<object> Lookup(ListQuery query, CancellationToken cancellationToken)
    {
        query.Status = "Active";
        return await List(query).Take(200).Select(r => new { r.Id, r.Name, r.Property, r.PropertyId, r.Room, r.Bed }).ToListAsync(cancellationToken);
    }

    public async Task<AdmissionResult> Admit(AdmissionRequest input, CancellationToken cancellationToken)
    {
        var email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim();
        if (input.PortalEnabled && !StaffPermissions.IsOwner(tenant.Role)) throw ApiException.Forbidden("Only the owner can enable resident login.");
        var byMobile = input.PortalEnabled && ByMobile(input.PortalMethod, email);
        if (byMobile) await mobiles.Check(input.Phone);
        else if (input.PortalEnabled)
        {
            if (!mail.Configured) throw ApiException.Unavailable(MailMissing);
            var normalizedEmail = users.NormalizeEmail(email!);
            if (await db.Users.IgnoreQueryFilters().AnyAsync(x => x.NormalizedEmail == normalizedEmail, cancellationToken))
                throw ApiException.Conflict("This email address already belongs to another account. Correct the resident's email.");
        }
        var room = await db.Rooms.SingleOrDefaultAsync(x => !x.IsArchived && x.Id == input.RoomId, cancellationToken);
        if (room == null || input.Bed < 1 || input.Bed > room.Capacity) throw ApiException.Invalid("Invalid room or bed");
        if (await db.Unavailable(input.RoomId, input.Bed)) throw ApiException.Conflict("Bed is occupied or unavailable.");
        if (input.JoinedOn == default || input.JoinedOn > Clock.Today || input.ExpectedVacating < Clock.Today) throw ApiException.Invalid("Check joining and departure dates.");
        if (!Money.Valid(input.Deposit) || !Money.Valid(input.Rent ?? 0) || string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Phone)
            || input.PhotoUrl != null && !BedInventory.ValidPhoto(input.PhotoUrl))
            throw ApiException.Invalid("Check resident details, photo URL and amounts.");
        InvoiceService.CheckPlan(input.RentPlan ?? "Monthly", input.BillingCycle);
        var resident = new Resident
        {
            Name = input.Name.Trim(), Phone = input.Phone.Trim(), Email = email, RoomId = input.RoomId, Bed = input.Bed, JoinedOn = input.JoinedOn, Rent = input.Rent ?? await db.RentFor(room, input.Bed),
            Deposit = input.Deposit, Status = "Active", Organization = input.Organization?.Trim() ?? "", EmergencyContact = input.EmergencyContact?.Trim() ?? "",
            PhotoUrl = input.PhotoUrl, ExpectedVacating = input.ExpectedVacating, RentPlan = input.RentPlan ?? "Monthly", BillingCycle = input.BillingCycle ?? ""
        };
        db.Residents.Add(resident);
        await db.SaveChangesAsync(cancellationToken);
        db.StartStay(resident, input.JoinedOn, "Admitted");
        Entry(resident.Id, "Collection", resident.Deposit, method: input.DepositMethod ?? "");
        await db.SaveChangesAsync(cancellationToken);
        await rent.First(resident, cancellationToken);
        var result = new AdmissionResult { Id = resident.Id, PortalEnabled = input.PortalEnabled, EmailSent = false, PortalMethod = !input.PortalEnabled ? null : byMobile ? Mobile : Email };
        // Nothing is sent, so the account is part of the admission: both are saved or neither is.
        if (byMobile) await mobiles.Activate(resident);
        else if (input.PortalEnabled)
        {
            afterCommit.Add(async () =>
            {
                var password = AccountService.TemporaryPassword();
                AppUser? account = null;
                try
                {
                    account = await CreatePortalAccount(resident, password);
                    if (!await SendLogin(resident, password, CancellationToken.None))
                    {
                        if (account != null) { await users.DeleteAsync(account); await db.SaveChangesAsync(); }
                        result.PortalEnabled = false;
                        result.LoginError = "Could not deliver resident login email. The admission was kept, but portal access is disabled until login details are sent successfully.";
                        return;
                    }
                    result.EmailSent = true;
                }
                catch (Exception error)
                {
                    if (account != null) { await users.DeleteAsync(account); await db.SaveChangesAsync(); }
                    result.PortalEnabled = false;
                    result.LoginError = error is ApiException api ? api.Message : "Could not create resident login details.";
                    logger.LogWarning(error, "Resident portal setup failed after admission for {ResidentId}", resident.Id);
                }
            });
        }
        audit.EntityId = resident.Id;
        logger.LogInformation("Resident {ResidentId} admitted to room {RoomId} bed {Bed}", resident.Id, room.Id, input.Bed);
        return result;
    }

    const string Mobile = "Mobile", Email = "Email";
    // Email when the resident has one, as before. Otherwise their mobile number.
    static bool ByMobile(string? method, string? email) => method switch
    {
        null or "" => string.IsNullOrWhiteSpace(email), Mobile => true,
        Email => string.IsNullOrWhiteSpace(email) ? throw ApiException.Invalid("Add an email address to the resident before sending login details.") : false,
        _ => throw ApiException.Invalid("Choose Mobile or Email for sign-in.")
    };

    public async Task<object?> SetPortal(int id, bool enabled, string? method, CancellationToken cancellationToken)
    {
        var resident = await db.Residents.Include(x => x.User).SingleOrDefaultAsync(x => x.Id == id && x.Status == "Active", cancellationToken) ?? throw ApiException.NotFound("Resident not found.");
        audit.Details = enabled ? "Enabled" : "Disabled";
        if (!enabled)
        {
            if (resident.User is not { } user) return null;
            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.MaxValue;
            await sessions.EndAll(user);
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        if (ByMobile(method, resident.Email))
        {
            await mobiles.Activate(resident);
            audit.Details = "Enabled, mobile";
            return new PortalResult { Enabled = true, PortalMethod = Mobile };
        }
        if (!mail.Configured) throw ApiException.Unavailable(MailMissing);
        var password = AccountService.TemporaryPassword();
        if (resident.User is { } account)
        {
            AccountService.Check(await users.ResetPasswordAsync(account, await users.GeneratePasswordResetTokenAsync(account), password));
            (account.Email, account.UserName) = (resident.Email, resident.Email);
            (account.LockoutEnd, account.MustChangePassword, account.TemporaryPasswordUntil) = (null, true, AccountService.TemporaryUntil());
            // Fails when the address belongs to someone else, which rolls back the whole change.
            AccountService.Check(await users.UpdateAsync(account), conflict: true);
            await sessions.EndAll(account);
        }
        else AccountService.Check(await users.CreateAsync(await AccountFor(resident), password), conflict: true);
        var result = new PortalResult { Enabled = true };
        afterCommit.Add(async () =>
        {
            try { result.EmailSent = await SendLogin(resident, password, CancellationToken.None); if (!result.EmailSent) result.LoginError = "Could not deliver resident login email."; }
            catch (Exception error) { result.LoginError = "Could not deliver resident login email."; logger.LogWarning(error, "Resident login email failed for {ResidentId}", resident.Id); }
        });
        return result;
    }

    async Task<AppUser> AccountFor(Resident resident)
    {
        var phone = resident.Phone;
        if (OtpService.Normalize(phone) is { } normalized && await MobileAccounts.InUse(db, normalized)) phone = "";
        return new AppUser { UserName = resident.Email, Email = resident.Email, Name = resident.Name, PhoneNumber = phone, Role = "Resident", TenantId = resident.TenantId, ResidentId = resident.Id, EmailConfirmed = true, MustChangePassword = true, TemporaryPasswordUntil = AccountService.TemporaryUntil() };
    }

    async Task<AppUser> CreatePortalAccount(Resident resident, string password)
    {
        var account = await AccountFor(resident);
        AccountService.Check(await users.CreateAsync(account, password), conflict: true);
        return account;
    }

    async Task<bool> SendLogin(Resident resident, string password, CancellationToken cancellationToken)
    {
        return await mail.Send(resident.Email!, "Your NestStay resident login",
            $"{MailText.Greeting(resident.Name)}\n\nYour resident portal login is ready.\n\nSign in: {AppLinks.Origin(config)}\nEmail: {resident.Email}\nTemporary password: {password}\n\n"
            + "You will be asked to choose a new password after your first sign-in. Do not share this email.", cancellationToken);
    }

    public async Task<object> UpdateProfile(int id, ProfileInput input)
    {
        var resident = await Active(id);
        if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Phone)) throw ApiException.Invalid("Name and phone are required.");
        (resident.Name, resident.Phone) = (input.Name.Trim(), input.Phone.Trim());
        resident.Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim();
        (resident.Organization, resident.EmergencyContact) = (input.Organization?.Trim() ?? "", input.EmergencyContact?.Trim() ?? "");
        // Left alone when a caller does not send them.
        if (input.DateOfBirth is { } born) resident.DateOfBirth = born <= Clock.Today.AddYears(-10) && born >= Clock.Today.AddYears(-100) ? born : throw ApiException.Invalid("Check the date of birth.");
        (resident.Address, resident.Occupation) = (input.Address?.Trim() ?? resident.Address, input.Occupation?.Trim() ?? resident.Occupation);
        (resident.GuardianName, resident.GuardianPhone) = (input.GuardianName?.Trim() ?? resident.GuardianName, input.GuardianPhone?.Trim() ?? resident.GuardianPhone);
        await db.SaveChangesAsync();
        return resident;
    }

    public async Task<object> Transfer(int id, TransferRequest input)
    {
        var resident = await Active(id);
        if (!Money.Valid(input.Rent) || !await db.Rooms.AnyAsync(x => !x.IsArchived && x.Id == input.RoomId && input.Bed >= 1 && input.Bed <= x.Capacity))
            throw ApiException.Invalid("Invalid room, bed or rent");
        await CancelMoves(id, "Moved directly");
        if (await db.Unavailable(input.RoomId, input.Bed)) throw ApiException.Conflict("Bed is occupied or unavailable.");
        audit.Details = $"Room {resident.RoomId} bed {resident.Bed} to room {input.RoomId} bed {input.Bed}";
        var before = resident.Rent;
        await db.Move(resident, input.RoomId, input.Bed, input.Rent);
        await db.SaveChangesAsync();
        await invoices.Moved(id, before, input.Rent, Clock.Today);
        return resident;
    }

    public async Task<object> Checkout(int id, CheckoutRequest input)
    {
        var resident = await Active(id);
        // The quick checkout knows only rent and deposit. Anything else owed to the resident needs the full settlement.
        if (await db.Settlements.AnyAsync(s => s.ResidentId == id && s.Status != "Cancelled")) throw ApiException.Conflict("A final settlement has been started for this resident. Complete or cancel it first.");
        if (await receipts.Advance(id) > 0) throw ApiException.Conflict("This resident has an advance to return. Use the final settlement instead.");
        if (await db.Refunds.AnyAsync(r => r.ResidentId == id && (r.Status == "Requested" || r.Status == "Approved" || r.Status == "Processing"))) throw ApiException.Conflict("This resident has a refund in progress. Finish or cancel it first.");
        var bills = await db.Invoices.Include(i => i.Payments).Where(i => i.ResidentId == id).ToListAsync();
        static decimal Due(Invoice i) => i.Amount - i.Payments.Sum(p => p.Amount);
        if (!Money.Valid(input.Damage) || !Money.Valid(input.Refund) || !Money.Valid(input.ApplyRent) || input.CheckoutDate < resident.JoinedOn || input.CheckoutDate > Clock.Today
            || input.ApplyRent != bills.Sum(Due) || input.Damage + input.Refund + input.ApplyRent != resident.Deposit)
            throw ApiException.Invalid("Pay excess dues first. Rent, damage and refund must reconcile to deposit.");
        var notices = await ClosableNotices(id);
        foreach (var invoice in bills.Where(i => Due(i) > 0))
            db.Payments.Add(new Payment { InvoiceId = invoice.Id, Amount = Due(invoice), Method = "Deposit", PaidOn = input.CheckoutDate });
        (resident.Damage, resident.Refund, resident.ApplyRent) = (input.Damage, input.Refund, input.ApplyRent);
        Entry(id, "Damage", input.Damage, on: input.CheckoutDate);
        Entry(id, "Rent", input.ApplyRent, on: input.CheckoutDate);
        Entry(id, "Refund", input.Refund, on: input.CheckoutDate);
        await Leave(resident, input.CheckoutDate, notices);
        return resident;
    }

    // Approved notices, which a checkout completes. One still waiting for a decision stops the checkout.
    public async Task<List<OperationalRecord>> ClosableNotices(int id)
    {
        var notices = await db.Records.Where(a => a.ResidentId == id && a.Module == "vacating" && a.Status != "Archived" && a.Status != "Rejected" && a.Status != "Cancelled" && a.Status != "Completed").ToListAsync();
        return notices.Any(a => a.Status != "Approved") ? throw ApiException.Conflict("Approve pending notice first") : notices;
    }

    // Ends the stay and the login once the money is settled, and frees the bed.
    public async Task Leave(Resident resident, DateOnly on, List<OperationalRecord> notices)
    {
        foreach (var notice in notices) { notice.Status = "Completed"; db.RecordEvents.Add(new RecordEvent { RecordId = notice.Id, Kind = "Stage", FromStatus = "Approved", ToStatus = "Completed", Note = "Checked out", UserId = tenant.UserId }); }
        await CancelMoves(resident.Id, "Checked out");
        await db.EndStay(resident, on, "Checked out");
        (resident.Status, resident.CheckoutDate) = ("Checked out", on);
        await db.SaveChangesAsync();
        if (await db.Users.SingleOrDefaultAsync(u => u.ResidentId == resident.Id && u.TenantId == resident.TenantId) is { } user) { await sessions.EndAll(user); await mobiles.Release(user); }
        logger.LogInformation("Resident {ResidentId} checked out", resident.Id);
    }

    public async Task<object> Stay(int id)
    {
        var resident = await db.Residents.AsNoTracking().Where(r => r.Id == id && r.Status == "Active")
            .Select(r => new { r.Id, r.Name, r.Phone, r.Email, r.JoinedOn, r.Rent, r.RentPlan, r.Deposit, r.Organization, r.EmergencyContact, r.PhotoUrl, r.ExpectedVacating }).SingleOrDefaultAsync()
            ?? throw ApiException.NotFound("This resident is no longer active.");
        var notice = await db.Records.Where(x => x.ResidentId == id && x.Module == "vacating" && (x.Status == "Approved" || x.Status == "Requested"))
            .OrderByDescending(x => x.Id).Select(x => (DateOnly?)x.RecordDate).FirstOrDefaultAsync();
        var invoices = await db.Invoices.AsNoTracking().Where(i => i.ResidentId == id).OrderByDescending(i => i.Month).Select(i => new
        {
            i.Id, i.Month, i.Amount, balance = i.Amount - i.Payments.Sum(p => p.Amount),
            payments = i.Payments.OrderByDescending(p => p.PaidOn).Select(p => new { p.Id, p.PaidOn, p.Amount, p.Method, p.Reference })
        }).ToListAsync();
        return new
        {
            resident.Id, resident.Name, resident.Phone, resident.Email, resident.JoinedOn, resident.Rent, resident.RentPlan, resident.Deposit, resident.Organization,
            resident.EmergencyContact, resident.PhotoUrl, expectedVacating = resident.ExpectedVacating ?? notice, invoices
        };
    }

    public async Task ChangeStay(int id, StayChange input)
    {
        var resident = await Active(id);
        if (input.ExpectedVacating is { } date && resident.ExpectedVacating != date)
        {
            if (date < Clock.Today || date < resident.ExpectedVacating) throw ApiException.Invalid("Choose a later departure date.");
            resident.ExpectedVacating = date;
        }
        if (input.PhotoUrl != null && !BedInventory.ValidPhoto(input.PhotoUrl)) throw ApiException.Invalid("Use an HTTPS photo URL.");
        resident.PhotoUrl = input.PhotoUrl;
        await db.SaveChangesAsync();
    }

    // A planned move makes no sense once the resident has left or moved some other way. Its bed is given back.
    async Task CancelMoves(int residentId, string why)
    {
        foreach (var move in await db.Records.Where(r => r.Module == "transfers" && r.ResidentId == residentId && r.Status == "Scheduled").ToListAsync())
        {
            db.RecordEvents.Add(new RecordEvent { RecordId = move.Id, Kind = "Stage", FromStatus = move.Status, ToStatus = "Cancelled", Note = why, UserId = tenant.UserId });
            move.Status = "Cancelled";
            await db.Release(await db.BedHolds.SingleOrDefaultAsync(h => h.RecordId == move.Id));
        }
    }

    async Task<Resident> Active(int id) => await db.Residents.SingleOrDefaultAsync(x => x.Id == id && x.Status == "Active") ?? throw ApiException.NotFound("Resident not found.");
    void Entry(int residentId, string kind, decimal amount, string? idempotencyKey = null, DateOnly? on = null, string method = "")
    {
        if (amount > 0) db.Ledger.Add(new DepositEntry { ResidentId = residentId, Kind = kind, Amount = amount, IdempotencyKey = idempotencyKey, OccurredOn = on ?? Clock.Today, Method = method, UserId = tenant.UserId == 0 ? null : tenant.UserId });
    }
}

public sealed class AdmissionResult
{
    public string? PortalMethod { get; init; }
    public int Id { get; init; }
    public bool PortalEnabled { get; set; }
    public bool EmailSent { get; set; }
    public string? LoginError { get; set; }
}

public sealed class PortalResult
{
    public string PortalMethod { get; init; } = "Email";
    public bool Enabled { get; init; }
    public bool EmailSent { get; set; }
    public string? LoginError { get; set; }
}

public sealed class ResidentRow
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Phone { get; init; } = "";
    public string? Email { get; init; }
    public int? PropertyId { get; init; }
    public string? Property { get; init; }
    public int? RoomId { get; init; }
    public string? Room { get; init; }
    public int? Bed { get; init; }
    public DateOnly JoinedOn { get; init; }
    public DateOnly? ExpectedVacating { get; init; }
    public decimal Rent { get; init; }
    public decimal Deposit { get; init; }
    public decimal Balance { get; init; }
    public string Status { get; init; } = "";
    public string Organization { get; init; } = "";
    public string EmergencyContact { get; init; } = "";
    public DateOnly? CheckoutDate { get; init; }
    public decimal Damage { get; init; }
    public decimal ApplyRent { get; init; }
    public decimal Refund { get; init; }
    public bool PortalEnabled { get; init; }
}
