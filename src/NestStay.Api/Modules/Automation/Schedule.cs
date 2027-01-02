using NestStay.Api.Common;
using NestStay.Domain;

namespace NestStay.Api.Modules.Automation;

// Trigger times use local wall time. Ledger dates stay on the property's existing India business calendar.
public static class Schedule
{
    public static TimeZoneInfo Zone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100 || !TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
            throw ApiException.Invalid("Choose a valid time zone.");
        return zone;
    }

    public static DateTime Local(AutomationSetting setting, DateTimeOffset now) => TimeZoneInfo.ConvertTime(now, Zone(setting.TimeZone)).DateTime;

    public static DateTimeOffset Next(AutomationDefinition job, AutomationSetting setting, DateTimeOffset now, bool claimed)
    {
        var local = Local(setting, now);
        var zone = Zone(setting.TimeZone);
        var target = local.Date.AddHours(setting.RunHour).AddMinutes(setting.RunMinute);
        if (job.Cadence == Cadence.Frequent)
            target = local.Date.AddMinutes((int)local.TimeOfDay.TotalMinutes / 15 * 15 + (claimed ? 15 : 0));
        if (job.Cadence == Cadence.Monthly) target = target.AddDays(1 - target.Day);
        if (job.Cadence == Cadence.Weekly) target = target.AddDays(-((int)target.DayOfWeek + 6) % 7);
        if (claimed && job.Cadence != Cadence.Frequent)
            target = job.Cadence == Cadence.Monthly ? target.AddMonths(1) : target.AddDays(job.Cadence == Cadence.Weekly ? 7 : 1);
        // Spring-forward gaps run at the next valid minute. A repeated hour shares one period key.
        while (zone.IsInvalidTime(target)) target = target.AddMinutes(1);
        if (target <= local) return now;
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(target, zone));
    }

    public static int? Lead(string key) => key switch
    {
        "payment-due-soon" or "check-in-reminders" => 3,
        "checkout-reminders" => 7,
        "agreement-expiry" or "vacancy-forecast" or "warranty-expiry" or "amc-expiry" => 30,
        _ => null
    };

    public static bool Scoped(string key) => key is "daily-summary" or "weekly-summary" or "monthly-summary" or "rent-invoices" or "vacancy-alert"
        or "payment-reminders" or "payment-due-soon" or "payment-receipts" or "low-stock" or "stock-expiry" || Lead(key) != null || EventNotices.IsEvent(key);

    public static string[] Audiences(string key) => key switch
    {
        "daily-summary" or "weekly-summary" or "monthly-summary" => ["Owners"],
        "payment-receipts" or "settlement-notices" => ["Residents"],
        "payment-reminders" or "payment-due-soon" or "check-in-reminders" or "checkout-reminders" or "agreement-expiry" => ["Owners", "Residents", "OwnersAndResidents"],
        _ when EventNotices.IsEvent(key) => ["Owners", "Residents", "OwnersAndResidents", "Managers"],
        _ => []
    };

    public static string[] Channels(string key) => key is "booking-confirmations" or "check-in-reminders"
        ? ["InApp", "Email", "WhatsApp"] : Audiences(key).Length == 0 ? [] : ["InApp", "Email", "WhatsApp", "SMS", "Push"];
}
