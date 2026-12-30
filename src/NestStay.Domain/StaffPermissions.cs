namespace NestStay.Domain;

public static class StaffPermissions
{
    public const string ManagementRoles = "Owner,SuperAdmin,Manager,Accountant,Receptionist,SecurityStaff,HousekeepingStaff,KitchenManager,MaintenanceStaff";
    public static readonly string[] StaffRoles = ["Manager", "Accountant", "Receptionist", "SecurityStaff", "HousekeepingStaff", "KitchenManager", "MaintenanceStaff"];
    public static readonly IReadOnlyDictionary<string, string[]> Modules = new Dictionary<string, string[]>
    {
        ["Manager"] = ["complaints", "menu", "electricity", "visitors", "laundry", "housekeeping", "inventory", "expenses", "bookings", "notices", "staff", "vacating", "transfers", "parcels", "incidents", "foodRatings", "vendors", "amenities"],
        ["Accountant"] = ["electricity", "expenses", "ledger"],
        ["Receptionist"] = ["bookings", "visitors", "complaints", "laundry"],
        ["SecurityStaff"] = ["visitors", "parcels", "incidents"],
        ["HousekeepingStaff"] = ["housekeeping", "laundry"],
        ["KitchenManager"] = ["menu", "inventory"],
        ["MaintenanceStaff"] = ["complaints", "inventory"]
    };
    public static bool IsOwner(string role) => role is "Owner" or "SuperAdmin";
    public static bool IsStaff(string role) => StaffRoles.Contains(role);
    public static bool CanManageModule(string role, string module) => IsOwner(role) || Modules.TryGetValue(role, out var modules) && modules.Contains(module);
    public static bool CanReadModule(string role, string module) => CanManageModule(role, module) || IsStaff(role) && module == "notices";
    public static readonly IReadOnlyDictionary<string,string[]> Actions = new Dictionary<string,string[]>
    {
        ["Accountant"] = ["Invoices", "Payments", "Payment", "Generate", "Ledger", "Report"],
        ["Receptionist"] = [], ["SecurityStaff"] = [], ["HousekeepingStaff"] = [],
        ["KitchenManager"] = [], ["MaintenanceStaff"] = []
    };
    public static bool CanUseOperation(string role,string action) => IsOwner(role) || role == "Manager"
        || IsStaff(role) && (action is "Catalog" or "Properties" or "Records" or "SaveRecord" or "UpdateRecord"
            || Actions.TryGetValue(role,out var actions) && actions.Contains(action));
}
