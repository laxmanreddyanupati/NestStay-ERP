using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// What happens to an invoice after it exists, and the services and discounts that go on the next one.
// Nothing here edits an old line: every change adds one and says who made it and why.
public sealed class InvoiceService(NestStayDbContext db, ReceiptService receipts, ITenantContext tenant, AuditScope audit)
{
    static readonly string[] ItemKinds = ["Food", "Service", "Other", "Discount"];
    public static readonly string[] LateFeeModes = ["None", "Fixed", "Percent", "Daily"];

    int? User => tenant.UserId == 0 ? null : tenant.UserId;

    async Task<Invoice> Find(int id) => await db.Invoices.SingleOrDefaultAsync(i => i.Id == id) ?? throw ApiException.NotFound("Invoice not found.");
    async Task<decimal> Paid(int id) => await db.Payments.Where(p => p.InvoiceId == id).SumAsync(p => (decimal?)p.Amount) ?? 0m;

    public async Task AddLine(Invoice invoice, string kind, string description, decimal amount, DateOnly on, string? key = null)
    {
        if (amount == 0) return;
        if (invoice.Amount + amount < 0) throw ApiException.Invalid($"This invoice is for INR {invoice.Amount:0.00}, so it cannot be reduced by more than that.");
        db.InvoiceLines.Add(new InvoiceLine { InvoiceId = invoice.Id, Kind = kind, Description = RentRun.Short(description), Amount = amount, OccurredOn = on, UserId = User, DedupeKey = key });
        invoice.Amount += amount;
        await db.SaveChangesAsync();
        if (amount < 0) await receipts.ReleaseExcess(invoice); else await receipts.ApplyAdvance(invoice.ResidentId);
    }

    public async Task<object> Get(int id)
    {
        var invoice = await db.Invoices.AsNoTracking().Where(i => i.Id == id).Select(i => new { i.Id, i.ResidentId, Resident = i.Resident!.Name, Property = i.Resident.Room!.Property!.Name, Room = i.Resident.Room.Number, i.Month, i.Kind, i.PeriodStart, i.PeriodEnd, i.DueDate, i.Amount, i.CreatedAt, i.CancelledAt, i.CancelReason }).SingleOrDefaultAsync() ?? throw ApiException.NotFound("Invoice not found.");
        var lines = await db.InvoiceLines.AsNoTracking().Where(l => l.InvoiceId == id).OrderBy(l => l.Id).Select(l => new { l.Id, l.Kind, l.Description, l.Amount, l.OccurredOn, l.CreatedAt, By = db.Users.Where(u => u.Id == l.UserId && u.TenantId == l.TenantId).Select(u => u.Name).FirstOrDefault() }).ToListAsync();
        var payments = await db.Payments.AsNoTracking().Where(p => p.InvoiceId == id).OrderBy(p => p.Id).Select(p => new { p.Id, p.ReceiptId, p.Amount, p.Method, p.PaidOn, Reference = p.Reference.StartsWith(ReceiptService.LegacyKeyPrefix) ? "" : p.Reference }).ToListAsync();
        var paid = payments.Sum(p => p.Amount);
        var (due, advance) = (await receipts.Balances([invoice.ResidentId])).GetValueOrDefault(invoice.ResidentId);
        return new { invoice, lines, payments, paid, balance = invoice.Amount - paid, otherDues = due - (invoice.Amount - paid), advance };
    }

    // A reduction the owner agrees to after the invoice was issued.
    public async Task<object> Credit(int id, CreditRequest input)
    {
        var invoice = await Find(id);
        if (invoice.CancelledAt != null) throw ApiException.Conflict("This invoice was cancelled.");
        if (!Money.Valid(input.Amount) || input.Amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        await AddLine(invoice, input.Discount ? "Discount" : "Credit note", input.Reason.Trim(), -input.Amount, Clock.Today);
        audit.Details = RentRun.Short($"INR {input.Amount:0.00}: {input.Reason.Trim()}", 300);
        return await Get(id);
    }

    // The invoice stays on record with a credit note for all of it. What was paid becomes the resident's advance.
    public async Task<object> Cancel(int id, CancelRequest input)
    {
        var invoice = await Find(id);
        if (invoice.CancelledAt != null) throw ApiException.Conflict("This invoice was already cancelled.");
        if (await db.ElectricityShares.AnyAsync(s => s.InvoiceId == id)) throw ApiException.Conflict("This invoice includes electricity. Cancel the meter reading instead, or add a credit note.");
        (invoice.CancelledAt, invoice.CancelReason) = (DateTimeOffset.UtcNow, input.Reason.Trim());
        await AddLine(invoice, "Credit note", $"Invoice cancelled: {input.Reason.Trim()}", -invoice.Amount, Clock.Today);
        if (input.Reissue)
        {
            // Opens the period again, so the next billing run creates a correct invoice with the same one-off items.
            invoice.PeriodKey = $"void:{invoice.Id}";
            foreach (var item in await db.BillingItems.Where(i => i.InvoiceId == id).ToListAsync()) item.InvoiceId = null;
        }
        await db.SaveChangesAsync();
        audit.Details = RentRun.Short(input.Reason.Trim(), 300);
        return await Get(id);
    }

    // A charge that cannot wait for the next rent invoice.
    public async Task<object> ChargeNow(ChargeRequest input, string? key)
    {
        var period = key == null ? $"charge:{Guid.NewGuid():N}" : "charge:" + Tokens.Hash(key)[..40];
        if (await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.PeriodKey == period) is { } prior)
            return prior.ResidentId == input.ResidentId && prior.Amount == input.Amount ? await Get(prior.Id) : throw ApiException.Conflict("This Idempotency-Key was used for a different charge.");
        if (!ItemKinds.Contains(input.Kind) || input.Kind == "Discount") throw ApiException.Invalid("Choose Food, Service or Other.");
        if (!Money.Valid(input.Amount) || input.Amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (!await db.Residents.AnyAsync(r => r.Id == input.ResidentId && r.Status == "Active")) throw ApiException.NotFound("Resident not found.");
        var due = input.DueDate ?? Clock.Today;
        if (due < Clock.Today || due > Clock.Today.AddDays(90)) throw ApiException.Invalid("Choose a due date within the next 90 days.");
        var invoice = await Issue(input.ResidentId, input.Kind, period, due, [new(input.Kind, input.Description.Trim(), input.Amount)]);
        audit.EntityId = invoice.Id;
        audit.Details = RentRun.Short($"INR {input.Amount:0.00}: {input.Description.Trim()}", 300);
        return await Get(invoice.Id);
    }

    // Any invoice other than rent. The key stops the same thing being billed twice.
    public async Task<Invoice> Issue(int residentId, string kind, string periodKey, DateOnly due, IReadOnlyList<DraftLine> lines, DateOnly? on = null, DateOnly? start = null, DateOnly? end = null)
    {
        var day = on ?? Clock.Today;
        var invoice = new Invoice { ResidentId = residentId, Kind = kind, Month = day.ToString("yyyy-MM"), DueDate = due, PeriodKey = periodKey, PeriodStart = start, PeriodEnd = end, Amount = lines.Sum(l => l.Amount) };
        foreach (var line in lines) invoice.Lines.Add(new InvoiceLine { Kind = line.Kind, Description = RentRun.Short(line.Description), Amount = line.Amount, OccurredOn = day, UserId = User, DedupeKey = line.Key });
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        await receipts.ApplyAdvance(residentId);
        return invoice;
    }

    // Changing rooms after rent was billed: the days from the move on, in that period and in any later one, move to the new rent.
    public async Task Moved(int residentId, decimal oldRent, decimal newRent, DateOnly on)
    {
        var terms = await RentRun.Load(db, db.Residents.Where(r => r.Id == residentId)).SingleAsync();
        if (!terms.ProrateTransfers || oldRent == newRent) return;
        var rules = terms.Rules;
        foreach (var invoice in await db.Invoices.Where(i => i.ResidentId == residentId && i.PeriodKey!.StartsWith("rent:") && i.CancelledAt == null).OrderBy(i => i.Id).ToListAsync())
        {
            if (!DateOnly.TryParseExact(invoice.Month + "-01", "yyyy-MM-dd", out var first)) first = on;
            var (start, end) = (invoice.PeriodStart ?? first, invoice.PeriodEnd ?? first.AddMonths(1).AddDays(-1));
            if (end < on) continue;
            var (period, from) = (rules.PeriodAt(start), start > on ? start : on);
            var difference = (rules with { Rent = newRent }).Charge(period, from, end) - (rules with { Rent = oldRent }).Charge(period, from, end);
            var days = end.DayNumber - from.DayNumber + 1;
            // Never below zero, for an invoice that was already reduced by more than the difference.
            await AddLine(invoice, difference < 0 ? "Credit note" : "Rent", $"Room change on {on:d MMM}: {days} of {period.Days} days from INR {oldRent:0.##} to INR {newRent:0.##}", Math.Max(difference, -invoice.Amount), from);
        }
    }

    // ---- Services and discounts ----

    public async Task<object> Items(int? residentId, int? propertyId) => await db.BillingItems.AsNoTracking().Where(i => i.CancelledAt == null && (residentId == null || i.ResidentId == residentId)).OrderByDescending(i => i.Id)
        .Join(db.Residents.Where(r => r.Status == "Active" && (propertyId == null || r.Room!.PropertyId == propertyId)), i => i.ResidentId, r => r.Id, (i, r) => new { i.Id, i.ResidentId, Resident = r.Name, i.Kind, i.Description, i.Mode, i.Amount, i.Recurring, i.StartsOn, i.EndsOn, i.InvoiceId }).Take(500).ToListAsync();

    public async Task<object> AddItem(BillingItemRequest input)
    {
        if (!ItemKinds.Contains(input.Kind)) throw ApiException.Invalid("Choose Food, Service, Other or Discount.");
        if (input.Kind == "Discount" && !StaffPermissions.IsOwner(tenant.Role)) throw ApiException.Forbidden("Only the owner can give a discount.");
        if (input.Mode is not ("Amount" or "Percent") || input.Mode == "Percent" && input.Kind != "Discount") throw ApiException.Invalid("Only a discount can be a percentage.");
        if (!Money.Valid(input.Amount) || input.Amount <= 0 || input.Mode == "Percent" && input.Amount > 100) throw ApiException.Invalid(input.Mode == "Percent" ? "Enter a percentage up to 100." : "Enter an amount with up to two decimal places.");
        if (input.EndsOn < input.StartsOn) throw ApiException.Invalid("The last day must be after the first.");
        if (!await db.Residents.AnyAsync(r => r.Id == input.ResidentId && r.Status == "Active")) throw ApiException.NotFound("Resident not found.");
        var item = new BillingItem { ResidentId = input.ResidentId, Kind = input.Kind, Description = input.Description.Trim(), Mode = input.Mode, Amount = input.Amount, Recurring = input.Recurring, StartsOn = input.StartsOn, EndsOn = input.EndsOn, UserId = User };
        db.BillingItems.Add(item);
        await db.SaveChangesAsync();
        audit.EntityId = item.Id;
        audit.Details = RentRun.Short($"{item.Kind} {item.Amount:0.##}{(item.Mode == "Percent" ? "%" : "")} for resident {item.ResidentId}: {item.Description}", 300);
        return new { item.Id };
    }

    public async Task EndItem(int id, DateOnly? on)
    {
        var item = await db.BillingItems.SingleOrDefaultAsync(i => i.Id == id && i.CancelledAt == null) ?? throw ApiException.NotFound("Item not found.");
        if (item.Kind == "Discount" && !StaffPermissions.IsOwner(tenant.Role)) throw ApiException.Forbidden("Only the owner can change a discount.");
        if (!item.Recurring && item.InvoiceId != null) throw ApiException.Conflict("This is already on an invoice. Add a credit note to that invoice instead.");
        if (!item.Recurring || on is { } day && day < item.StartsOn) item.CancelledAt = DateTimeOffset.UtcNow;
        else item.EndsOn = on ?? Clock.Today;
        await db.SaveChangesAsync();
    }

    // ---- How rent is charged ----

    public async Task<object> Plan(int residentId) => await db.Residents.AsNoTracking().Where(r => r.Id == residentId).Select(r => new { r.Id, r.Name, r.RentPlan, r.BillingCycle, r.Rent, r.DepositAgreed, r.Deposit, r.JoinedOn, PropertyCycle = r.Room!.Property!.BillingCycle }).SingleOrDefaultAsync() ?? throw ApiException.NotFound("Resident not found.");

    public async Task<object> SavePlan(int residentId, RentPlanRequest input)
    {
        var resident = await db.Residents.SingleOrDefaultAsync(r => r.Id == residentId && r.Status == "Active") ?? throw ApiException.NotFound("Resident not found.");
        CheckPlan(input.RentPlan, input.BillingCycle);
        if (!Money.Valid(input.Rent) || input.DepositAgreed is { } agreed && !Money.Valid(agreed)) throw ApiException.Invalid("Enter amounts with up to two decimal places.");
        audit.Details = $"{resident.RentPlan} INR {resident.Rent:0.##} to {input.RentPlan} INR {input.Rent:0.##}";
        (resident.RentPlan, resident.BillingCycle, resident.Rent, resident.DepositAgreed) = (input.RentPlan, input.BillingCycle ?? "", input.Rent, input.DepositAgreed);
        await db.SaveChangesAsync();
        return await Plan(residentId);
    }

    public static void CheckPlan(string? plan, string? cycle)
    {
        if (plan is not ("Monthly" or "Weekly" or "Daily")) throw ApiException.Invalid("Choose a monthly, weekly or daily plan.");
        if (cycle is not (null or "" or "Calendar" or "Joining")) throw ApiException.Invalid("Choose the calendar month or the joining date.");
    }

    public async Task<object> Settings() => await db.Properties.AsNoTracking().Where(p => !p.IsArchived).OrderBy(p => p.Name).Select(p => new
    {
        p.Id, p.Name, p.BillingCycle, p.RentDueDay, p.PaymentDueDays, p.ProrateFirstMonth, p.ProrateTransfers, p.CreditUnusedDays, p.ChargeShortNotice, p.NoticeDays, p.LateFeeMode, p.LateFeeAmount, p.LateFeeGraceDays, p.LateFeeCap, p.LateFeeFrom, p.ExpenseApprovalOver
    }).ToListAsync();

    public async Task SaveSettings(int propertyId, BillingSettings input)
    {
        var p = await db.Properties.SingleOrDefaultAsync(x => x.Id == propertyId && !x.IsArchived) ?? throw ApiException.NotFound("Property not found.");
        if (input.BillingCycle is not ("Calendar" or "Joining")) throw ApiException.Invalid("Choose the calendar month or the joining date.");
        if (!LateFeeModes.Contains(input.LateFeeMode)) throw ApiException.Invalid("Choose how late fees are charged.");
        if (!Money.Valid(input.LateFeeAmount) || !Money.Valid(input.LateFeeCap) || !Money.Valid(input.ExpenseApprovalOver)) throw ApiException.Invalid("Enter amounts with up to two decimal places.");
        if (input.LateFeeMode != "None" && input.LateFeeAmount <= 0 || input.LateFeeMode == "Percent" && input.LateFeeAmount > 100) throw ApiException.Invalid("Enter the late fee.");
        if (p.LateFeeMode == "None" && input.LateFeeMode != "None") p.LateFeeFrom = Clock.Today;
        (p.BillingCycle, p.RentDueDay, p.PaymentDueDays) = (input.BillingCycle, input.RentDueDay is null or 0 ? null : input.RentDueDay, input.PaymentDueDays);
        (p.ProrateFirstMonth, p.ProrateTransfers, p.CreditUnusedDays, p.ChargeShortNotice) = (input.ProrateFirstMonth, input.ProrateTransfers, input.CreditUnusedDays, input.ChargeShortNotice);
        (p.LateFeeMode, p.LateFeeAmount, p.LateFeeGraceDays, p.LateFeeCap, p.ExpenseApprovalOver) = (input.LateFeeMode, input.LateFeeAmount, input.LateFeeGraceDays, input.LateFeeCap, input.ExpenseApprovalOver);
        audit.Details = $"{p.BillingCycle}, late fee {p.LateFeeMode}";
        await db.SaveChangesAsync();
    }

    // ---- Late fees ----

    // Run once a day. Keys make a repeat harmless, and days missed while nothing ran are caught up.
    public async Task<(int Invoices, decimal Total)> ChargeLateFees(CancellationToken cancellationToken)
    {
        var today = Clock.Today;
        var late = await db.Invoices.Where(i => i.PeriodKey!.StartsWith("rent:") && i.CancelledAt == null && i.DueDate < today && i.Resident!.Room!.Property!.LateFeeMode != "None" && i.DueDate >= i.Resident.Room.Property.LateFeeFrom)
            .Select(i => new { Invoice = i, i.Resident!.Room!.Property!.LateFeeMode, i.Resident.Room.Property.LateFeeAmount, i.Resident.Room.Property.LateFeeGraceDays, i.Resident.Room.Property.LateFeeCap, Balance = i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) }).Where(x => x.Balance > 0).ToListAsync(cancellationToken);
        var ids = late.Select(x => x.Invoice.Id).ToList();
        var charged = (await db.InvoiceLines.Where(l => ids.Contains(l.InvoiceId) && l.Kind == "Late fee").Select(l => new { l.InvoiceId, l.Amount, l.OccurredOn }).ToListAsync(cancellationToken)).ToLookup(l => l.InvoiceId);
        var (count, total) = (0, 0m);
        foreach (var row in late)
        {
            var (invoice, last) = (row.Invoice, row.Invoice.DueDate.AddDays(row.LateFeeGraceDays));
            if (today <= last) continue;
            var before = charged[invoice.Id].ToList();
            decimal fee;
            string key = $"late:{invoice.Id}", text = "Late fee";
            if (row.LateFeeMode == "Daily")
            {
                if (before.Count > 0 && before.Max(l => l.OccurredOn) is var through && through > last) last = through;
                var days = today.DayNumber - last.DayNumber;
                if (days <= 0) continue;
                (fee, key, text) = (row.LateFeeAmount * days, $"{key}:{today:yyyy-MM-dd}", $"Late fee, {days} day{(days == 1 ? "" : "s")} to {today:d MMM yyyy}");
            }
            else if (before.Count > 0) continue;
            else fee = row.LateFeeMode == "Percent" ? decimal.Round(row.Balance * row.LateFeeAmount / 100, 2, MidpointRounding.AwayFromZero) : row.LateFeeAmount;
            if (row.LateFeeCap > 0) fee = Math.Min(fee, row.LateFeeCap - before.Sum(l => l.Amount));
            if (fee <= 0) continue;
            await AddLine(invoice, "Late fee", text, fee, today, key);
            (count, total) = (count + 1, total + fee);
        }
        return (count, total);
    }
}

public sealed record CreditRequest(decimal Amount, [Required, MaxLength(150)] string Reason, bool Discount = false);
public sealed record CancelRequest([Required, MaxLength(150)] string Reason, bool Reissue = false);
public sealed record ChargeRequest(int ResidentId, [Required, MaxLength(20)] string Kind, [Required, MaxLength(150)] string Description, decimal Amount, DateOnly? DueDate);
public sealed record BillingItemRequest(int ResidentId, [Required, MaxLength(20)] string Kind, [Required, MaxLength(150)] string Description, decimal Amount, DateOnly StartsOn, DateOnly? EndsOn = null, bool Recurring = false, [MaxLength(10)] string Mode = "Amount");
public sealed record EndItemRequest(DateOnly? On);
public sealed record RentPlanRequest([Required, MaxLength(10)] string RentPlan, [MaxLength(10)] string? BillingCycle, decimal Rent, decimal? DepositAgreed);
public sealed record BillingSettings([Required] string BillingCycle, [Range(0, 28)] int? RentDueDay, [Range(0, 60)] int PaymentDueDays, bool ProrateFirstMonth, bool ProrateTransfers, bool CreditUnusedDays, bool ChargeShortNotice,
    [Required] string LateFeeMode, decimal LateFeeAmount, [Range(0, 60)] int LateFeeGraceDays, decimal LateFeeCap, decimal ExpenseApprovalOver = 0);
