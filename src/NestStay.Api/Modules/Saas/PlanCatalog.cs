using System.Text.Json;
using NestStay.Api.Common;
using NestStay.Domain;

namespace NestStay.Api.Modules.Saas;

public sealed record PlanItem(string Key, string Name, string Help);

// The parts of the product that a plan can include. This is the only list: screens, checks and plans all refer to it.
// Residents, rooms, rent, receipts, deposits, complaints, imports and exports belong to every plan and are not listed.
public static class PlanCatalog
{
    public static readonly PlanItem[] Modules =
    [
        new("bookings", "Bookings", "Enquiries, reservations and the waiting list"),
        new("registration", "Online registration", "Residents register themselves from a link"),
        new("website", "Property website", "A public page for each property"),
        new("accounting", "Accounting", "Cash book and bank reconciliation"),
        new("electricity", "Electricity", "Meters, readings and shared bills"),
        new("online-payments", "Online rent payments", "Your own payment gateway for residents"),
        new("agreements", "Agreements and identity checks", "Digital agreements and KYC"),
        new("tasks", "Tasks and schedules", "Housekeeping, servicing and preventive work"),
        new("inventory", "Stock", "Purchases, use and stock counts"),
        new("assets", "Assets", "Asset register and inspections"),
        new("vendors", "Vendors", "Work orders and vendor bills"),
        new("food", "Food", "Menus, meal plans and attendance"),
        new("laundry", "Laundry", "Laundry requests and tracking"),
        new("security", "Security desk", "Visitors, parcels and incidents"),
        new("team", "Team", "Shifts, attendance, leave and salaries"),
        new("messages", "Announcements and templates", "Broadcasts and your own message templates")
    ];

    public const string AdvancedAutomation = "advanced-automation", AdvancedReports = "advanced-reports", WhiteLabel = "white-label", CustomDomain = "custom-domain", PrioritySupport = "priority-support";
    public static readonly PlanItem[] Features =
    [
        new(AdvancedAutomation, "Advanced automation", "Every automation, for one property or all of them"),
        new(AdvancedReports, "Business analytics", "Profitability, trends, comparisons and forecasts"),
        new(WhiteLabel, "Your own branding", "Your name, logo and colours for residents and guests"),
        new(CustomDomain, "Your own web address", "Prepare a domain you own for your property pages"),
        new(PrioritySupport, "Priority support", "Shorter target times for support requests")
    ];

    public static readonly string[] SupportLevels = ["Standard", "Priority", "Dedicated"];

    // What someone is changing when they call an address. Reading is never refused, so records stay available
    // after a plan stops including the part of the product that made them.
    static readonly (string Path, string Module)[] Routes =
    [
        ("api/bookings", "bookings"), ("api/onboarding", "registration"), ("api/cashbook", "accounting"), ("api/reconciliation", "accounting"), ("api/meters", "electricity"), ("api/payment-gateway", "online-payments"),
        ("api/agreements", "agreements"), ("api/kyc", "agreements"), ("api/schedules", "tasks"), ("api/work/", "tasks"), ("api/stock", "inventory"), ("api/assets", "assets"), ("api/inspections", "assets"),
        ("api/vendors", "vendors"), ("api/work-orders", "vendors"), ("api/vendor-bills", "vendors"), ("api/food", "food"), ("api/laundry", "laundry"), ("api/team", "team"), ("api/communications/broadcast", "messages"), ("api/communications/templates", "messages")
    ];
    static readonly Dictionary<string, string> Records = new()
    {
        ["bookings"] = "bookings", ["electricity"] = "electricity", ["expenses"] = "accounting", ["income"] = "accounting", ["housekeeping"] = "tasks", ["servicing"] = "tasks", ["tasks"] = "tasks", ["inventory"] = "inventory", ["vendors"] = "vendors",
        ["menu"] = "food", ["foodRatings"] = "food", ["laundry"] = "laundry", ["visitors"] = "security", ["parcels"] = "security", ["incidents"] = "security", ["staff"] = "team"
    };
    public static string? ModuleOf(string route, string? records) => route.Contains("records/{module") ? records != null && Records.TryGetValue(records, out var module) ? module : null
        : Routes.FirstOrDefault(r => route.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase)).Module;

    // The automations every plan has. The rest need the advanced automation feature.
    static readonly HashSet<string> Basic = ["rent-invoices", "payment-reminders", "daily-summary", "vacancy-alert", "maintenance-assignment"];
    public static bool IsAdvanced(string automation) => !Basic.Contains(automation);

    public static string NameOf(string key) => Modules.Concat(Features).FirstOrDefault(i => i.Key == key)?.Name ?? key;

    public static PlanTerms Read(string json) => JsonSerializer.Deserialize<PlanTerms>(json, JsonSerializerOptions.Web) ?? new();
    public static string Write(PlanTerms terms) => JsonSerializer.Serialize(terms, JsonSerializerOptions.Web);

    // For workspaces from before there were plans, and for anything the platform chooses not to limit.
    public static PlanTerms Everything(string name) => new() { Plan = name, Modules = [.. Modules.Select(m => m.Key)], Features = [.. Features.Select(f => f.Key)], Support = "Priority" };

    public static PlanTerms Validate(PlanTerms terms)
    {
        static bool Limit(int? value) => value is null or (>= 0 and <= 10_000_000);
        if (terms.MonthlyPrice is { } monthly && (!Money.Valid(monthly) || monthly == 0) || terms.AnnualPrice is { } annual && (!Money.Valid(annual) || annual == 0)) throw ApiException.Invalid("Enter a price above zero, or leave it empty if this period is not sold.");
        if (!Limit(terms.Properties) || !Limit(terms.Beds) || !Limit(terms.Staff) || !Limit(terms.StorageMb) || !Limit(terms.Notifications) || !Limit(terms.Automations)) throw ApiException.Invalid("Enter limits as whole numbers. Leave one empty for no limit.");
        if (terms.Modules.Except(Modules.Select(m => m.Key)).Any() || terms.Features.Except(Features.Select(f => f.Key)).Any()) throw ApiException.Invalid("Choose modules and features from the list.");
        if (!SupportLevels.Contains(terms.Support)) throw ApiException.Invalid("Choose a support level.");
        return terms with { Modules = [.. Modules.Select(m => m.Key).Where(terms.Modules.Contains)], Features = [.. Features.Select(f => f.Key).Where(terms.Features.Contains)] };
    }
}
