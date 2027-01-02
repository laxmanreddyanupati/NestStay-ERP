using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Bookings;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

// Menus are the "menu" records: one for each weekday, and one with a date for a day that is different.
// This works out who eats, what the kitchen needs, and what was really served.
public sealed class FoodService(NestStayDbContext db, ITenantContext tenant, RulesService rules, StockService stock, Notifier notify, IDataProtectionProvider protection, AuditScope audit)
{
    public static readonly string[] Diets = ["Veg", "Non-veg"];
    int? User => tenant.UserId == 0 ? null : tenant.UserId;
    static void Meal(string? meal) { if (!Meals.Names.Contains(meal)) throw ApiException.Invalid("Choose breakfast, lunch, snacks or dinner."); }
    async Task At(int propertyId)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived)) throw ApiException.NotFound("Property not found.");
        await db.RequireModule(tenant, propertyId, "menu");
    }

    // ---- Menus ----

    public sealed record Menu(int? Id, string Meal, string Dishes, string NonVeg, string? Time);
    // A dated menu wins over the weekly one, and the property's own wins over the shared one.
    async Task<Dictionary<DateOnly, List<Menu>>> MenusFor(int propertyId, DateOnly from, int days)
    {
        var all = (await db.Records.AsNoTracking().Where(r => r.Module == "menu" && r.Status == "Published" && (r.PropertyId == null || r.PropertyId == propertyId)).OrderBy(r => r.Id).ToListAsync()).Select(r => (r.Id, r.PropertyId, Data: RecordService.Read(r.DataJson))).ToList();
        return Enumerable.Range(0, days).Select(from.AddDays).ToDictionary(d => d, d =>
        {
            var (text, weekday) = (d.ToString("yyyy-MM-dd"), d.DayOfWeek.ToString());
            var chosen = all.Where(m => m.Data.TryGetValue("date", out var on) ? on == text : string.Equals(m.Data.GetValueOrDefault("day"), weekday, StringComparison.OrdinalIgnoreCase)).OrderByDescending(m => m.Data.ContainsKey("date")).ThenByDescending(m => m.PropertyId != null).ThenByDescending(m => m.Id).Select(m => (m.Id, m.Data)).FirstOrDefault();
            return Meals.Names.Select(meal => new Menu(chosen.Data == null ? null : chosen.Id, meal, chosen.Data?.GetValueOrDefault(meal) ?? "", chosen.Data?.GetValueOrDefault(meal + "NonVeg") ?? "", chosen.Data?.GetValueOrDefault(meal + "Time"))).ToList();
        });
    }

    // ---- Who eats ----

    sealed record Diner(int ResidentId, string Name, string? Room, string Diet);
    // With meal plans, the residents who have one that covers the meal. Without, everybody who lives there.
    async Task<Dictionary<string, List<Diner>>> Diners(int propertyId, DateOnly date)
    {
        var residents = await db.Residents.AsNoTracking().Where(r => r.Status == "Active" && r.JoinedOn <= date && r.Room!.PropertyId == propertyId).OrderBy(r => r.Room!.Number).ThenBy(r => r.Name).Select(r => new { r.Id, r.Name, Room = r.Room!.Number }).ToListAsync();
        var plans = await db.MealPlans.AsNoTracking().Where(p => p.PropertyId == propertyId && p.IsActive).ToDictionaryAsync(p => p.Id, p => p.Meals.Split(','));
        var ids = residents.Select(r => r.Id).ToList();
        var subscriptions = await db.MealSubscriptions.AsNoTracking().Where(s => ids.Contains(s.ResidentId) && s.StartsOn <= date && (s.EndsOn == null || s.EndsOn >= date)).ToListAsync();
        return Meals.Names.ToDictionary(meal => meal, meal => residents.Select(r => (r, s: subscriptions.FirstOrDefault(s => s.ResidentId == r.Id && plans.GetValueOrDefault(s.PlanId)?.Contains(meal) == true))).Where(x => plans.Count == 0 || x.s != null).Select(x => new Diner(x.r.Id, x.r.Name, x.r.Room, x.s?.Diet ?? subscriptions.FirstOrDefault(s => s.ResidentId == x.r.Id)?.Diet ?? "Veg")).ToList());
    }

    public sealed record MealCount(string Meal, int Eligible, int Confirmed, int OptedOut, int Unanswered, int Guests, int Estimate, int NonVeg, string Basis, int Served);

    // Confirmed meals plus a share of the people who did not answer. The share is what really happened at earlier meals.
    // It is an estimate for cooking, not a promise of who will come.
    internal async Task<List<MealCount>> Counts(int propertyId, DateOnly date)
    {
        var diners = await Diners(propertyId, date);
        var choices = await db.MealChoices.AsNoTracking().Where(c => c.PropertyId == propertyId && c.Date == date).ToListAsync();
        var since = date.AddDays(-28);
        var past = await db.MealServices.AsNoTracking().Where(m => m.PropertyId == propertyId && m.Date >= since && m.Date < date && m.Eligible > 0).Select(m => new { m.Date, m.Meal, m.Eligible, Served = db.MealChoices.Count(c => c.PropertyId == propertyId && c.Date == m.Date && c.Meal == m.Meal && c.ServedAt != null) }).Where(m => m.Served > 0).ToListAsync();
        var own = (await rules.For(propertyId)).Meals;
        return Meals.Names.Select(meal =>
        {
            var people = diners[meal];
            var answers = choices.Where(c => c.Meal == meal).ToDictionary(c => c.ResidentId);
            bool Said(Diner d, string what) => answers.GetValueOrDefault(d.ResidentId)?.Answer == what;
            var coming = people.Where(d => Said(d, "In")).ToList();
            var silent = people.Where(d => !Said(d, "In") && !Said(d, "Out")).ToList();
            var guests = choices.Where(c => c.Meal == meal).Sum(c => c.Guests);
            var same = past.Where(p => p.Meal == meal).ToList();
            var weekday = same.Where(p => p.Date.DayOfWeek == date.DayOfWeek).ToList();
            var basis = weekday.Count >= 2 ? weekday : same;
            var share = basis.Count > 0 ? Math.Min(1m, (decimal)basis.Sum(p => p.Served) / basis.Sum(p => p.Eligible)) : own.AssumeEating ? 1m : 0m;
            string Diet(Diner d) => answers.GetValueOrDefault(d.ResidentId)?.Diet is { Length: > 0 } diet ? diet : d.Diet;
            var nonVeg = coming.Count(d => Diet(d) == "Non-veg") + (int)Math.Ceiling(silent.Count(d => Diet(d) == "Non-veg") * share);
            return new MealCount(meal, people.Count, coming.Count, people.Count(d => Said(d, "Out")), silent.Count, guests, coming.Count + guests + (int)Math.Ceiling(silent.Count * share), nonVeg,
                basis.Count > 0 ? $"{share * 100:0}% of residents came to the last {basis.Count} {(weekday.Count >= 2 ? $"{date.DayOfWeek} " : "")}meals" : own.AssumeEating ? "No past meals yet, so everyone who did not answer is counted" : "No past meals yet, so only confirmed meals are counted", choices.Count(c => c.Meal == meal && c.ServedAt != null));
        }).ToList();
    }

    // ---- The kitchen ----

    sealed record Need(int ItemId, string Name, string Unit, decimal Quantity);
    async Task<(List<Need> Needs, List<string> Missing)> Ingredients(Menu menu, int people, int nonVeg)
    {
        string[] Dishes(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var wanted = Dishes(menu.Dishes).Select(d => (Dish: d, Count: people)).Concat(Dishes(menu.NonVeg).Select(d => (Dish: d, Count: nonVeg))).ToList();
        var names = wanted.Select(w => w.Dish.ToLower()).ToList();
        var recipes = (await db.Recipes.AsNoTracking().Include(r => r.Items).Where(r => names.Contains(r.Dish.ToLower())).ToListAsync()).ToDictionary(r => r.Dish.ToLowerInvariant());
        var items = await db.StockItems.AsNoTracking().ToDictionaryAsync(i => i.Id);
        var needs = wanted.Where(w => recipes.ContainsKey(w.Dish.ToLowerInvariant())).SelectMany(w => recipes[w.Dish.ToLowerInvariant()].Items.Select(i => (i.ItemId, Quantity: i.Quantity * w.Count / recipes[w.Dish.ToLowerInvariant()].Servings)))
            .GroupBy(x => x.ItemId).Select(g => new Need(g.Key, items[g.Key].Name, items[g.Key].Unit, decimal.Round(g.Sum(x => x.Quantity), 3, MidpointRounding.AwayFromZero))).Where(n => n.Quantity > 0).OrderBy(n => n.Name).ToList();
        return (needs, wanted.Select(w => w.Dish).Where(d => !recipes.ContainsKey(d.ToLowerInvariant())).Distinct().ToList());
    }

    public async Task<object> Day(int propertyId, DateOnly date)
    {
        await At(propertyId);
        if (Math.Abs(date.DayNumber - Clock.Today.DayNumber) > 366) throw ApiException.Invalid("Choose a day within a year.");
        var menus = (await MenusFor(propertyId, date, 1))[date];
        var counts = await Counts(propertyId, date);
        var done = await db.MealServices.AsNoTracking().Where(m => m.PropertyId == propertyId && m.Date == date).ToDictionaryAsync(m => m.Meal);
        var shelf = await db.StockBatches.Where(b => b.PropertyId == propertyId && b.Left > 0 && (b.ExpiresOn == null || b.ExpiresOn >= Clock.Today)).GroupBy(b => b.ItemId).Select(g => new { g.Key, Left = g.Sum(b => b.Left) }).ToDictionaryAsync(g => g.Key, g => g.Left);
        var result = new List<object>();
        foreach (var count in counts)
        {
            var menu = menus.Single(m => m.Meal == count.Meal);
            var (needs, missing) = await Ingredients(menu, count.Estimate, count.NonVeg);
            var made = done.GetValueOrDefault(count.Meal);
            result.Add(new
            {
                count.Meal, menu.Dishes, menu.NonVeg, menu.Time, count.Eligible, count.Confirmed, count.OptedOut, count.Unanswered, count.Guests, count.Estimate, nonVegEstimate = count.NonVeg, count.Basis, count.Served,
                ingredients = needs.Select(n => new { n.ItemId, n.Name, n.Unit, n.Quantity, inStock = shelf.GetValueOrDefault(n.ItemId), shortage = Math.Max(0, n.Quantity - shelf.GetValueOrDefault(n.ItemId)) }), withoutRecipe = missing,
                prepared = made?.Prepared, ingredientCost = made?.IngredientCost, wastedKg = made?.WastedKg, wasteNote = made?.WasteNote
            });
        }
        return new { propertyId, date, note = "Estimated counts are for planning. They are not a record of who will come.", meals = result };
    }

    // The kitchen says how much it made. What the recipes need leaves the stock, once for each meal.
    public async Task<object> Cook(MealCooked input)
    {
        await At(input.PropertyId);
        Meal(input.Meal);
        if (input.Date > Clock.Today || input.Date < Clock.Today.AddDays(-7)) throw ApiException.Invalid("Record meals of the last 7 days.");
        if (input.Prepared is < 1 or > 10_000) throw ApiException.Invalid("Enter how many servings were made.");
        var count = (await Counts(input.PropertyId, input.Date)).Single(c => c.Meal == input.Meal);
        var row = await db.MealServices.SingleOrDefaultAsync(m => m.PropertyId == input.PropertyId && m.Date == input.Date && m.Meal == input.Meal);
        if (row == null) db.MealServices.Add(row = new MealService { PropertyId = input.PropertyId, Date = input.Date, Meal = input.Meal });
        (row.Prepared, row.Eligible, row.Expected, row.UserId) = (input.Prepared, count.Eligible, count.Estimate, User);
        await db.SaveChangesAsync();
        if (input.UseStock)
        {
            if (row.IngredientCost > 0) throw ApiException.Conflict("The ingredients for this meal were already taken from stock.");
            var menu = (await MenusFor(input.PropertyId, input.Date, 1))[input.Date].Single(m => m.Meal == input.Meal);
            var lines = input.Ingredients is { Length: > 0 } own ? own : (await Ingredients(menu, input.Prepared, count.Estimate == 0 ? 0 : (int)Math.Ceiling((decimal)input.Prepared * count.NonVeg / count.Estimate))).Needs.Select(n => new StockLine(n.ItemId, n.Quantity)).ToArray();
            if (lines.Length == 0) throw ApiException.Invalid("No recipe matches this menu. Enter the ingredients that were used, or add a recipe.");
            await stock.Use(input.PropertyId, new(lines, $"{input.Meal} for {input.Prepared}"), "kitchen", row.Id, $"cook:{row.Id}", input.Date);
            row.IngredientCost = -(await db.StockMovements.Where(m => m.Purpose == "kitchen" && m.SourceId == row.Id).SumAsync(m => (decimal?)m.Value) ?? 0m);
        }
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (row.Id, $"{input.Meal} on {input.Date:yyyy-MM-dd}: {input.Prepared} servings");
        return new { row.Prepared, row.IngredientCost };
    }

    public async Task Waste(MealWaste input)
    {
        await At(input.PropertyId);
        Meal(input.Meal);
        if (input.Kilograms is < 0 or > 10_000) throw ApiException.Invalid("Enter the weight in kilograms.");
        var row = await db.MealServices.SingleOrDefaultAsync(m => m.PropertyId == input.PropertyId && m.Date == input.Date && m.Meal == input.Meal) ?? throw ApiException.Conflict("Record what was cooked first.");
        (row.WastedKg, row.WasteNote) = (input.Kilograms, input.Note?.Trim() ?? "");
        (audit.EntityId, audit.Details) = (row.Id, $"{input.Kilograms:0.###} kg");
        await db.SaveChangesAsync();
    }

    // ---- Serving ----

    string PassFor(int residentId, DateOnly date) => WebEncoders.Base64UrlEncode(protection.CreateProtector("meal-pass").Protect(Encoding.UTF8.GetBytes($"{tenant.TenantId}|{residentId}|{date:yyyy-MM-dd}")));
    public object Pass(int residentId) => new { code = PassFor(residentId, Clock.Today), date = Clock.Today };

    public async Task<object> Scan(MealScan input)
    {
        string[] parts;
        try { parts = Encoding.UTF8.GetString(protection.CreateProtector("meal-pass").Unprotect(WebEncoders.Base64UrlDecode(input.Code.Trim()))).Split('|'); }
        catch (Exception error) when (error is CryptographicException or FormatException or ArgumentException) { throw ApiException.Invalid("This is not a meal code."); }
        if (parts.Length != 3 || parts[0] != tenant.TenantId.ToString()) throw ApiException.Invalid("This is not a meal code of this property.");
        if (parts[2] != Clock.Today.ToString("yyyy-MM-dd")) throw ApiException.Conflict("This code is for another day. Ask the resident to open it again.");
        return await Serve(input.PropertyId, new(int.Parse(parts[1]), Clock.Today, input.Meal));
    }

    public async Task<object> Serve(int propertyId, MealServed input)
    {
        await At(propertyId);
        Meal(input.Meal);
        if (input.Date > Clock.Today || input.Date < Clock.Today.AddDays(-7)) throw ApiException.Invalid("Record meals of the last 7 days.");
        var diner = (await Diners(propertyId, input.Date))[input.Meal].SingleOrDefault(d => d.ResidentId == input.ResidentId) ?? throw ApiException.NotFound("This resident has no plan for this meal here.");
        var choice = await db.MealChoices.SingleOrDefaultAsync(c => c.ResidentId == input.ResidentId && c.Date == input.Date && c.Meal == input.Meal);
        if (choice == null) db.MealChoices.Add(choice = new MealChoice { PropertyId = propertyId, ResidentId = input.ResidentId, Date = input.Date, Meal = input.Meal });
        if (!input.Undo && choice.ServedAt is { } at) throw ApiException.Conflict($"{diner.Name} was already served at {at.ToOffset(TimeSpan.FromMinutes(330)):HH:mm}.");
        (choice.ServedAt, choice.ServedByUserId) = input.Undo ? (null, (int?)null) : ((DateTimeOffset?)DateTimeOffset.UtcNow, User);
        await db.SaveChangesAsync();
        return new { diner.Name, diner.Room, diet = choice.Diet == "" ? diner.Diet : choice.Diet, choice.Guests, optedOut = choice.Answer == "Out", served = !input.Undo };
    }

    public async Task<object> Attendance(int propertyId, DateOnly date, string meal)
    {
        await At(propertyId);
        Meal(meal);
        var diners = (await Diners(propertyId, date))[meal];
        var choices = await db.MealChoices.AsNoTracking().Where(c => c.PropertyId == propertyId && c.Date == date && c.Meal == meal).ToDictionaryAsync(c => c.ResidentId);
        return diners.Select(d => { var c = choices.GetValueOrDefault(d.ResidentId); return new { d.ResidentId, d.Name, d.Room, diet = c?.Diet is { Length: > 0 } x ? x : d.Diet, answer = c?.Answer ?? "", guests = c?.Guests ?? 0, c?.ServedAt }; });
    }

    // ---- Residents ----

    public async Task<object> Week(Resident r)
    {
        var (property, today) = (r.Room!.PropertyId, Clock.Today);
        var own = (await rules.For(property)).Meals;
        var menus = await MenusFor(property, today, 7);
        var end = today.AddDays(6);
        var choices = await db.MealChoices.AsNoTracking().Where(c => c.ResidentId == r.Id && c.Date >= today && c.Date <= end).ToListAsync();
        var plans = await db.MealPlans.AsNoTracking().Where(p => p.PropertyId == property && p.IsActive).ToListAsync();
        var mine = await db.MealSubscriptions.AsNoTracking().Where(s => s.ResidentId == r.Id && (s.EndsOn == null || s.EndsOn >= today)).ToListAsync();
        var now = DateTimeOffset.UtcNow;
        return new
        {
            own.GuestPrice, own.AssumeEating, plan = mine.Select(s => plans.FirstOrDefault(p => p.Id == s.PlanId)).Where(p => p != null).Select(p => new { p!.Name, p.Meals, p.MonthlyPrice }).FirstOrDefault(),
            days = menus.Select(day => new
            {
                date = day.Key, meals = day.Value.Where(m => m.Dishes != "" || m.NonVeg != "").Select(m =>
                {
                    var c = choices.FirstOrDefault(x => x.Date == day.Key && x.Meal == m.Meal);
                    var deadline = Deadline(own, m.Meal, day.Key);
                    return new { m.Id, m.Meal, m.Dishes, m.NonVeg, m.Time, included = plans.Count == 0 || mine.Any(s => s.StartsOn <= day.Key && (s.EndsOn == null || s.EndsOn >= day.Key) && plans.Any(p => p.Id == s.PlanId && p.Meals.Split(',').Contains(m.Meal))), answer = c?.Answer ?? "", diet = c?.Diet ?? "", guests = c?.Guests ?? 0, deadline, open = now < deadline, served = c?.ServedAt != null };
                })
            })
        };
    }
    static DateTimeOffset Deadline(MealRules own, string meal, DateOnly date) { var d = own.For(meal); return LocalTime.At(date.AddDays(-d.DaysBefore), d.Time); }

    public async Task<object> Choose(Resident r, MealAnswer input)
    {
        Meal(input.Meal);
        if (input.Answer is not ("In" or "Out")) throw ApiException.Invalid("Choose whether you will eat.");
        if (input.Diet is { Length: > 0 } diet && !Diets.Contains(diet)) throw ApiException.Invalid("Choose veg or non-veg.");
        if (input.Guests is < 0 or > 5 || input.Guests > 0 && input.Answer == "Out") throw ApiException.Invalid("You can bring up to 5 guests to a meal you attend.");
        if (input.Date < Clock.Today || input.Date > Clock.Today.AddDays(31)) throw ApiException.Invalid("Choose a day in the next month.");
        var property = r.Room!.PropertyId;
        var own = (await rules.For(property)).Meals;
        if (DateTimeOffset.UtcNow >= Deadline(own, input.Meal, input.Date)) throw ApiException.Conflict("The time to change this meal has passed. Speak to the kitchen.");
        if ((await Diners(property, input.Date))[input.Meal].All(d => d.ResidentId != r.Id)) throw ApiException.Conflict("Your meal plan does not include this meal.");
        var choice = await db.MealChoices.SingleOrDefaultAsync(c => c.ResidentId == r.Id && c.Date == input.Date && c.Meal == input.Meal);
        if (choice == null) db.MealChoices.Add(choice = new MealChoice { PropertyId = property, ResidentId = r.Id, Date = input.Date, Meal = input.Meal });
        if (choice.Guests != input.Guests)
        {
            // Guests are charged on the next rent invoice. A change replaces the charge as long as it is not billed.
            if (choice.GuestItemId is { } charged)
            {
                var old = await db.BillingItems.SingleAsync(i => i.Id == charged);
                if (old.InvoiceId != null) throw ApiException.Conflict("The guest meals are already on an invoice.");
                (old.CancelledAt, choice.GuestItemId) = (DateTimeOffset.UtcNow, null);
            }
            if (input.Guests > 0 && own.GuestPrice > 0)
            {
                var item = new BillingItem { ResidentId = r.Id, Kind = "Food", Description = $"Guest {input.Meal} on {input.Date:d MMM}, {input.Guests} {(input.Guests == 1 ? "person" : "people")}", Amount = own.GuestPrice * input.Guests, StartsOn = input.Date, UserId = User };
                db.BillingItems.Add(item);
                await db.SaveChangesAsync();
                choice.GuestItemId = item.Id;
            }
        }
        (choice.Answer, choice.Diet, choice.Guests) = (input.Answer, input.Diet ?? choice.Diet, input.Guests);
        await db.SaveChangesAsync();
        return new { choice.Answer, choice.Guests, charge = own.GuestPrice * input.Guests };
    }

    // ---- Plans and recipes ----

    public async Task<object> Plans(int? propertyId) => await db.MealPlans.AsNoTracking().Where(p => propertyId == null || p.PropertyId == propertyId).OrderByDescending(p => p.IsActive).ThenBy(p => p.Name).Select(p => new { p.Id, p.PropertyId, Property = db.Properties.Where(x => x.Id == p.PropertyId).Select(x => x.Name).FirstOrDefault(), p.Name, p.Meals, p.Diet, p.MonthlyPrice, p.IsActive, residents = db.MealSubscriptions.Count(s => s.PlanId == p.Id && (s.EndsOn == null || s.EndsOn >= Clock.Today)) }).ToListAsync();

    public async Task<object> SavePlan(MealPlanRequest input, int? id)
    {
        await At(input.PropertyId);
        var meals = Meals.Names.Where(m => input.Meals.Contains(m)).ToList();
        if (meals.Count == 0 || meals.Count != input.Meals.Distinct().Count()) throw ApiException.Invalid("Choose the meals in this plan.");
        if (!Diets.Contains(input.Diet)) throw ApiException.Invalid("Choose veg or non-veg.");
        if (!Money.Valid(input.MonthlyPrice)) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        MealPlan plan;
        if (id is { } existing)
        {
            plan = await db.MealPlans.SingleOrDefaultAsync(p => p.Id == existing && p.PropertyId == input.PropertyId) ?? throw ApiException.NotFound("Meal plan not found.");
            if (plan.MonthlyPrice != input.MonthlyPrice && await db.MealSubscriptions.AnyAsync(s => s.PlanId == existing && (s.EndsOn == null || s.EndsOn >= Clock.Today))) throw ApiException.Conflict("Residents already pay this price. Make a new plan, and move them to it.");
        }
        else db.MealPlans.Add(plan = new MealPlan { PropertyId = input.PropertyId });
        var name = input.Name.Trim();
        if (await db.MealPlans.AnyAsync(p => p.PropertyId == input.PropertyId && p.Id != plan.Id && p.Name == name)) throw ApiException.Conflict("Another plan has this name.");
        (plan.Name, plan.Meals, plan.Diet, plan.MonthlyPrice, plan.IsActive) = (name, string.Join(',', meals), input.Diet, input.MonthlyPrice, input.IsActive);
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (plan.Id, $"{plan.Name}, INR {plan.MonthlyPrice:0.00}");
        return new { plan.Id };
    }

    public async Task<object> Subscriptions(int planId) => await (from s in db.MealSubscriptions join r in db.Residents on s.ResidentId equals r.Id where s.PlanId == planId && r.Status == "Active" && (s.EndsOn == null || s.EndsOn >= Clock.Today) orderby r.Name select new { s.Id, s.ResidentId, r.Name, room = r.Room!.Number, s.Diet, s.StartsOn, s.EndsOn }).ToListAsync();

    public async Task<object> Subscribe(int planId, MealSubscribe input)
    {
        var plan = await db.MealPlans.SingleOrDefaultAsync(p => p.Id == planId && p.IsActive) ?? throw ApiException.NotFound("Meal plan not found.");
        if (!Diets.Contains(input.Diet)) throw ApiException.Invalid("Choose veg or non-veg.");
        if (input.StartsOn < Clock.Today || input.StartsOn > Clock.Today.AddDays(90)) throw ApiException.Invalid("Start today or within three months.");
        if (!await db.Residents.AnyAsync(r => r.Id == input.ResidentId && r.Status == "Active" && r.Room!.PropertyId == plan.PropertyId)) throw ApiException.NotFound("Resident not found at this property.");
        // One plan at a time: the new one takes over on its first day.
        foreach (var old in await db.MealSubscriptions.Where(s => s.ResidentId == input.ResidentId && (s.EndsOn == null || s.EndsOn >= input.StartsOn)).ToListAsync())
        {
            if (old.PlanId == planId && old.EndsOn == null && old.StartsOn <= input.StartsOn) throw ApiException.Conflict("This resident already has this plan.");
            await Close(old, input.StartsOn.AddDays(-1));
        }
        var s = new MealSubscription { ResidentId = input.ResidentId, PlanId = planId, Diet = input.Diet, StartsOn = input.StartsOn };
        db.MealSubscriptions.Add(s);
        if (plan.MonthlyPrice > 0)
        {
            var item = new BillingItem { ResidentId = input.ResidentId, Kind = "Food", Description = $"Meal plan: {plan.Name}", Amount = plan.MonthlyPrice, Recurring = true, StartsOn = input.StartsOn, UserId = User };
            db.BillingItems.Add(item);
            await db.SaveChangesAsync();
            s.BillingItemId = item.Id;
        }
        await db.SaveChangesAsync();
        audit.Details = $"{plan.Name} for resident {input.ResidentId} from {input.StartsOn:yyyy-MM-dd}";
        return new { s.Id };
    }
    async Task Close(MealSubscription s, DateOnly last)
    {
        s.EndsOn = last;
        if (s.BillingItemId is { } id && await db.BillingItems.SingleOrDefaultAsync(i => i.Id == id && i.CancelledAt == null) is { } item) { if (last < item.StartsOn) item.CancelledAt = DateTimeOffset.UtcNow; else item.EndsOn = last; }
    }
    public async Task Unsubscribe(int id)
    {
        var s = await db.MealSubscriptions.SingleOrDefaultAsync(x => x.Id == id && (x.EndsOn == null || x.EndsOn > Clock.Today)) ?? throw ApiException.NotFound("Meal plan not found.");
        await Close(s, s.StartsOn > Clock.Today ? s.StartsOn.AddDays(-1) : Clock.Today);
        audit.Details = $"Ended for resident {s.ResidentId}";
        await db.SaveChangesAsync();
    }

    public async Task<object> Recipes() => await db.Recipes.AsNoTracking().OrderBy(r => r.Dish).Select(r => new { r.Id, r.Dish, r.Servings, items = r.Items.Select(i => new { i.ItemId, i.Quantity, Name = db.StockItems.Where(s => s.Id == i.ItemId).Select(s => s.Name).FirstOrDefault(), Unit = db.StockItems.Where(s => s.Id == i.ItemId).Select(s => s.Unit).FirstOrDefault() }).ToList() }).ToListAsync();
    public async Task<object> SaveRecipe(RecipeRequest input, int? id)
    {
        var dish = input.Dish.Trim();
        if (dish.Contains(',')) throw ApiException.Invalid("Enter one dish, without a comma.");
        if (input.Servings is < 1 or > 1000) throw ApiException.Invalid("Enter how many servings this makes.");
        if (input.Items.Length is 0 or > 40 || input.Items.Any(i => i.Quantity <= 0 || i.Quantity > 100_000) || input.Items.Select(i => i.ItemId).Distinct().Count() != input.Items.Length) throw ApiException.Invalid("Add each ingredient once, with its quantity.");
        var items = input.Items.Select(i => i.ItemId).ToList();
        if (await db.StockItems.CountAsync(i => items.Contains(i.Id) && !i.IsArchived) != items.Count) throw ApiException.Invalid("Choose ingredients from the stock list.");
        if (await db.Recipes.AnyAsync(r => r.Id != id && r.Dish.ToLower() == dish.ToLower())) throw ApiException.Conflict("This dish already has a recipe.");
        Recipe recipe;
        if (id is { } existing) { recipe = await db.Recipes.Include(r => r.Items).SingleOrDefaultAsync(r => r.Id == existing) ?? throw ApiException.NotFound("Recipe not found."); db.RecipeItems.RemoveRange(recipe.Items); }
        else db.Recipes.Add(recipe = new Recipe());
        (recipe.Dish, recipe.Servings) = (dish, input.Servings);
        await db.SaveChangesAsync();
        db.RecipeItems.AddRange(input.Items.Select(i => new RecipeItem { RecipeId = recipe.Id, ItemId = i.ItemId, Quantity = i.Quantity }));
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (recipe.Id, dish);
        return new { recipe.Id };
    }
    public async Task DeleteRecipe(int id)
    {
        var recipe = await db.Recipes.Include(r => r.Items).SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Recipe not found.");
        audit.Details = recipe.Dish;
        db.Recipes.Remove(recipe);
        await db.SaveChangesAsync();
    }

    // ---- Automation ----

    // Residents who have not answered for a meal whose deadline is in the next 15 hours.
    public async Task<int> Remind(CancellationToken cancellationToken)
    {
        var (now, told) = (DateTimeOffset.UtcNow, 0);
        var all = await rules.All(cancellationToken);
        foreach (var property in await db.Properties.Where(p => !p.IsArchived).Select(p => p.Id).ToListAsync(cancellationToken))
        {
            var own = (all.GetValueOrDefault(property) ?? HouseRules.Usual).Meals;
            var menus = await MenusFor(property, Clock.Today, 3);
            var soon = menus.SelectMany(d => d.Value.Where(m => m.Dishes != "").Select(m => (Date: d.Key, m.Meal, Deadline: Deadline(own, m.Meal, d.Key)))).Where(m => m.Deadline > now && m.Deadline <= now.AddHours(15)).ToList();
            if (soon.Count == 0) continue;
            var waiting = new Dictionary<int, List<string>>();
            foreach (var day in soon.GroupBy(m => m.Date))
            {
                var diners = await Diners(property, day.Key);
                var answered = (await db.MealChoices.Where(c => c.PropertyId == property && c.Date == day.Key && c.Answer != "").Select(c => new { c.ResidentId, c.Meal }).ToListAsync(cancellationToken)).Select(c => (c.ResidentId, c.Meal)).ToHashSet();
                foreach (var (date, meal, _) in day)
                    foreach (var d in diners[meal].Where(d => !answered.Contains((d.ResidentId, meal)))) { if (!waiting.TryGetValue(d.ResidentId, out var list)) waiting[d.ResidentId] = list = []; list.Add($"{meal} on {date:ddd d MMM}"); }
            }
            foreach (var (resident, meals) in waiting) { await notify.ToResident(resident, "meals", "Will you eat with us?", $"Tell the kitchen about {string.Join(", ", meals)}.", "Weekly Food Menu"); told++; }
        }
        await db.SaveChangesAsync(cancellationToken);
        return told;
    }

    // Tomorrow's numbers for each kitchen.
    public async Task<List<string>> Summary(CancellationToken cancellationToken)
    {
        var (day, lines) = (Clock.Today.AddDays(1), new List<string>());
        foreach (var property in await db.Properties.Where(p => !p.IsArchived).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync(cancellationToken))
        {
            var menu = (await MenusFor(property.Id, day, 1))[day].Where(m => m.Dishes != "").ToDictionary(m => m.Meal);
            if (menu.Count == 0) continue;
            var text = string.Join(", ", (await Counts(property.Id, day)).Where(c => menu.ContainsKey(c.Meal)).Select(c => $"{c.Meal} about {c.Estimate} ({c.Confirmed} confirmed{(c.NonVeg > 0 ? $", {c.NonVeg} non-veg" : "")})"));
            lines.Add($"{property.Name}: {text}");
            await notify.ToStaff(property.Id, ["KitchenManager"], "meals", $"Kitchen plan for {day:ddd d MMM}", $"{text}. These are estimates.", "Kitchen");
        }
        await db.SaveChangesAsync(cancellationToken);
        return lines;
    }
}

public sealed record MealCooked(int PropertyId, DateOnly Date, [Required] string Meal, int Prepared, bool UseStock = true, StockLine[]? Ingredients = null);
public sealed record MealWaste(int PropertyId, DateOnly Date, [Required] string Meal, decimal Kilograms, [MaxLength(300)] string? Note = null);
public sealed record MealScan(int PropertyId, [Required, MaxLength(400)] string Code, [Required] string Meal);
public sealed record MealServed(int ResidentId, DateOnly Date, [Required] string Meal, bool Undo = false);
public sealed record MealAnswer(DateOnly Date, [Required] string Meal, [Required] string Answer, string? Diet = null, int Guests = 0);
public sealed record MealPlanRequest(int PropertyId, [Required, MaxLength(80)] string Name, [Required] string[] Meals, string Diet = "Veg", decimal MonthlyPrice = 0, bool IsActive = true);
public sealed record MealSubscribe(int ResidentId, DateOnly StartsOn, string Diet = "Veg");
public sealed record RecipeRequest([Required, MaxLength(80)] string Dish, int Servings, [Required] StockLine[] Items);
