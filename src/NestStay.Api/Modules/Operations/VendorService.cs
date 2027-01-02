using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

// The companies that do work for the property: what they agreed to, what they were asked to do, and what they are owed.
public sealed class VendorService(NestStayDbContext db, ITenantContext tenant, CostService costs, AuditScope audit)
{
    int? User => tenant.UserId == 0 ? null : tenant.UserId;
    public static string Name(string json) => RecordService.Read(json).GetValueOrDefault("name", "Vendor");

    // A vendor without a property works for all of them. Managers see those and the ones for their own properties.
    async Task<IQueryable<OperationalRecord>> Vendors()
    {
        var mine = await db.Properties.Select(p => p.Id).ToListAsync();
        var all = StaffPermissions.IsOwner(tenant.Role);
        return db.Records.IgnoreQueryFilters().Where(r => r.TenantId == tenant.TenantId && r.Module == "vendors" && (all || r.PropertyId == null || mine.Contains(r.PropertyId.Value) || db.VendorProperties.Any(v => v.TenantId == r.TenantId && v.VendorId == r.Id && mine.Contains(v.PropertyId))));
    }
    async Task<OperationalRecord> Find(int id) => await (await Vendors()).SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Vendor not found.");

    sealed record Owed(int VendorId, decimal Billed, decimal Paid);
    async Task<Dictionary<int, Owed>> Balances(List<int> vendors)
    {
        var billed = await db.VendorBills.Where(b => vendors.Contains(b.VendorId) && b.Status == "Approved").GroupBy(b => b.VendorId).Select(g => new { g.Key, Sum = g.Sum(b => b.Amount) }).ToDictionaryAsync(g => g.Key, g => g.Sum);
        var paid = await (from p in db.VendorPayments join b in db.VendorBills on p.BillId equals b.Id join r in db.Records on p.ExpenseId equals r.Id where vendors.Contains(b.VendorId) && r.Status == "Recorded" group p.Amount by b.VendorId into g select new { g.Key, Sum = g.Sum() }).ToDictionaryAsync(g => g.Key, g => g.Sum);
        return vendors.ToDictionary(v => v, v => new Owed(v, billed.GetValueOrDefault(v), paid.GetValueOrDefault(v)));
    }

    public async Task<object> List(ListQuery query, CancellationToken cancellationToken)
    {
        var source = (await Vendors()).AsNoTracking().Where(r => query.Status == null || query.Status == "" ? r.Status != "Archived" : r.Status == query.Status);
        if (query.PropertyId is { } property) source = source.Where(r => r.PropertyId == null || r.PropertyId == property || db.VendorProperties.Any(v => v.TenantId == r.TenantId && v.VendorId == r.Id && v.PropertyId == property));
        if (query.Term is { } term) source = source.Where(r => r.SearchText.Contains(term));
        query.Page ??= 1;
        var page = await source.OrderByDescending(r => r.Id).Select(r => new { r.Id, r.Status, r.DataJson }).ToPage(query, cancellationToken);
        var ids = page.Items.Select(r => r.Id).ToList();
        var owed = await Balances(ids);
        var orders = await db.WorkOrders.Where(w => ids.Contains(w.VendorId)).GroupBy(w => w.VendorId).Select(g => new { g.Key, Open = g.Count(w => w.Status == "Issued" || w.Status == "In progress"), Done = g.Count(w => w.Status == "Completed"), Rating = g.Average(w => (double?)w.Rating) }).ToDictionaryAsync(g => g.Key, cancellationToken);
        var ends = await db.VendorDetails.Where(d => ids.Contains(d.RecordId)).ToDictionaryAsync(d => d.RecordId, d => d.AgreementUntil, cancellationToken);
        return new Paged<object>(page.Page, page.PageSize, page.Total, page.Items.Select(r =>
        {
            var d = RecordService.Read(r.DataJson);
            var o = orders.GetValueOrDefault(r.Id);
            return (object)new { r.Id, r.Status, name = d.GetValueOrDefault("name"), category = d.GetValueOrDefault("category"), phone = d.GetValueOrDefault("phone"), openOrders = o?.Open ?? 0, completedOrders = o?.Done ?? 0, rating = o?.Rating is { } x ? Math.Round(x, 1) : (double?)null, agreementUntil = ends.GetValueOrDefault(r.Id), outstanding = owed[r.Id].Billed - owed[r.Id].Paid };
        }).ToList());
    }

    public async Task<object> Names(int? propertyId) => (await (await Vendors()).AsNoTracking().Where(r => r.Status == "Active" && (propertyId == null || r.PropertyId == null || r.PropertyId == propertyId || db.VendorProperties.Any(v => v.TenantId == r.TenantId && v.VendorId == r.Id && v.PropertyId == propertyId))).OrderBy(r => r.Id).Select(r => new { r.Id, r.DataJson }).ToListAsync())
        .Select(r => { var d = RecordService.Read(r.DataJson); return new { r.Id, name = d.GetValueOrDefault("name", ""), category = d.GetValueOrDefault("category", "") }; }).OrderBy(r => r.name);

    public async Task<object> Get(int id)
    {
        var record = await Find(id);
        var data = RecordService.Read(record.DataJson);
        var detail = await db.VendorDetails.AsNoTracking().SingleOrDefaultAsync(d => d.RecordId == id) ?? new VendorDetail();
        var owed = (await Balances([id]))[id];
        return new
        {
            record.Id, record.Status, record.PropertyId, name = data.GetValueOrDefault("name"), category = data.GetValueOrDefault("category"), phone = data.GetValueOrDefault("phone"), services = data.GetValueOrDefault("details"), detail.ContactPerson, detail.Email, detail.Address, detail.TaxNumber, detail.Terms, detail.AgreementFrom, detail.AgreementUntil,
            propertyIds = await db.VendorProperties.Where(v => v.VendorId == id).Select(v => v.PropertyId).ToListAsync(), billed = owed.Billed, paid = owed.Paid, outstanding = owed.Billed - owed.Paid,
            orders = await Orders(new ListQuery(), id).Take(20).ToListAsync(), bills = await Bills(new ListQuery(), id).Take(20).ToListAsync(),
            assets = await db.Assets.Where(a => a.AmcVendorId == id).Select(a => new { a.Id, a.Code, a.Name, a.AmcUntil }).ToListAsync()
        };
    }

    public async Task<object> Save(VendorRequest input, int? id)
    {
        var properties = (input.PropertyIds ?? []).Distinct().ToList();
        if (await db.Properties.CountAsync(p => properties.Contains(p.Id) && !p.IsArchived) != properties.Count) throw ApiException.Invalid("Choose assigned active properties.");
        if (properties.Count == 0 && !StaffPermissions.IsOwner(tenant.Role)) throw ApiException.Invalid("Choose the properties this vendor works for.");
        if (input.AgreementUntil < input.AgreementFrom) throw ApiException.Invalid("The agreement must end after it starts.");
        OperationalRecord record;
        if (id is { } existing)
        {
            record = await Find(existing);
            if (record.Status == "Archived") throw ApiException.Conflict("This vendor is archived.");
        }
        else db.Records.Add(record = new OperationalRecord { Module = "vendors", Status = "Active", RecordDate = Clock.Today });
        record.PropertyId = properties.Count == 1 ? properties[0] : null;
        record.DataJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = input.Name.Trim(), ["category"] = input.Category.Trim(), ["phone"] = input.Phone.Trim(), ["details"] = string.IsNullOrWhiteSpace(input.Services) ? input.Category.Trim() : input.Services.Trim() });
        await db.SaveChangesAsync();
        var detail = await db.VendorDetails.SingleOrDefaultAsync(d => d.RecordId == record.Id);
        if (detail == null) db.VendorDetails.Add(detail = new VendorDetail { RecordId = record.Id });
        (detail.ContactPerson, detail.Email, detail.Address, detail.TaxNumber, detail.Terms, detail.AgreementFrom, detail.AgreementUntil) = (input.ContactPerson?.Trim() ?? "", input.Email?.Trim() ?? "", input.Address?.Trim() ?? "", input.TaxNumber?.Trim() ?? "", input.Terms?.Trim() ?? "", input.AgreementFrom, input.AgreementUntil);
        var current = await db.VendorProperties.Where(v => v.VendorId == record.Id).ToListAsync();
        // A manager changes only the properties they can see.
        var seen = await db.Properties.Select(p => p.Id).ToListAsync();
        if (current.Any(c => !seen.Contains(c.PropertyId))) record.PropertyId = null;
        db.VendorProperties.RemoveRange(current.Where(v => seen.Contains(v.PropertyId) && !properties.Contains(v.PropertyId)));
        db.VendorProperties.AddRange(properties.Except(current.Select(v => v.PropertyId)).Select(p => new VendorProperty { VendorId = record.Id, PropertyId = p }));
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (record.Id, input.Name.Trim());
        return new { record.Id };
    }

    // ---- Work orders ----

    public IQueryable<OrderRow> Orders(ListQuery query, int? vendorId = null)
    {
        var rows = db.WorkOrders.AsNoTracking();
        if (vendorId is { } vendor) rows = rows.Where(w => w.VendorId == vendor);
        if (query.PropertyId is { } property) rows = rows.Where(w => w.PropertyId == property);
        var today = Clock.Today;
        rows = query.Status switch { null or "" => rows, "Open" => rows.Where(w => w.Status == "Issued" || w.Status == "In progress"), "Overdue" => rows.Where(w => (w.Status == "Issued" || w.Status == "In progress") && w.DueOn < today), var status => rows.Where(w => w.Status == status) };
        if (query.Term is { } term) rows = rows.Where(w => w.Title.ToLower().Contains(term) || w.Category.ToLower().Contains(term));
        return rows.OrderByDescending(w => w.Id).Select(w => new OrderRow
        {
            Id = w.Id, VendorId = w.VendorId, Vendor = w.VendorName, PropertyId = w.PropertyId, Property = db.Properties.Where(p => p.Id == w.PropertyId).Select(p => p.Name).FirstOrDefault(), Title = w.Title, Details = w.Details, Category = w.Category, RecordId = w.RecordId,
            AssetId = w.AssetId, EstimatedCost = w.EstimatedCost, IssuedOn = w.IssuedOn, DueOn = w.DueOn, Status = w.Status, CompletedOn = w.CompletedOn, CompletionNote = w.CompletionNote, Rating = w.Rating, RatingNote = w.RatingNote, Billed = db.VendorBills.Where(b => b.WorkOrderId == w.Id && b.Status != "Rejected").Sum(b => (decimal?)b.Amount) ?? 0m
        });
    }
    public static object View(OrderRow w) => new { w.Id, w.VendorId, w.Vendor, w.PropertyId, w.Property, w.Title, w.Details, w.Category, w.RecordId, w.AssetId, w.EstimatedCost, w.IssuedOn, w.DueOn, w.Status, w.CompletedOn, w.CompletionNote, w.Rating, w.RatingNote, w.Billed };
    public async Task<object> OrderPage(ListQuery query, int? vendorId, CancellationToken cancellationToken) { query.Page ??= 1; var p = await Orders(query, vendorId).ToPage(query, cancellationToken); return new Paged<object>(p.Page, p.PageSize, p.Total, p.Items.Select(View).ToList()); }
    async Task<WorkOrder> Order(int id) => await db.WorkOrders.SingleOrDefaultAsync(w => w.Id == id) ?? throw ApiException.NotFound("Work order not found.");

    public async Task<object> Issue(WorkOrderRequest input)
    {
        var vendor = await Find(input.VendorId);
        if (vendor.Status != "Active") throw ApiException.Conflict("This vendor is not active.");
        if (!await db.Properties.AnyAsync(p => p.Id == input.PropertyId && !p.IsArchived)) throw ApiException.Invalid("Choose an assigned active property.");
        if (!Money.Valid(input.EstimatedCost)) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (input.DueOn < Clock.Today) throw ApiException.Invalid("Choose today or a later day.");
        if (input.RecordId is { } record && !await db.Records.AnyAsync(r => r.Id == record && r.PropertyId == input.PropertyId && WorkService.All.Contains(r.Module))) throw ApiException.Invalid("Choose a request of this property.");
        if (input.AssetId is { } asset && !await db.Assets.AnyAsync(a => a.Id == asset && a.PropertyId == input.PropertyId)) throw ApiException.Invalid("Choose an asset of this property.");
        var order = new WorkOrder { VendorId = input.VendorId, VendorName = Name(vendor.DataJson), PropertyId = input.PropertyId, Title = input.Title.Trim(), Details = input.Details?.Trim() ?? "", Category = input.Category?.Trim() ?? RecordService.Read(vendor.DataJson).GetValueOrDefault("category", ""), RecordId = input.RecordId, AssetId = input.AssetId, EstimatedCost = input.EstimatedCost, IssuedOn = Clock.Today, DueOn = input.DueOn, UserId = User };
        db.WorkOrders.Add(order);
        if (input.RecordId is { } linked && await db.WorkItems.SingleOrDefaultAsync(w => w.RecordId == linked) is { } item) item.VendorId = input.VendorId;
        if (input.RecordId is { } ticket && await db.Records.AnyAsync(r => r.Id == ticket && r.Module == "complaints")) db.MaintenanceEvents.Add(new MaintenanceEvent { RecordId = ticket, Kind = "Work order", Note = Name(vendor.DataJson), UserId = User, IsInternal = true });
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (order.Id, $"{order.Title}, {Name(vendor.DataJson)}");
        return new { order.Id };
    }

    public async Task<object> Progress(int id, WorkOrderProgress input)
    {
        var order = await Order(id);
        string[] next = order.Status switch { "Issued" => ["In progress", "Completed", "Cancelled"], "In progress" => ["Completed", "Cancelled"], _ => [] };
        if (!next.Contains(input.Status)) throw ApiException.Conflict(next.Length == 0 ? $"This work order is {order.Status.ToLowerInvariant()}." : $"Choose one of: {string.Join(", ", next)}.");
        if (input.Status == "Cancelled" && await db.VendorBills.AnyAsync(b => b.WorkOrderId == id && b.Status != "Rejected")) throw ApiException.Conflict("This work has been billed. Reject the bill first.");
        order.Status = input.Status;
        order.CompletionNote = input.Note?.Trim() ?? order.CompletionNote;
        if (input.Status == "Completed")
        {
            order.CompletedOn = input.On is { } on && on <= Clock.Today && on >= order.IssuedOn ? on : input.On == null ? Clock.Today : throw ApiException.Invalid("The work cannot be finished before it was ordered or after today.");
            if (order.AssetId is { } asset) db.AssetEvents.Add(new AssetEvent { AssetId = asset, Kind = "Repair", Note = RentRun.Short($"{order.Title}, work order #{order.Id}", 500), RecordId = order.RecordId, UserId = User });
        }
        audit.Details = input.Status;
        await db.SaveChangesAsync();
        return View(await Orders(new ListQuery()).SingleAsync(w => w.Id == id));
    }

    public async Task Rate(int id, ServiceRating input)
    {
        var order = await Order(id);
        if (order.Status != "Completed") throw ApiException.Conflict("Rate the work once it is completed.");
        (order.Rating, order.RatingNote) = (input.Stars, input.Comment?.Trim() ?? "");
        audit.Details = $"{input.Stars} of 5";
        await db.SaveChangesAsync();
    }

    // ---- Bills ----

    public IQueryable<BillRow> Bills(ListQuery query, int? vendorId = null)
    {
        var rows = db.VendorBills.AsNoTracking().Select(b => new BillRow
        {
            Id = b.Id, VendorId = b.VendorId, Vendor = b.VendorName, PropertyId = b.PropertyId, Property = db.Properties.Where(p => p.Id == b.PropertyId).Select(p => p.Name).FirstOrDefault(), WorkOrderId = b.WorkOrderId, Number = b.Number, Category = b.Category,
            Description = b.Description, BilledOn = b.BilledOn, Amount = b.Amount, Status = b.Status, Paid = db.VendorPayments.Where(p => p.BillId == b.Id && db.Records.Any(r => r.Id == p.ExpenseId && r.Status == "Recorded")).Sum(p => (decimal?)p.Amount) ?? 0m,
            Waiting = db.VendorPayments.Where(p => p.BillId == b.Id && db.Records.Any(r => r.Id == p.ExpenseId && r.Status == "Awaiting approval")).Sum(p => (decimal?)p.Amount) ?? 0m
        });
        if (vendorId is { } vendor) rows = rows.Where(b => b.VendorId == vendor);
        if (query.PropertyId is { } property) rows = rows.Where(b => b.PropertyId == property);
        rows = query.Status switch { null or "" => rows, "Unpaid" => rows.Where(b => b.Status == "Approved" && b.Paid < b.Amount), var status => rows.Where(b => b.Status == status) };
        if (query.Term is { } term) rows = rows.Where(b => b.Number.ToLower().Contains(term) || b.Description.ToLower().Contains(term));
        return rows.OrderByDescending(b => b.Id);
    }
    public static object View(BillRow b) => new { b.Id, b.VendorId, b.Vendor, b.PropertyId, b.Property, b.WorkOrderId, b.Number, b.Category, b.Description, b.BilledOn, b.Amount, b.Status, b.Paid, b.Waiting, balance = b.Status == "Approved" ? b.Amount - b.Paid : 0 };
    public async Task<object> BillPage(ListQuery query, int? vendorId, CancellationToken cancellationToken) { query.Page ??= 1; var p = await Bills(query, vendorId).ToPage(query, cancellationToken); return new Paged<object>(p.Page, p.PageSize, p.Total, p.Items.Select(View).ToList()); }

    // A manager's own entry needs no second look: the owner's limit still applies when it is paid.
    public static async Task AddBill(NestStayDbContext db, ITenantContext tenant, VendorBill bill)
    {
        if (await db.VendorBills.IgnoreQueryFilters().AnyAsync(b => b.TenantId == tenant.TenantId && b.VendorId == bill.VendorId && b.Number == bill.Number)) throw ApiException.Conflict($"Bill {bill.Number} from this vendor is already recorded.");
        if (Access.Management.Split(',').Contains(tenant.Role)) (bill.Status, bill.DecidedByUserId, bill.DecidedAt) = ("Approved", tenant.UserId, DateTimeOffset.UtcNow);
        db.VendorBills.Add(bill);
        await db.SaveChangesAsync();
    }

    public async Task<object> Bill(VendorBillRequest input)
    {
        var vendor = await Find(input.VendorId);
        if (!Money.Valid(input.Amount) || input.Amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (input.BilledOn > Clock.Today || input.BilledOn < Clock.Today.AddYears(-2)) throw ApiException.Invalid("Check the date of the bill.");
        if (!await db.Properties.AnyAsync(p => p.Id == input.PropertyId && !p.IsArchived)) throw ApiException.Invalid("Choose an assigned active property.");
        var order = input.WorkOrderId is { } work ? await Order(work) : null;
        if (order != null && (order.VendorId != vendor.Id || order.PropertyId != input.PropertyId)) throw ApiException.Invalid("This work order belongs to another vendor or property.");
        if (order?.Status == "Cancelled") throw ApiException.Conflict("This work order was cancelled.");
        var bill = new VendorBill { VendorId = vendor.Id, VendorName = Name(vendor.DataJson), PropertyId = input.PropertyId, WorkOrderId = order?.Id, Number = input.Number.Trim(), Category = input.Category?.Trim() is { Length: > 0 } c ? c : "Maintenance", Description = input.Description?.Trim() is { Length: > 0 } d ? d : order?.Title ?? "Vendor bill", BilledOn = input.BilledOn, Amount = input.Amount, UserId = User };
        await AddBill(db, tenant, bill);
        (audit.EntityId, audit.Details) = (bill.Id, $"{Name(vendor.DataJson)}, {bill.Number}, INR {bill.Amount:0.00}");
        return new { bill.Id, bill.Status };
    }

    public async Task Decide(int id, bool approve)
    {
        var bill = await db.VendorBills.SingleOrDefaultAsync(b => b.Id == id) ?? throw ApiException.NotFound("Bill not found.");
        if (await db.VendorPayments.AnyAsync(p => p.BillId == id && db.Records.Any(r => r.Id == p.ExpenseId && r.Status != "Cancelled"))) throw ApiException.Conflict("This bill has been paid in part or in full.");
        if (bill.Status == (approve ? "Approved" : "Rejected")) throw ApiException.Conflict($"This bill is already {bill.Status.ToLowerInvariant()}.");
        (bill.Status, bill.DecidedByUserId, bill.DecidedAt) = (approve ? "Approved" : "Rejected", tenant.UserId, DateTimeOffset.UtcNow);
        audit.Details = bill.Status;
        await db.SaveChangesAsync();
    }

    public async Task<object> Pay(int id, VendorPaymentRequest input, string? header)
    {
        var bill = await db.VendorBills.SingleOrDefaultAsync(b => b.Id == id) ?? throw ApiException.NotFound("Bill not found.");
        if (bill.Status != "Approved") throw ApiException.Conflict("Approve this bill before paying it.");
        var key = CostService.Key("vendorbill", id, header);
        // A repeated request returns what the first one did.
        if (key != null && await db.BookEntries.AnyAsync(b => b.RecurrenceKey == key)) return View(await Bills(new ListQuery()).SingleAsync(b => b.Id == id));
        // Payments that wait for the owner are set aside too, so the bill can never be paid twice.
        var taken = await db.VendorPayments.Where(p => p.BillId == id && db.Records.Any(r => r.Id == p.ExpenseId && r.Status != "Cancelled")).SumAsync(p => (decimal?)p.Amount) ?? 0m;
        if (!Money.Valid(input.Amount) || input.Amount <= 0 || input.Amount > bill.Amount - taken) throw ApiException.Invalid($"INR {bill.Amount - taken:0.00} is left to pay on this bill.");
        if (!ReceiptService.Methods.Contains(input.Method)) throw ApiException.Invalid("Choose UPI, Cash, Bank transfer or Card.");
        var on = input.PaidOn ?? Clock.Today;
        var expense = await costs.Post("vendorbill", id, key, bill.PropertyId, bill.Category, new($"{bill.Description}, bill {bill.Number}", input.Amount, input.Method, bill.VendorName, on), input.Reference?.Trim() ?? "");
        db.VendorPayments.Add(new VendorPayment { BillId = id, Amount = input.Amount, Method = input.Method, Reference = input.Reference?.Trim() ?? "", PaidOn = on, ExpenseId = expense.Id, UserId = User });
        await db.SaveChangesAsync();
        audit.EntityId = id;
        return View(await Bills(new ListQuery()).SingleAsync(b => b.Id == id));
    }
}

public sealed class OrderRow
{
    public int Id { get; init; }
    public int VendorId { get; init; }
    public string Vendor { get; init; } = "";
    public int PropertyId { get; init; }
    public string? Property { get; init; }
    public string Title { get; init; } = "";
    public string Details { get; init; } = "";
    public string Category { get; init; } = "";
    public int? RecordId { get; init; }
    public int? AssetId { get; init; }
    public decimal EstimatedCost { get; init; }
    public DateOnly IssuedOn { get; init; }
    public DateOnly? DueOn { get; init; }
    public string Status { get; init; } = "";
    public DateOnly? CompletedOn { get; init; }
    public string CompletionNote { get; init; } = "";
    public int? Rating { get; init; }
    public string RatingNote { get; init; } = "";
    public decimal Billed { get; init; }
}
public sealed class BillRow
{
    public int Id { get; init; }
    public int VendorId { get; init; }
    public string Vendor { get; init; } = "";
    public int PropertyId { get; init; }
    public string? Property { get; init; }
    public int? WorkOrderId { get; init; }
    public string Number { get; init; } = "";
    public string Category { get; init; } = "";
    public string Description { get; init; } = "";
    public DateOnly BilledOn { get; init; }
    public decimal Amount { get; init; }
    public string Status { get; init; } = "";
    public decimal Paid { get; init; }
    public decimal Waiting { get; init; }
}
public sealed record VendorRequest([Required, MaxLength(150)] string Name, [Required, MaxLength(100)] string Category, [Required, MaxLength(30)] string Phone, [MaxLength(500)] string? Services = null, [MaxLength(150)] string? ContactPerson = null, [EmailAddress, MaxLength(256)] string? Email = null, [MaxLength(300)] string? Address = null,
    [MaxLength(30)] string? TaxNumber = null, [MaxLength(1000)] string? Terms = null, DateOnly? AgreementFrom = null, DateOnly? AgreementUntil = null, int[]? PropertyIds = null);
public sealed record WorkOrderRequest(int VendorId, int PropertyId, [Required, MaxLength(150)] string Title, [MaxLength(1000)] string? Details = null, [MaxLength(60)] string? Category = null, int? RecordId = null, int? AssetId = null, decimal EstimatedCost = 0, DateOnly? DueOn = null);
public sealed record WorkOrderProgress([Required] string Status, [MaxLength(500)] string? Note = null, DateOnly? On = null);
public sealed record VendorBillRequest(int VendorId, int PropertyId, [Required, MaxLength(60)] string Number, decimal Amount, DateOnly BilledOn, int? WorkOrderId = null, [MaxLength(60)] string? Category = null, [MaxLength(200)] string? Description = null);
public sealed record VendorPaymentRequest(decimal Amount, [Required, MaxLength(20)] string Method, DateOnly? PaidOn = null, [MaxLength(200)] string? Reference = null);
public sealed record Decision(bool Approve, [MaxLength(300)] string? Note = null);
