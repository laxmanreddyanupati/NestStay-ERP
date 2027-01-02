using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Bookings;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

// What is on the shelves of each property. Stock is never typed over: every change is a movement, and the oldest stock is used first.
// Each change runs under the workspace lock, so two people can never use the same bag of rice.
public sealed class StockService(NestStayDbContext db, ITenantContext tenant, CostService costs, AuditScope audit)
{
    public static readonly string[] Categories = ["Food", "Housekeeping", "Maintenance", "Other"];
    public const int ExpiryDays = 7;
    int? User => tenant.UserId == 0 ? null : tenant.UserId;
    static bool Amount(decimal q) => q > 0 && q <= 1_000_000 && decimal.Round(q, 3) == q;
    static string Show(decimal q) => q.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    // ---- Items ----

    public IQueryable<StockRow> Rows(ListQuery query, string? category)
    {
        var today = Clock.Today;
        var soon = today.AddDays(ExpiryDays);
        var rows = from l in db.StockLevels.AsNoTracking() join i in db.StockItems on l.ItemId equals i.Id where !i.IsArchived
                   select new StockRow
                   {
                       Id = l.Id, ItemId = i.Id, PropertyId = l.PropertyId, Name = i.Name, Category = i.Category, Unit = i.Unit, Minimum = l.Minimum, VendorId = l.VendorId, Property = db.Properties.Where(p => p.Id == l.PropertyId).Select(p => p.Name).FirstOrDefault(),
                       Quantity = db.StockBatches.Where(b => b.ItemId == i.Id && b.PropertyId == l.PropertyId).Sum(b => (decimal?)b.Left) ?? 0m, Value = db.StockBatches.Where(b => b.ItemId == i.Id && b.PropertyId == l.PropertyId).Sum(b => (decimal?)(b.Left * b.UnitCost)) ?? 0m,
                       ExpiresOn = db.StockBatches.Where(b => b.ItemId == i.Id && b.PropertyId == l.PropertyId && b.Left > 0).Min(b => b.ExpiresOn)
                   };
        if (query.PropertyId is { } property) rows = rows.Where(r => r.PropertyId == property);
        if (!string.IsNullOrEmpty(category)) rows = rows.Where(r => r.Category == category);
        if (query.Term is { } term) rows = rows.Where(r => r.Name.ToLower().Contains(term));
        rows = query.Status switch { "Low" => rows.Where(r => r.Quantity < r.Minimum || r.Quantity == 0), "Expiring" => rows.Where(r => r.ExpiresOn <= soon), "Expired" => rows.Where(r => r.ExpiresOn < today), _ => rows };
        return query.Sort switch { "quantity" => rows.By(r => r.Quantity, query.Descending).ThenBy(r => r.Id), "value" => rows.By(r => r.Value, query.Descending).ThenBy(r => r.Id), "expiresOn" => rows.By(r => r.ExpiresOn, query.Descending).ThenBy(r => r.Id), _ => rows.By(r => r.Name, query.Descending).ThenBy(r => r.Id) };
    }

    public async Task<List<StockRow>> Low(int? propertyId, CancellationToken cancellationToken) => await Rows(new ListQuery { PropertyId = propertyId }, null).Where(r => r.Minimum > 0 && r.Quantity < r.Minimum).ToListAsync(cancellationToken);
    public async Task<List<StockRow>> Expiring(int? propertyId, CancellationToken cancellationToken) => await Rows(new ListQuery { PropertyId = propertyId, Status = "Expiring", Sort = "expiresOn" }, null).ToListAsync(cancellationToken);

    // How many of each, for the alerts: one query, without the names and the money.
    public async Task<(int Low, int Expiring)> Counts(int? propertyId)
    {
        var soon = Clock.Today.AddDays(ExpiryDays);
        var rows = await Rows(new ListQuery { PropertyId = propertyId }, null).Where(r => r.Minimum > 0 && r.Quantity < r.Minimum || r.ExpiresOn <= soon).Select(r => new { r.Minimum, r.Quantity, r.ExpiresOn }).ToListAsync();
        return (rows.Count(r => r.Minimum > 0 && r.Quantity < r.Minimum), rows.Count(r => r.ExpiresOn <= soon));
    }

    async Task<StockItem> Item(int id) => await db.StockItems.SingleOrDefaultAsync(i => i.Id == id && !i.IsArchived) ?? throw ApiException.NotFound("Stock item not found.");
    async Task At(int propertyId)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived)) throw ApiException.Invalid("Choose an assigned active property.");
        await db.RequireModule(tenant, propertyId, "inventory");
    }
    async Task<StockLevel> Level(int propertyId, int itemId)
    {
        var level = await db.StockLevels.IgnoreQueryFilters().SingleOrDefaultAsync(l => l.TenantId == tenant.TenantId && l.PropertyId == propertyId && l.ItemId == itemId);
        if (level == null) { db.StockLevels.Add(level = new StockLevel { PropertyId = propertyId, ItemId = itemId }); await db.SaveChangesAsync(); }
        return level;
    }

    public async Task<object> Save(StockItemRequest input, int? id)
    {
        await At(input.PropertyId);
        if (!Categories.Contains(input.Category)) throw ApiException.Invalid("Choose Food, Housekeeping, Maintenance or Other.");
        if (input.Minimum < 0 || input.Minimum > 1_000_000) throw ApiException.Invalid("Check the minimum quantity.");
        var name = input.Name.Trim();
        StockItem item;
        if (id is { } existing)
        {
            item = await Item(existing);
            if (item.Unit != input.Unit.Trim() && await db.StockMovements.IgnoreQueryFilters().AnyAsync(m => m.TenantId == tenant.TenantId && m.ItemId == existing)) throw ApiException.Conflict("The unit cannot change once stock has been recorded in it.");
            if (await db.StockItems.AnyAsync(i => i.Id != existing && i.Name.ToLower() == name.ToLower())) throw ApiException.Conflict("Another item has this name.");
        }
        // The same item can be kept at several properties.
        else item = await db.StockItems.SingleOrDefaultAsync(i => i.Name.ToLower() == name.ToLower()) ?? db.StockItems.Add(new StockItem()).Entity;
        if (id == null && item.Id != 0 && item.Unit != input.Unit.Trim()) throw ApiException.Conflict($"{item.Name} is already counted in {item.Unit}.");
        (item.Name, item.Category, item.Unit, item.IsArchived) = (name, input.Category, input.Unit.Trim(), false);
        await db.SaveChangesAsync();
        var fresh = !await db.StockLevels.IgnoreQueryFilters().AnyAsync(l => l.TenantId == tenant.TenantId && l.PropertyId == input.PropertyId && l.ItemId == item.Id);
        var level = await Level(input.PropertyId, item.Id);
        (level.Minimum, level.VendorId) = (input.Minimum, input.VendorId);
        if (input.Opening is { } opening and > 0)
        {
            if (!fresh) throw ApiException.Conflict("This item already has stock here. Record a purchase or a count instead.");
            if (!Access.Management.Split(',').Contains(tenant.Role)) throw ApiException.Forbidden("Only a manager can enter opening stock.");
            if (!Amount(opening) || !Money.Valid(input.OpeningCost)) throw ApiException.Invalid("Check the opening quantity and cost.");
            Add(input.PropertyId, item.Id, "Opening", opening, input.OpeningCost, input.ExpiresOn, Clock.Today, note: "Opening stock");
        }
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (item.Id, item.Name);
        return new { item.Id };
    }

    // ---- Movements ----

    void Add(int property, int item, string kind, decimal quantity, decimal unitCost, DateOnly? expires, DateOnly on, string note = "", int? vendor = null, string? key = null)
    {
        db.StockBatches.Add(new StockBatch { PropertyId = property, ItemId = item, Left = quantity, UnitCost = unitCost, ExpiresOn = expires, ReceivedOn = on });
        db.StockMovements.Add(new StockMovement { PropertyId = property, ItemId = item, Kind = kind, Quantity = quantity, Value = decimal.Round(quantity * unitCost, 2, MidpointRounding.AwayFromZero), ExpiresOn = expires, OccurredOn = on, Note = note, VendorId = vendor, DedupeKey = key, UserId = User });
    }

    // Takes stock off the shelf, what expires first going first. The caller has already checked that this person may act at the property.
    async Task<List<(decimal Quantity, decimal UnitCost, DateOnly? Expires)>> Take(int property, StockItem item, decimal quantity, string kind, string note, DateOnly on, string purpose = "", int? source = null, string? key = null)
    {
        if (!Amount(quantity)) throw ApiException.Invalid($"Enter a quantity of {item.Name} above zero, with up to three decimal places.");
        var today = Clock.Today;
        var batches = await db.StockBatches.IgnoreQueryFilters().Where(b => b.TenantId == tenant.TenantId && b.PropertyId == property && b.ItemId == item.Id && b.Left > 0).OrderBy(b => b.ExpiresOn == null).ThenBy(b => b.ExpiresOn).ThenBy(b => b.Id).ToListAsync();
        // Expired stock can be thrown away, but not used or sent to another property.
        if (kind is "Used" or "Transfer out") batches = batches.Where(b => b.ExpiresOn == null || b.ExpiresOn >= today).ToList();
        if (kind == "Expired") batches = batches.Where(b => b.ExpiresOn < today).ToList();
        var there = batches.Sum(b => b.Left);
        if (there < quantity) throw ApiException.Conflict($"Only {Show(there)} {item.Unit} of {item.Name} {(kind == "Expired" ? "has expired" : "is in stock")}.");
        var (left, taken) = (quantity, new List<(decimal, decimal, DateOnly?)>());
        foreach (var b in batches)
        {
            if (left == 0) break;
            var part = Math.Min(left, b.Left);
            b.Left -= part;
            left -= part;
            taken.Add((part, b.UnitCost, b.ExpiresOn));
        }
        db.StockMovements.Add(new StockMovement { PropertyId = property, ItemId = item.Id, Kind = kind, Quantity = -quantity, Value = -decimal.Round(taken.Sum(t => t.Item1 * t.Item2), 2, MidpointRounding.AwayFromZero), OccurredOn = on, Note = note, Purpose = purpose, SourceId = source, DedupeKey = key, UserId = User });
        await db.SaveChangesAsync();
        return taken;
    }

    static DateOnly Day(DateOnly? on) => on is { } d ? d <= Clock.Today && d >= Clock.Today.AddDays(-60) ? d : throw ApiException.Invalid("Choose a date within the last 60 days.") : Clock.Today;
    Task<bool> Done(string key) => db.StockMovements.IgnoreQueryFilters().AnyAsync(m => m.TenantId == tenant.TenantId && m.DedupeKey == key);

    // Bought now: an expense. Bought on credit: a bill the vendor is owed. Either way the money is recorded once.
    public async Task<object> Buy(StockPurchase input, string? header)
    {
        await At(input.PropertyId);
        var item = await Item(input.ItemId);
        var key = header == null ? null : $"buy:{Tokens.Hash(header)[..40]}";
        if (key != null && await Done(key)) return new { item.Id, repeated = true };
        if (!Amount(input.Quantity) || input.Amount < 0 || !Money.Valid(input.Amount)) throw ApiException.Invalid("Enter the quantity and what it cost.");
        if (input.Payment is not ("Paid" or "Credit" or "Free")) throw ApiException.Invalid("Choose paid, on credit, or free.");
        if (input.Payment != "Free" && input.Amount <= 0) throw ApiException.Invalid("Enter what it cost.");
        var on = Day(input.Date);
        if (input.ExpiresOn < on) throw ApiException.Invalid("This stock has already expired.");
        var vendor = input.VendorId is { } v ? await db.Records.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.Id == v && r.TenantId == tenant.TenantId && r.Module == "vendors" && r.Status == "Active") ?? throw ApiException.Invalid("Choose an active vendor.") : null;
        await Level(input.PropertyId, item.Id);
        Add(input.PropertyId, item.Id, "Purchase", input.Quantity, decimal.Round(input.Amount / input.Quantity, 8), input.ExpiresOn, on, RentRun.Short(input.Note?.Trim() ?? "", 300), vendor?.Id, key);
        await db.SaveChangesAsync();
        var movement = await db.StockMovements.Where(m => m.ItemId == item.Id && m.UserId == User).MaxAsync(m => m.Id);
        var category = item.Category == "Food" ? "Food purchases" : $"{item.Category} supplies";
        var text = $"{item.Name}, {Show(input.Quantity)} {item.Unit}";
        CostService.Posted? expense = null;
        if (input.Payment == "Paid") expense = await costs.Post("purchase", movement, $"purchase:{movement}", input.PropertyId, category, new(text, input.Amount, input.Method, vendor == null ? null : VendorService.Name(vendor.DataJson), on), input.BillNumber?.Trim() ?? "");
        if (input.Payment == "Credit")
        {
            if (vendor == null) throw ApiException.Invalid("Choose the vendor you owe.");
            if (string.IsNullOrWhiteSpace(input.BillNumber)) throw ApiException.Invalid("Enter the bill number.");
            await VendorService.AddBill(db, tenant, new VendorBill { PropertyId = input.PropertyId, VendorId = vendor.Id, VendorName = VendorService.Name(vendor.DataJson), Number = input.BillNumber.Trim(), Category = category, Description = text, BilledOn = on, Amount = input.Amount, UserId = User });
        }
        (audit.EntityId, audit.Details) = (item.Id, $"{text}, INR {input.Amount:0.00}, {input.Payment.ToLowerInvariant()}");
        return new { item.Id, expense };
    }

    public async Task Use(int property, StockUse input, string purpose, int? source, string? key, DateOnly? on = null)
    {
        var lines = input.Items.GroupBy(i => i.ItemId).Select(g => new { Id = g.Key, Quantity = g.Sum(i => i.Quantity) }).ToList();
        if (lines.Count is 0 or > 50) throw ApiException.Invalid("Choose what was used.");
        foreach (var line in lines)
        {
            var own = key == null ? null : $"{key}:{line.Id}";
            if (own != null && await Done(own)) continue;
            await Take(property, await Item(line.Id), line.Quantity, "Used", RentRun.Short(input.Note?.Trim() ?? "", 300), Day(on ?? input.Date), purpose, source, own);
        }
        audit.Details = $"{lines.Count} item{(lines.Count == 1 ? "" : "s")}";
    }
    public async Task<object> UseHere(int propertyId, StockUse input, string? header)
    {
        await At(propertyId);
        await Use(propertyId, input, "", null, header == null ? null : $"use:{Tokens.Hash(header)[..40]}");
        return new { used = input.Items.Length };
    }
    public async Task<object> Used(string purpose, int source) => await (from m in db.StockMovements.IgnoreQueryFilters() join i in db.StockItems on m.ItemId equals i.Id where m.TenantId == tenant.TenantId && m.Purpose == purpose && m.SourceId == source orderby m.Id select new { m.Id, i.Name, i.Unit, Quantity = -m.Quantity, Value = -m.Value, m.OccurredOn }).ToListAsync();

    public async Task<object> WriteOff(StockLoss input)
    {
        await At(input.PropertyId);
        if (input.Kind is not ("Damaged" or "Expired")) throw ApiException.Invalid("Choose damaged or expired.");
        var item = await Item(input.ItemId);
        await Take(input.PropertyId, item, input.Quantity, input.Kind, input.Note.Trim(), Clock.Today);
        (audit.EntityId, audit.Details) = (item.Id, $"{input.Kind}: {Show(input.Quantity)} {item.Unit} of {item.Name}");
        return new { item.Id };
    }

    // Somebody counted the shelf. The difference becomes a movement with a reason.
    public async Task<object> Count(StockCount input)
    {
        await At(input.PropertyId);
        var item = await Item(input.ItemId);
        if (input.Counted < 0 || input.Counted > 1_000_000 || decimal.Round(input.Counted, 3) != input.Counted) throw ApiException.Invalid("Enter the quantity that is there.");
        await Level(input.PropertyId, item.Id);
        var shelf = await db.StockBatches.Where(b => b.PropertyId == input.PropertyId && b.ItemId == item.Id && b.Left > 0).Select(b => new { b.Left, b.UnitCost }).ToListAsync();
        var difference = input.Counted - shelf.Sum(b => b.Left);
        if (difference > 0)
        {
            var cost = shelf.Count > 0 ? shelf.Sum(b => b.Left * b.UnitCost) / shelf.Sum(b => b.Left) : await db.StockBatches.Where(b => b.ItemId == item.Id).OrderByDescending(b => b.Id).Select(b => b.UnitCost).FirstOrDefaultAsync();
            Add(input.PropertyId, item.Id, "Adjustment", difference, decimal.Round(cost, 8), null, Clock.Today, input.Reason.Trim());
            await db.SaveChangesAsync();
        }
        else if (difference < 0) await Take(input.PropertyId, item, -difference, "Adjustment", input.Reason.Trim(), Clock.Today);
        (audit.EntityId, audit.Details) = (item.Id, $"{item.Name}: {(difference > 0 ? "+" : "")}{Show(difference)} {item.Unit}, {input.Reason.Trim()}");
        return new { item.Id, difference };
    }

    public async Task<object> Transfer(StockTransfer input, string? header)
    {
        if (input.FromPropertyId == input.ToPropertyId) throw ApiException.Invalid("Choose two different properties.");
        await At(input.FromPropertyId);
        await At(input.ToPropertyId);
        var item = await Item(input.ItemId);
        var key = header == null ? null : $"move:{Tokens.Hash(header)[..40]}";
        if (key != null && await Done(key)) return new { item.Id, repeated = true };
        var names = await db.Properties.Where(p => p.Id == input.FromPropertyId || p.Id == input.ToPropertyId).ToDictionaryAsync(p => p.Id, p => p.Name);
        var parts = await Take(input.FromPropertyId, item, input.Quantity, "Transfer out", $"To {names[input.ToPropertyId]}", Clock.Today, key: key);
        await Level(input.ToPropertyId, item.Id);
        // It keeps its cost and its expiry date.
        foreach (var (quantity, cost, expires) in parts) Add(input.ToPropertyId, item.Id, "Transfer in", quantity, cost, expires, Clock.Today, $"From {names[input.FromPropertyId]}");
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (item.Id, $"{Show(input.Quantity)} {item.Unit} of {item.Name} to {names[input.ToPropertyId]}");
        return new { item.Id };
    }

    public async Task Archive(int id)
    {
        var item = await Item(id);
        if (await db.StockBatches.AnyAsync(b => b.ItemId == id && b.Left > 0)) throw ApiException.Conflict("There is still stock of this item. Use it or write it off first.");
        if (await db.RecipeItems.AnyAsync(r => r.ItemId == id)) throw ApiException.Conflict("A recipe still uses this item.");
        item.IsArchived = true;
        audit.Details = item.Name;
        await db.SaveChangesAsync();
    }

    public IQueryable<MovementRow> Movements(ListQuery query, int? itemId, string? kind)
    {
        var rows = db.StockMovements.AsNoTracking();
        if (query.PropertyId is { } property) rows = rows.Where(m => m.PropertyId == property);
        if (itemId is { } item) rows = rows.Where(m => m.ItemId == item);
        if (!string.IsNullOrEmpty(kind)) rows = rows.Where(m => m.Kind == kind);
        if (query.From is { } from) rows = rows.Where(m => m.OccurredOn >= from);
        if (query.To is { } to) rows = rows.Where(m => m.OccurredOn <= to);
        if (query.Term is { } term) rows = rows.Where(m => m.Note.ToLower().Contains(term) || db.StockItems.Any(i => i.Id == m.ItemId && i.Name.ToLower().Contains(term)));
        return rows.OrderByDescending(m => m.Id).Select(m => new MovementRow
        {
            Id = m.Id, OccurredOn = m.OccurredOn, ItemId = m.ItemId, Item = db.StockItems.Where(i => i.Id == m.ItemId).Select(i => i.Name).First(), Unit = db.StockItems.Where(i => i.Id == m.ItemId).Select(i => i.Unit).First(), Property = db.Properties.Where(p => p.Id == m.PropertyId).Select(p => p.Name).FirstOrDefault(),
            Kind = m.Kind, Quantity = m.Quantity, Value = m.Value, Note = m.Note, Purpose = m.Purpose, By = db.Users.Where(u => u.Id == m.UserId && u.TenantId == m.TenantId).Select(u => u.Name).FirstOrDefault()
        });
    }

    // Every item, for pickers. Department staff need the names to record what they used.
    public async Task<object> Names(int? propertyId) => await db.StockItems.AsNoTracking().Where(i => !i.IsArchived).OrderBy(i => i.Name).Select(i => new { i.Id, i.Name, i.Unit, i.Category, left = db.StockBatches.Where(b => b.ItemId == i.Id && (propertyId == null || b.PropertyId == propertyId)).Sum(b => (decimal?)b.Left) ?? 0m }).ToListAsync();
}

public sealed class StockRow
{
    public int Id { get; init; }
    public int ItemId { get; init; }
    public int PropertyId { get; init; }
    public string? Property { get; init; }
    public string Name { get; init; } = "";
    public string Category { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal Minimum { get; init; }
    public decimal Value { get; init; }
    public DateOnly? ExpiresOn { get; init; }
    public int? VendorId { get; init; }
}
public sealed class MovementRow
{
    public int Id { get; init; }
    public DateOnly OccurredOn { get; init; }
    public int ItemId { get; init; }
    public string Item { get; init; } = "";
    public string Unit { get; init; } = "";
    public string? Property { get; init; }
    public string Kind { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal Value { get; init; }
    public string Note { get; init; } = "";
    public string Purpose { get; init; } = "";
    public string? By { get; init; }
}
public sealed record StockItemRequest(int PropertyId, [Required, MaxLength(120)] string Name, [Required] string Category, [Required, MaxLength(20)] string Unit, decimal Minimum = 0, int? VendorId = null, decimal? Opening = null, decimal OpeningCost = 0, DateOnly? ExpiresOn = null);
public sealed record StockPurchase(int PropertyId, int ItemId, decimal Quantity, decimal Amount, string Payment = "Paid", [MaxLength(20)] string? Method = null, DateOnly? ExpiresOn = null, int? VendorId = null, [MaxLength(60)] string? BillNumber = null, DateOnly? Date = null, [MaxLength(300)] string? Note = null);
public sealed record StockLine(int ItemId, decimal Quantity);
public sealed record StockUse([Required] StockLine[] Items, [MaxLength(300)] string? Note = null, DateOnly? Date = null);
public sealed record StockLoss(int PropertyId, int ItemId, decimal Quantity, [Required] string Kind, [Required, MaxLength(300)] string Note);
public sealed record StockCount(int PropertyId, int ItemId, decimal Counted, [Required, MaxLength(300)] string Reason);
public sealed record StockTransfer(int FromPropertyId, int ToPropertyId, int ItemId, decimal Quantity);
