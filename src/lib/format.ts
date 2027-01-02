export const inr = (value: number | string | null | undefined) => {
  const n = Number(value ?? 0);
  return (n < 0 ? "-₹" : "₹") + Math.abs(n).toLocaleString("en-IN", { minimumFractionDigits: Number.isInteger(n) ? 0 : 2, maximumFractionDigits: 2 });
};
export const paise = (value: unknown) => Math.round(Number(value) * 100);

// Properties run on India time, whatever the device is set to.
export const today = () => new Date().toLocaleDateString("sv-SE", { timeZone: "Asia/Kolkata" });
const parse = (value: string) => new Date(value.length === 10 ? value + "T12:00:00+05:30" : value);
export const day = (value?: string | null) =>
  value ? parse(value).toLocaleDateString("en-IN", { day: "numeric", month: "short", year: "numeric", timeZone: "Asia/Kolkata" }) : "—";
export const moment = (value?: string | null) =>
  value ? parse(value).toLocaleString("en-IN", { day: "numeric", month: "short", year: "numeric", hour: "numeric", minute: "2-digit", timeZone: "Asia/Kolkata" }) : "—";
export const month = (value: string) => parse(value + "-01").toLocaleDateString("en-IN", { month: "short", year: "numeric" });
export const title = (key: string) => key.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/^./, (c) => c.toUpperCase());
export const plural = (count: number, one: string, many = one + "s") => `${count} ${count === 1 ? one : many}`;

const roles: Record<string, string> = {
  SuperAdmin: "Platform administrator", PlatformStaff: "Platform team", SecurityStaff: "Security", HousekeepingStaff: "Housekeeping", KitchenManager: "Kitchen manager", MaintenanceStaff: "Maintenance", Receptionist: "Front desk", Manager: "Property manager",
};
export const roleName = (role: string) => roles[role] ?? role;
export const rentLabel = (plan?: string) => (!plan || plan === "Monthly" ? "Monthly rent" : `${plan} rent`);
