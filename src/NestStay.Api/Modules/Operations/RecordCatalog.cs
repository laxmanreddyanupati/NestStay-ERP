using NestStay.Api.Modules.Bookings;

namespace NestStay.Api.Modules.Operations;

public sealed record ModuleSpec(string[] Fields, string[] Statuses);

// What each operational module stores and how its status may move. The server sends the allowed next
// statuses with every row, so a screen never offers a step that would be refused.
public static class RecordCatalog
{
    static ModuleSpec Spec(string fields, string statuses) => new(fields.Split(' '), statuses.Split('|'));

    public static readonly IReadOnlyDictionary<string, ModuleSpec> Modules = new Dictionary<string, ModuleSpec>
    {
        ["complaints"] = Spec("subject priority details", "Open|Assigned|In progress|Resolved|Reopened|Closed"),
        ["menu"] = Spec("day breakfast lunch dinner", "Draft|Published"),
        ["electricity"] = Spec("room previous current rate date", "Recorded|Billed|Paid"),
        ["visitors"] = Spec("name resident phone date", "Requested|Approved|Checked in|Checked out|Rejected|Cancelled|Expired"),
        ["housekeeping"] = Spec("room subject assignee date", "Scheduled|In progress|Awaiting approval|Completed|Cancelled"),
        ["servicing"] = Spec("subject priority date", "Scheduled|In progress|Awaiting approval|Completed|Cancelled"),
        ["tasks"] = Spec("subject priority date", "Scheduled|In progress|Awaiting approval|Completed|Cancelled"),
        ["laundry"] = Spec("subject date details", "Requested|Accepted|Collected|Washing|Ready|Delivered|Cancelled"),
        ["staff"] = Spec("name role phone salary", "Active|Inactive"),
        ["inventory"] = Spec("subject category quantity location", "Available|Allocated|Maintenance|Retired"),
        ["expenses"] = Spec("category subject amount date", "Recorded|Awaiting approval|Cancelled"),
        ["income"] = Spec("category subject amount date", "Recorded|Cancelled"),
        ["bookings"] = Spec("name phone property sharing date", "New|Contacted|Visit scheduled|Visited|Reserved|Confirmed|Checked in|Waitlisted|Cancelled|Lost|Closed"),
        ["vacating"] = Spec("date details", "Requested|Approved|Rejected|Cancelled|Completed"),
        ["transfers"] = Spec("roomId bed reason", "Requested|Scheduled|Approved|Rejected|Cancelled|Completed"),
        ["notices"] = Spec("subject details", "Draft|Published"),
        ["parcels"] = Spec("courier resident room date receivedBy", "Received|Collected|Returned"),
        ["incidents"] = Spec("category location severity details date", "Open|Investigating|Resolved"),
        ["foodRatings"] = Spec("meal rating hygiene comments date", "Submitted|Reviewed"),
        ["vendors"] = Spec("name category phone details", "Active|Inactive"),
        ["amenities"] = Spec("name category location details", "Available|Maintenance|Inactive"),
    };

    static readonly Dictionary<string, string[]> OptionalFields = new()
    {
        ["complaints"] = ["assignee", "category", "subcategory", "roomId", "assetId"],
        ["menu"] = ["breakfastTime", "lunchTime", "dinnerTime", "snacks", "snacksTime", "breakfastNonVeg", "lunchNonVeg", "snacksNonVeg", "dinnerNonVeg", "date"],
        ["housekeeping"] = ["details"],
        ["servicing"] = ["category", "details"],
        ["tasks"] = ["category", "details"],
        ["visitors"] = ["purpose"],
        ["notices"] = ["category"],
        ["electricity"] = ["roomId", "units", "amount"],
        ["bookings"] = ["email", "message"],
        ["expenses"] = ["method", "paidTo", "reference"],
        ["income"] = ["method", "paidTo", "reference"],
    };

    static readonly Dictionary<string, string[]> ComplaintSteps = new()
    {
        ["Open"] = ["Assigned", "In progress", "Resolved"],
        ["Assigned"] = ["In progress", "Resolved"],
        ["In progress"] = ["Resolved"],
        ["Resolved"] = ["Closed", "Reopened"],
        ["Closed"] = ["Reopened"],
        ["Reopened"] = ["Assigned", "In progress", "Resolved"],
    };

    public static bool IsOptional(string module, string field) => OptionalFields.TryGetValue(module, out var fields) && fields.Contains(field);

    public static string[] Next(string module, string current)
    {
        if (current is "Archived" or "Completed" || !Modules.TryGetValue(module, out var spec)) return [];
        var index = Array.IndexOf(spec.Statuses, current);
        return module switch
        {
            "complaints" => ComplaintSteps.GetValueOrDefault(current, []),
            // Assets and people move freely between states.
            "staff" or "inventory" or "vendors" or "amenities" => spec.Statuses.Where(s => s != current).ToArray(),
            "bookings" => BookingStages.Simple(current),
            "vacating" => current switch { "Requested" => ["Approved", "Rejected", "Cancelled"], "Approved" => ["Cancelled"], _ => [] },
            "transfers" => current == "Requested" ? ["Approved", "Rejected"] : [],
            // A visitor can be turned away only before being let in, and a pass works once.
            "visitors" => current switch { "Requested" => ["Approved", "Rejected"], "Approved" => ["Checked in", "Cancelled"], "Checked in" => ["Checked out"], _ => [] },
            "laundry" => current is "Delivered" or "Cancelled" ? [] : spec.Statuses.Where((s, i) => i > index && (s != "Cancelled" || current is "Requested" or "Accepted")).ToArray(),
            "housekeeping" or "servicing" or "tasks" => current switch { "Scheduled" => ["In progress", "Completed", "Cancelled"], "In progress" => ["Completed", "Cancelled"], "Awaiting approval" => ["Completed", "In progress"], _ => [] },
            // Money that has been recorded can only be cancelled.
            "expenses" => current switch { "Recorded" => ["Cancelled"], "Awaiting approval" => ["Recorded", "Cancelled"], _ => [] },
            _ => spec.Statuses.Where((_, i) => i > index).ToArray()
        };
    }

    public static bool CanEdit(string module, string status) => module is not ("expenses" or "income") && Modules.TryGetValue(module, out var spec)
        && (status == spec.Statuses[0] || module == "complaints" && status is "Assigned" or "In progress" or "Reopened");

    public static bool CanArchive(string module, string status) => module is not ("expenses" or "income") && status is not ("Archived" or "Completed" or "Scheduled" or "Checked in" or "Awaiting approval") && (module != "electricity" || status == "Recorded");
}
