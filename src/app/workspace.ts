import { createContext, useContext } from "react";
import type { SessionUser } from "../lib/api";
import type { IconName } from "../ui/Icon";

export type Property = { id: number; name: string; location: string; gender: string; slug?: string | null; isPublished?: boolean };
// Where to go, and optionally how the list there should start: opening its form, or with a filter applied.
export type Entry = { add?: boolean; status?: string | null; id?: number };
export type Go = (page: string, options?: Entry) => void;
export type Workspace = {
  user: SessionUser; owner: boolean; management: boolean; properties: Property[]; propertyId?: number; setPropertyId?: (id?: number) => void; go: Go; revision: number; changed: () => void; reloadProperties: () => void; entry: Entry;
};
const Context = createContext<Workspace | null>(null);
export const WorkspaceProvider = Context.Provider;
export function useWorkspace() {
  const value = useContext(Context);
  if (!value) throw new Error("useWorkspace needs a WorkspaceProvider");
  return value;
}

export type Page = { name: string; icon: IconName; group: string; roles: "owner" | "management" | "finance" | "platform" | "department" | "supervisor" | "assets" | "all"; module?: string };
export const isPlatform = (role: string) => role === "SuperAdmin" || role === "PlatformStaff";
// What an owner can still do while the account is closed: pay, ask for help and take a copy of the records.
export const OPEN_WHEN_CLOSED = ["Subscription", "Account", "Support", "Security"];
const pages = (group: string, items: [string, IconName, Page["roles"], string?][]): Page[] => items.map(([name, icon, roles, module]) => ({ group, name, icon, roles, module }));
export const PAGES: Page[] = [
  // The last word is the permission that platform staff need. Without one the page is for a platform administrator.
  ...pages("Platform", [["Platform", "grid", "platform", "overview"], ["Businesses", "building", "platform", "businesses"], ["Platform analytics", "chart", "platform", "overview"]]),
  ...pages("Revenue", [["Subscription billing", "receipt", "platform", "billing"], ["Plans", "card", "platform", "plans"], ["Offers", "star", "platform", "plans"]]),
  ...pages("Customers", [["Tickets", "wrench", "platform", "support"], ["Platform news", "megaphone", "platform", "marketing"], ["Enquiries", "users", "platform", "marketing"]]),
  ...pages("System", [["System health", "bolt", "platform", "health"], ["Platform audit", "book", "platform", "audit"], ["Team", "users", "platform"], ["Platform settings", "settings", "platform"]]),
  ...pages("Workspace", [
    ["Setup guide", "check", "owner"],
    ["My work", "grid", "department"], ["Overview", "grid", "management"], ["Floor plan", "plan", "management"], ["Bed board", "bed", "management"], ["Vacancies", "calendar", "management"], ["Properties", "building", "management"], ["Rooms", "door", "management"], ["Residents", "users", "management"],
    ["Bookings", "calendar", "all", "bookings"], ["Onboarding", "check", "management"], ["Agreements", "file", "owner"], ["Move-outs", "exit", "all", "vacating"], ["Transfers", "move", "all", "transfers"], ["Daily Summary", "file", "management"], ["Analytics", "chart", "management"], ["Photo library", "image", "owner"],
  ]),
  ...pages("Finance", [
    ["Finance overview", "chart", "finance"], ["Billing", "file", "finance"], ["Payments", "card", "finance"], ["Receipts", "receipt", "finance"], ["Resident accounts", "users", "finance"], ["Dues follow-up", "alert", "finance"], ["Settlements", "exit", "finance"], ["Deposit register", "shield", "finance"], ["Ledger", "book", "finance"],
    ["Meters", "bolt", "finance"], ["Expenses", "wallet", "all", "expenses"], ["Income", "plus", "all", "income"], ["Cashbook", "book", "finance"], ["Reconciliation", "check", "finance"], ["Financial reports", "chart", "finance"], ["Reports", "chart", "finance"],
  ]),
  ...pages("Operations", [
    ["Work", "check", "supervisor"], ["Maintenance", "wrench", "all", "complaints"], ["Servicing", "calendar", "all", "servicing"], ["Electricity", "bolt", "all", "electricity"], ["Food", "meal", "all", "menu"], ["Kitchen", "meal", "all", "menu"], ["Visitors", "users", "all", "visitors"], ["Housekeeping", "broom", "all", "housekeeping"], ["Laundry", "shirt", "all", "laundry"],
    ["Parcels", "box", "all", "parcels"], ["Incidents", "alert", "all", "incidents"], ["Food ratings", "star", "all", "foodRatings"], ["Staff", "users", "all", "staff"], ["Inventory", "box", "all", "inventory"], ["Assets", "bed", "assets"], ["Vendors", "building", "all", "vendors"],
    ["Amenities", "star", "all", "amenities"], ["Notices", "megaphone", "all", "notices"], ["Operations reports", "chart", "management"],
  ]),
  ...pages("Autopilot", [["Automations", "bolt", "owner"], ["Communications", "megaphone", "owner"], ["Integrations", "settings", "owner"]]),
  ...pages("Account", [["Subscription", "card", "owner"], ["Account", "building", "owner"], ["Branding", "star", "owner"], ["Support", "megaphone", "owner"]]),
  ...pages("Administration", [["Account activation", "check", "owner"], ["Staff access", "settings", "owner"], ["Online payments", "card", "owner"], ["Import data", "file", "owner"], ["Audit", "book", "owner"], ["Security", "shield", "all"]]),
];

// modules is the set of record modules the server says this role may read.
export function pagesFor(role: string, modules: Set<string>, permissions?: string[] | null) {
  if (isPlatform(role)) return PAGES.filter((p) => p.name === "Security" || p.roles === "platform" && (role === "SuperAdmin" || !!p.module && !!permissions?.includes(p.module)));
  const owner = role === "Owner", management = owner || role === "Manager";
  return PAGES.filter((p) => {
    if (p.roles === "platform") return false;
    if (p.module) return modules.has(p.module);
    switch (p.roles) {
      case "owner": return owner;
      case "management": return management;
      case "finance": return management || role === "Accountant";
      case "department": return !management;
      case "supervisor": return management || role === "Warden";
      case "assets": return management || role === "Warden" || role === "MaintenanceStaff";
      default: return true;
    }
  });
}
