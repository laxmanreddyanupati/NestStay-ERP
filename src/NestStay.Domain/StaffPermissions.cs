namespace NestStay.Domain;

public static class StaffPermissions
{
    public const string ManagementRoles = "Owner,Manager,Accountant,Receptionist,SecurityStaff,HousekeepingStaff,KitchenManager,MaintenanceStaff,Warden";
    public static readonly string[] StaffRoles = ["Manager", "Accountant", "Receptionist", "SecurityStaff", "HousekeepingStaff", "KitchenManager", "MaintenanceStaff", "Warden"];
    public static readonly IReadOnlyDictionary<string, string[]> Modules = new Dictionary<string, string[]>
    {
        ["Manager"] = ["complaints", "menu", "electricity", "visitors", "laundry", "housekeeping", "inventory", "expenses", "income", "bookings", "notices", "staff", "vacating", "transfers", "parcels", "incidents", "foodRatings", "vendors", "amenities", "servicing", "tasks"],
        ["Accountant"] = ["electricity", "expenses", "income", "ledger", "tasks"],
        ["Receptionist"] = ["bookings", "visitors", "complaints", "laundry", "tasks"],
        ["SecurityStaff"] = ["visitors", "parcels", "incidents", "tasks"],
        ["HousekeepingStaff"] = ["housekeeping", "laundry", "tasks"],
        ["KitchenManager"] = ["menu", "inventory", "tasks"],
        ["MaintenanceStaff"] = ["complaints", "inventory", "servicing", "tasks"],
        ["Warden"] = ["complaints", "visitors", "incidents", "housekeeping", "laundry", "parcels", "tasks"]
    };
    public static bool IsOwner(string role) => role is "Owner";
    public static bool IsStaff(string role) => StaffRoles.Contains(role);
    public static bool CanManageModule(string role, string module) => IsOwner(role) || Modules.TryGetValue(role, out var modules) && modules.Contains(module);
    public static bool CanReadModule(string role, string module) => CanManageModule(role, module) || IsStaff(role) && module == "notices";
    public static readonly IReadOnlyDictionary<string,string[]> Actions = new Dictionary<string,string[]>
    {
        ["Accountant"] = ["Invoices", "Payments", "Payment", "Generate", "Ledger", "Report"],
        ["Receptionist"] = [], ["SecurityStaff"] = [], ["HousekeepingStaff"] = [],
        ["KitchenManager"] = [], ["MaintenanceStaff"] = [], ["Warden"] = []
    };
    public static bool CanUseOperation(string role,string action) => IsOwner(role) || role == "Manager"
        || IsStaff(role) && (action is "Catalog" or "Properties" or "Records" or "SaveRecord" or "UpdateRecord"
            || Actions.TryGetValue(role,out var actions) && actions.Contains(action));
}
