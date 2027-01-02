using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Residents;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// The final account. Staff prepare it, the owner approves the exact figures, and completing it posts everything and
// frees the bed in one transaction. Until then nothing about the resident changes.
public sealed class SettlementService(NestStayDbContext db, RentRun rent, InvoiceService invoices, ReceiptService receipts, DepositService deposits, MeterService meters, ResidentService residents,
    BillingDocumentService documents, ITenantContext tenant, AuditScope audit, BrandingService branding, ILogger<SettlementService> logger)
{
    bool IsOwner => StaffPermissions.IsOwner(tenant.Role);

    // Group: Owed, Charge, Credit, Deposit or Result.
    public sealed record Line(string Group, string Label, decimal Amount);
    sealed record Work(List<InvoiceDraft> Rent, List<(int InvoiceId, string Text, decimal Amount)> Unused, decimal Notice, string NoticeText, List<MeterService.Share> Electricity, decimal Damage, decimal DamageFromDeposit, decimal DuesFromDeposit, decimal DepositBack, decimal AdvanceBack, List<Line> Lines, List<string> Warnings)
    {
        public decimal Charges { get; init; }
        public decimal Credits { get; init; }
        public decimal Deposit { get; init; }
        public decimal Payable { get; init; }
        public List<SettlementCharge> Damages { get; init; } = [];
        public decimal Refundable => DepositBack + AdvanceBack;
    }

    static SettlementInput Input(Settlement s) => JsonSerializer.Deserialize<SettlementInput>(s.InputJson, JsonSerializerOptions.Web)!;

    async Task<Work> Calculate(SettlementInput input, CancellationToken cancellationToken)
    {
        var resident = await db.Residents.AsNoTracking().Include(r => r.Room).ThenInclude(r => r!.Property).SingleOrDefaultAsync(r => r.Id == input.ResidentId && r.Status == "Active", cancellationToken) ?? throw ApiException.NotFound("Resident not found.");
        var (property, last) = (resident.Room!.Property!, input.CheckoutOn);
        if (last < resident.JoinedOn || last > Clock.Today.AddDays(60)) throw ApiException.Invalid("Choose a checkout date during the stay, up to 60 days ahead.");
        foreach (var extra in (input.Damages ?? []).Concat(input.Charges ?? []))
            if (string.IsNullOrWhiteSpace(extra.Description) || extra.Description.Length > 150 || !Money.Valid(extra.Amount) || extra.Amount <= 0) throw ApiException.Invalid("Describe each charge and give its amount.");
        if ((input.Damages?.Count ?? 0) > 20 || (input.Charges?.Count ?? 0) > 20 || input.NoticeCharge is { } asked && !Money.Valid(asked)) throw ApiException.Invalid("Check the charges.");
        if (await db.Refunds.AnyAsync(r => r.ResidentId == resident.Id && DepositService.Waiting.Contains(r.Status), cancellationToken)) throw ApiException.Conflict("This resident has a refund in progress. Finish or cancel it before the settlement.");

        var (lines, warnings) = (new List<Line>(), new List<string>());
        var person = await RentRun.Load(db, db.Residents.Where(r => r.Id == resident.Id)).SingleAsync(cancellationToken);
        var terms = person.Rules;
        // Daily rent is only ever for days stayed.
        var byDay = property.CreditUnusedDays || terms.Plan == "Daily";

        // 1. What has been billed and not paid.
        foreach (var due in await receipts.Dues(resident.Id)) lines.Add(new("Owed", $"{due.Kind} invoice #{due.Id}, {due.Month}", due.Balance));

        // 2. Rent up to the last day that was never billed.
        var drafts = await rent.Plan(new(new DateOnly(last.Year, last.Month, 1), last, null, ResidentIds: [resident.Id], EndOn: byDay ? last : null), cancellationToken);
        if (terms.IsCalendar && await db.Invoices.Where(i => i.ResidentId == resident.Id && i.PeriodKey!.StartsWith("rent:")).MaxAsync(i => (string?)i.Month, cancellationToken) is { } newest && string.CompareOrdinal(newest, last.AddMonths(-1).ToString("yyyy-MM")) < 0 && resident.JoinedOn < new DateOnly(last.Year, last.Month, 1))
            warnings.Add($"The newest rent invoice is for {newest}. Create the missing months first if they should be charged.");
        foreach (var line in drafts.SelectMany(d => d.Lines)) lines.Add(new(line.Amount < 0 ? "Credit" : "Charge", line.Description, Math.Abs(line.Amount)));

        // 3. Rent already billed for days after the last day.
        var billed = await db.Invoices.AsNoTracking().Where(i => i.ResidentId == resident.Id && i.PeriodKey!.StartsWith("rent:") && i.CancelledAt == null).Select(i => new { i.Id, i.Month, i.PeriodStart, i.PeriodEnd, i.Amount,
            // What was charged for rent after discounts and corrections, and how the first line describes it.
            Rent = i.Lines.Where(l => l.Kind == "Rent" || l.Kind == "Discount" || l.Kind == "Credit note").Sum(l => (decimal?)l.Amount) ?? 0m, Text = i.Lines.Where(l => l.Kind == "Rent").OrderBy(l => l.Id).Select(l => l.Description).FirstOrDefault(),
            Paid = i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m, FromDeposit = i.Payments.Where(p => p.ReceiptId == null && p.Method == "Deposit").Sum(p => (decimal?)p.Amount) ?? 0m }).ToListAsync(cancellationToken);
        // The rent of each room, when a room change counts by the day.
        var stays = !person.ProrateTransfers ? null : (await db.Occupancies.AsNoTracking().Where(o => o.ResidentId == resident.Id).OrderBy(o => o.FromDate).ThenBy(o => o.Id).Select(o => new { o.FromDate, o.Rent }).ToListAsync(cancellationToken)).Select(o => (o.FromDate, o.Rent)).ToList();
        if (stays is { Count: > 0 }) stays[^1] = (stays[^1].FromDate, resident.Rent);
        var toDeposit = 0m;
        var through = drafts.Select(d => (DateOnly?)d.PeriodEnd).Max();
        var unused = new List<(int, string, decimal)>();
        foreach (var invoice in billed)
        {
            var first = DateOnly.ParseExact(invoice.Month + "-01", "yyyy-MM-dd");
            var (start, end) = (invoice.PeriodStart ?? first, invoice.PeriodEnd ?? first.AddMonths(1).AddDays(-1));
            if (through == null || end > through) through = end;
            if (!byDay || end <= last) continue;
            var from = start > last ? start : last.AddDays(1);
            // The unused days' share of what this invoice really charged, so a discount or an old rent is not given back as more.
            // A first month that was charged in full is spread over the whole month.
            var period = terms.PeriodAt(start);
            var whole = terms.Days(invoice.Text == terms.Describe(period, period.Start, period.End) ? period.Start : start, end, stays);
            if (whole <= 0) continue;
            var credit = Math.Min(decimal.Round(invoice.Rent * terms.Days(from, end, stays) / whole, 2, MidpointRounding.AwayFromZero), invoice.Amount);
            if (credit <= 0) continue;
            var text = $"Unused rent, {from:d MMM} to {end:d MMM yyyy}";
            unused.Add((invoice.Id, text, credit));
            // Rent that was paid from the deposit goes back into the deposit, after what came from receipts.
            var back = Math.Min(invoice.FromDeposit, Math.Max(0, credit - Math.Max(0, invoice.Amount - invoice.Paid) - (invoice.Paid - invoice.FromDeposit)));
            toDeposit += back;
            if (credit > back) lines.Add(new("Credit", text, credit - back));
            if (back > 0) lines.Add(new("Deposit", $"{text}, back to the deposit", back));
        }

        // 4. Leaving before the notice period is over. Days already paid for are not charged again.
        var (notice, noticeText) = (input.NoticeCharge ?? 0, "Notice period");
        var given = await db.Records.AsNoTracking().Where(r => r.Module == "vacating" && r.ResidentId == resident.Id && (r.Status == "Approved" || r.Status == "Requested")).OrderByDescending(r => r.Id).Select(r => new { r.Status, r.CreatedAt }).FirstOrDefaultAsync(cancellationToken);
        if (given?.Status == "Requested") warnings.Add("The notice to leave is still waiting for a decision. Approve it before completing the checkout.");
        // Without a notice, the day this settlement was first prepared counts. Otherwise the charge would grow each day until it is completed.
        var told = given?.CreatedAt ?? await db.Settlements.Where(s => s.ResidentId == resident.Id && s.Status != "Cancelled").Select(s => (DateTimeOffset?)s.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        var noticed = told is { } at ? DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromMinutes(330)).DateTime) : Clock.Today;
        var earliest = noticed.AddDays(property.NoticeDays);
        if (last < earliest)
        {
            var paidTo = byDay || through == null || through < last ? last : through.Value;
            var days = earliest.DayNumber - paidTo.DayNumber;
            if (input.NoticeCharge == null && property.ChargeShortNotice && days > 0)
            {
                var day = terms.Plan switch { "Daily" => resident.Rent, "Weekly" => resident.Rent / 7, _ => resident.Rent / terms.PeriodAt(last).Days };
                (notice, noticeText) = (decimal.Round(day * days, 2, MidpointRounding.AwayFromZero), $"Short notice, {days} day{(days == 1 ? "" : "s")} of {property.NoticeDays}");
            }
            warnings.Add(given == null ? "No notice to leave is recorded." : $"Notice is short: {property.NoticeDays} days from {noticed:d MMM} ends on {earliest:d MMM yyyy}.");
        }
        if (notice > 0) lines.Add(new("Charge", noticeText, notice));

        // 5. Electricity that was read but not billed.
        var electricity = (await meters.Unbilled(property.Id, resident.Id, cancellationToken, last)).Where(s => s.Amount > 0).ToList();
        foreach (var share in electricity) lines.Add(new("Charge", MeterService.Describe(share), share.Amount));
        if (await db.Meters.AnyAsync(m => m.PropertyId == property.Id && !m.IsArchived && m.Scope != "Common" && (m.Scope == "Property" || m.RoomId == resident.RoomId && (m.Scope == "Room" || m.Bed == resident.Bed)) && !db.MeterReadings.Any(r => r.MeterId == m.Id && r.Status != "Cancelled" && r.ReadOn >= last), cancellationToken))
            warnings.Add("The electricity meter has no reading up to the last day. Record one to include the final units.");
        foreach (var extra in input.Charges ?? []) lines.Add(new("Charge", extra.Description.Trim(), extra.Amount));

        // 6. The advance pays first, then the deposit: what is owed before damage.
        var (due0, advance) = (await receipts.Balances([resident.Id], cancellationToken)).GetValueOrDefault(resident.Id);
        // What was typed in, and what an approved inspection found.
        var damages = (input.Damages ?? []).Concat((await AssetService.Unsettled(db, resident.Id).AsNoTracking().OrderBy(i => i.Id).ToListAsync(cancellationToken)).SelectMany(i => AssetService.Items(i.ItemsJson).Where(x => x.Charge > 0).Select(x => new SettlementCharge(RentRun.Short($"{x.Item}{(string.IsNullOrWhiteSpace(x.Note) ? "" : $", {x.Note}")} (inspection {i.InspectedOn:d MMM})", 150), x.Charge)))).ToList();
        decimal damage = damages.Sum(d => d.Amount), charges = lines.Where(l => l.Group is "Owed" or "Charge").Sum(l => l.Amount), credits = lines.Where(l => l.Group == "Credit").Sum(l => l.Amount);
        foreach (var item in damages) lines.Add(new("Charge", $"Damage: {item.Description.Trim()}", item.Amount));
        if (advance > 0) lines.Add(new("Credit", "Advance held", advance));
        var net = charges - credits - advance;
        var (owed, advanceBack) = (Math.Max(0, net), Math.Max(0, -net));
        var held = resident.Deposit + toDeposit;
        var forDues = Math.Min(held, owed);
        var forDamage = Math.Min(held - forDues, damage);
        // Credit left over pays for damage the deposit does not cover.
        var uncovered = damage - forDamage;
        var fromCredit = Math.Min(uncovered, advanceBack);
        advanceBack -= fromCredit;
        if (resident.Deposit > 0) lines.Add(new("Deposit", "Security deposit held", resident.Deposit));
        var payable = owed - forDues + uncovered - fromCredit;
        return new(drafts, unused, notice, noticeText, electricity, damage, forDamage, forDues, held - forDues - forDamage, advanceBack, lines, warnings) { Charges = charges + damage, Credits = credits + advance, Deposit = held, Payable = payable, Damages = damages };
    }

    static object View(Work w) => new { lines = w.Lines, charges = w.Charges, credits = w.Credits, depositHeld = w.Deposit, usedForDues = w.DuesFromDeposit, usedForDamage = w.DamageFromDeposit, depositBack = w.DepositBack, advanceBack = w.AdvanceBack, payable = w.Payable, refundable = w.Refundable, warnings = w.Warnings };

    public async Task<object> Preview(SettlementInput input, CancellationToken cancellationToken) => View(await Calculate(input, cancellationToken));

    static void Keep(Settlement s, Work w) => (s.LinesJson, s.Charges, s.Credits, s.DepositHeld, s.Payable, s.Refundable) = (JsonSerializer.Serialize(w.Lines, JsonSerializerOptions.Web), w.Charges, w.Credits, w.Deposit, w.Payable, w.Refundable);
    static bool Same(Settlement s, Work w) => (s.Charges, s.Credits, s.DepositHeld, s.Payable, s.Refundable) == (w.Charges, w.Credits, w.Deposit, w.Payable, w.Refundable);

    public async Task<object> Prepare(SettlementInput input, CancellationToken cancellationToken)
    {
        var work = await Calculate(input, cancellationToken);
        var settlement = await db.Settlements.SingleOrDefaultAsync(s => s.ResidentId == input.ResidentId && s.Status != "Cancelled", cancellationToken);
        if (settlement == null) db.Settlements.Add(settlement = new Settlement { ResidentId = input.ResidentId });
        // Any change needs the owner's approval again.
        (settlement.CheckoutOn, settlement.Status, settlement.InputJson, settlement.PreparedByUserId, settlement.ApprovedByUserId, settlement.ApprovedAt) = (input.CheckoutOn, "Draft", JsonSerializer.Serialize(input, JsonSerializerOptions.Web), tenant.UserId, null, null);
        Keep(settlement, work);
        await db.SaveChangesAsync(cancellationToken);
        audit.EntityId = settlement.Id;
        audit.Details = $"To pay INR {work.Payable:0.00}, to return INR {work.Refundable:0.00}";
        return await Get(settlement.Id, cancellationToken);
    }

    async Task<Settlement> Find(int id) => await db.Settlements.SingleOrDefaultAsync(s => s.Id == id) ?? throw ApiException.NotFound("Settlement not found.");

    public async Task<object> Get(int id, CancellationToken cancellationToken)
    {
        var s = await db.Settlements.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw ApiException.NotFound("Settlement not found.");
        var who = await db.Residents.AsNoTracking().Where(r => r.Id == s.ResidentId).Select(r => new { r.Name, Property = r.Room!.Property!.Name, Room = r.Room.Number, r.Bed }).SingleAsync(cancellationToken);
        var live = s.Status is "Draft" or "Approved" ? await Calculate(Input(s), cancellationToken) : null;
        return new
        {
            s.Id, s.ResidentId, resident = who.Name, who.Property, who.Room, who.Bed, s.CheckoutOn, s.Status, input = Input(s), figures = live == null ? null : View(live), lines = JsonSerializer.Deserialize<List<Line>>(s.LinesJson, JsonSerializerOptions.Web), s.Charges, s.Credits, s.DepositHeld, s.Payable, s.Refundable,
            // Something was paid or billed after the figures were last saved.
            changed = live != null && !Same(s, live), s.ApprovedAt, s.CompletedAt,
            approvedBy = await db.Users.Where(u => u.Id == s.ApprovedByUserId && u.TenantId == s.TenantId).Select(u => u.Name).FirstOrDefaultAsync(cancellationToken),
            refunds = await db.Refunds.AsNoTracking().Where(r => r.SettlementId == id).Select(r => new { r.Id, r.Source, r.Amount, r.Status, r.PaidOn, r.Method, r.Reference }).ToListAsync(cancellationToken)
        };
    }

    public async Task<object> Approve(int id, SettlementApproval input, CancellationToken cancellationToken)
    {
        var s = await Find(id);
        if (s.Status is not ("Draft" or "Approved")) throw ApiException.Conflict($"This settlement is already {s.Status.ToLowerInvariant()}.");
        var work = await Calculate(Input(s), cancellationToken);
        if (input.Payable != work.Payable || input.Refundable != work.Refundable) throw ApiException.Conflict("The figures changed since you opened this settlement. Check them again.");
        Keep(s, work);
        (s.Status, s.ApprovedByUserId, s.ApprovedAt) = ("Approved", tenant.UserId, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        audit.Details = $"To pay INR {work.Payable:0.00}, to return INR {work.Refundable:0.00}";
        return await Get(id, cancellationToken);
    }

    public async Task Cancel(int id, string reason)
    {
        var s = await Find(id);
        if (s.Status is not ("Draft" or "Approved")) throw ApiException.Conflict($"This settlement is already {s.Status.ToLowerInvariant()}.");
        s.Status = "Cancelled";
        audit.Details = RentRun.Short(reason.Trim(), 300);
        await db.SaveChangesAsync();
    }

    // Everything below is one transaction: the postings, the refunds to pay, the end of the stay and the free bed.
    public async Task<object> Complete(int id, SettlementCompletion input, CancellationToken cancellationToken)
    {
        var s = await Find(id);
        if (s.Status != "Approved") throw ApiException.Conflict(s.Status == "Draft" ? "The owner has not approved this settlement yet." : $"This settlement is already {s.Status.ToLowerInvariant()}.");
        if (s.CheckoutOn > Clock.Today) throw ApiException.Conflict($"The checkout can be completed on {s.CheckoutOn:dd MMM yyyy}.");
        var request = Input(s);
        var work = await Calculate(request, cancellationToken);
        if (!Same(s, work)) throw ApiException.Conflict("Something was paid or billed after this settlement was approved. The owner must approve the new figures.");
        var resident = await db.Residents.SingleAsync(r => r.Id == s.ResidentId, cancellationToken);
        var notices = await residents.ClosableNotices(resident.Id);
        if (input.Payment is { } given && (given.Amount > work.Payable || given.Amount <= 0)) throw ApiException.Invalid($"The amount to pay is INR {work.Payable:0.00}.");

        foreach (var (invoiceId, text, amount) in work.Unused) await invoices.AddLine(await db.Invoices.SingleAsync(i => i.Id == invoiceId, cancellationToken), "Credit note", text, -amount, s.CheckoutOn, $"unused:{s.Id}:{invoiceId}");
        var final = new List<DraftLine>();
        final.AddRange(work.Rent.SelectMany(d => d.Lines).Where(l => l.Amount > 0));
        if (work.Notice > 0) final.Add(new("Notice", work.NoticeText, work.Notice));
        final.AddRange(work.Electricity.Select(MeterService.Line));
        final.AddRange((request.Charges ?? []).Select(c => new DraftLine("Service", c.Description.Trim(), c.Amount)));
        // Damage the deposit cannot cover is billed like any other charge.
        if (work.Damage > work.DamageFromDeposit) final.Add(new("Damage", "Damage not covered by the deposit: " + string.Join(", ", work.Damages.Select(d => d.Description.Trim())), work.Damage - work.DamageFromDeposit));
        final.AddRange(work.Rent.SelectMany(d => d.Lines).Where(l => l.Amount < 0));
        if (final.Count > 0)
        {
            var invoice = await invoices.Issue(resident.Id, "Settlement", $"settlement:{s.Id}", s.CheckoutOn, final, s.CheckoutOn);
            foreach (var share in work.Electricity) meters.Add(share, invoice.Id);
            var used = work.Rent.SelectMany(d => d.Lines).Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).ToList();
            foreach (var item in await db.BillingItems.Where(i => used.Contains(i.Id) && !i.Recurring).ToListAsync(cancellationToken)) item.InvoiceId = invoice.Id;
        }
        await receipts.ApplyAdvance(resident.Id);
        await deposits.UseForDues(resident.Id, work.DuesFromDeposit, s.CheckoutOn, $"Final settlement #{s.Id}");
        if (work.DamageFromDeposit > 0) deposits.Entry(resident.Id, "Damage", work.DamageFromDeposit, s.CheckoutOn, note: RentRun.Short(string.Join(", ", work.Damages.Select(d => d.Description.Trim())), 300));
        await db.SaveChangesAsync(cancellationToken);
        if (input.Payment is { } payment) await receipts.Record(new ReceiptRequest(resident.Id, payment.Amount, payment.Method, payment.ReceivedOn, payment.Reference, $"Final settlement #{s.Id}"), $"settlement:{s.Id}");
        var left = (await receipts.Dues(resident.Id)).Sum(d => d.Balance);
        if (left != work.Payable - (input.Payment?.Amount ?? 0)) throw new InvalidOperationException("The settlement did not balance.");
        if (left > 0 && !request.AllowOutstanding) throw ApiException.Conflict($"INR {left:0.00} is still to be paid. Record the payment, or ask the owner to approve leaving it unpaid.");

        void Owe(string source, decimal amount) { if (amount > 0) db.Refunds.Add(new Refund { ResidentId = resident.Id, Source = source, Amount = amount, Status = "Approved", Reason = $"Final settlement #{s.Id}", RequestedByUserId = s.PreparedByUserId, DecidedByUserId = s.ApprovedByUserId, DecidedAt = s.ApprovedAt, SettlementId = s.Id, IdempotencyKey = $"settlement:{s.Id}:{source}" }); }
        Owe("Deposit", work.DepositBack);
        Owe("Advance", work.AdvanceBack);
        (resident.Damage, resident.ApplyRent, resident.Refund) = (work.DamageFromDeposit, work.DuesFromDeposit, work.DepositBack);
        foreach (var inspection in await AssetService.Unsettled(db, resident.Id).ToListAsync(cancellationToken)) inspection.SettlementId = s.Id;
        (s.Status, s.CompletedAt) = ("Completed", DateTimeOffset.UtcNow);
        await residents.Leave(resident, s.CheckoutOn, notices);
        audit.Details = $"Paid INR {input.Payment?.Amount ?? 0:0.00}, to return INR {work.Refundable:0.00}";
        logger.LogInformation("Settlement {SettlementId} completed for resident {ResidentId}", s.Id, resident.Id);
        return await Get(id, cancellationToken);
    }

    public IQueryable<SettlementRow> List(ListQuery query)
    {
        var source = db.Settlements.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(s => s.Resident!.Room!.PropertyId == property);
        if (query.ResidentId is { } resident) source = source.Where(s => s.ResidentId == resident);
        if (query.Status is { Length: > 0 } status) source = source.Where(s => s.Status == status);
        if (query.Term is { } term) source = source.Where(s => s.Resident!.Name.ToLower().Contains(term));
        return source.OrderByDescending(s => s.Id).Select(s => new SettlementRow { Id = s.Id, ResidentId = s.ResidentId, Resident = s.Resident!.Name, Property = s.Resident.Room!.Property!.Name, Room = s.Resident.Room.Number, CheckoutOn = s.CheckoutOn, Status = s.Status, Charges = s.Charges, DepositHeld = s.DepositHeld, Payable = s.Payable, Refundable = s.Refundable });
    }

    // residentId limits it to the resident's own statement, which exists once the owner has approved the figures.
    public async Task<(byte[] Content, string Name)> Statement(int id, int? residentId, CancellationToken cancellationToken)
    {
        var s = await db.Settlements.AsNoTracking().Where(x => x.Id == id && (residentId == null || x.ResidentId == residentId && (x.Status == "Approved" || x.Status == "Completed"))).Select(x => new { x.Id, x.Status, x.CheckoutOn, x.LinesJson, x.Payable, x.Refundable, x.Charges, x.Credits, x.DepositHeld, x.CompletedAt, x.Resident!.Name, x.Resident.JoinedOn, Property = x.Resident.Room!.Property!.Name, Room = x.Resident.Room.Number }).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Settlement not found.");
        if (s.Status == "Cancelled") throw ApiException.Conflict("This settlement was cancelled.");
        var lines = JsonSerializer.Deserialize<List<Line>>(s.LinesJson, JsonSerializerOptions.Web)!;
        var brand = await branding.ForDocuments(cancellationToken);
        byte[] Render() => Pdf.Table("Final settlement", s.Status == "Completed" ? $"Settlement #{s.Id}, completed" : $"Settlement #{s.Id}, {(s.Status == "Approved" ? "approved" : "draft, not approved")}", [("Resident", s.Name), ("Property", s.Property), ("Room", s.Room), ("Joined", s.JoinedOn.ToString("dd MMM yyyy")), ("Checkout", s.CheckoutOn.ToString("dd MMM yyyy"))],
            [("Entry", false), ("Details", false), ("Charges", true), ("Credits", true)], lines.Select(l => new[] { l.Group switch { "Owed" => "Unpaid", "Deposit" => "Deposit", "Credit" => "Credit", _ => "Charge" }, l.Label, l.Group is "Owed" or "Charge" ? Pdf.Number(l.Amount) : "", l.Group is "Owed" or "Charge" ? "" : Pdf.Number(l.Amount) }).ToList(),
            [["", "Total", Pdf.Number(s.Charges), Pdf.Number(s.Credits + s.DepositHeld)], s.Payable > 0 ? ["", "To be paid by the resident", Pdf.Amount(s.Payable), ""] : ["", "To be returned to the resident", "", Pdf.Amount(s.Refundable)]], "Amounts are in INR.", brand);
        return s.Status == "Completed" ? await documents.Stored("settlement", s.Id, $"NestStay-settlement-{s.Id}", Render, cancellationToken) : (Render(), $"NestStay-settlement-{s.Id}-{s.Status.ToLowerInvariant()}.pdf");
    }
}

public sealed class SettlementRow
{
    public int Id { get; init; }
    public int ResidentId { get; init; }
    public string Resident { get; init; } = "";
    public string Property { get; init; } = "";
    public string Room { get; init; } = "";
    public DateOnly CheckoutOn { get; init; }
    public string Status { get; init; } = "";
    public decimal Charges { get; init; }
    public decimal DepositHeld { get; init; }
    public decimal Payable { get; init; }
    public decimal Refundable { get; init; }
}
public sealed record SettlementCharge(string Description, decimal Amount);
public sealed record SettlementInput(int ResidentId, DateOnly CheckoutOn, List<SettlementCharge>? Damages = null, List<SettlementCharge>? Charges = null, decimal? NoticeCharge = null, bool AllowOutstanding = false, [MaxLength(500)] string? Note = null);
public sealed record SettlementApproval(decimal Payable, decimal Refundable);
public sealed record SettlementPayment(decimal Amount, [Required, MaxLength(20)] string Method, DateOnly ReceivedOn, [MaxLength(200)] string? Reference);
public sealed record SettlementCompletion(SettlementPayment? Payment = null);
