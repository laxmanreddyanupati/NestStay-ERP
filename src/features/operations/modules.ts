import type { IconName } from "../../ui/Icon";

export type FieldSpec = { key: string; label: string; type?: "text" | "number" | "date" | "time" | "textarea" | "tel"; options?: string[]; optional?: boolean; step?: string; min?: number; hint?: string };
export type ModuleConfig = {
  module: string; title: string; sub: string; icon: IconName; fields: FieldSpec[]; columns: string[]; money?: string[]; resident?: "optional" | "required"; subject: string; create?: boolean; names?: Record<string, string>;
};
const f = (key: string, label: string, extra: Omit<FieldSpec, "key" | "label"> = {}): FieldSpec => ({ key, label, ...extra });
const date = (label: string) => f("date", label, { type: "date" });
const text = (key: string, label: string) => f(key, label, { type: "textarea" });
const amount = (key: string, label: string) => f(key, label, { type: "number", min: 0, step: "0.01" });

const book = (who: string) => [f("category", "Category"), f("subject", "Description"), f("amount", "Amount", { type: "number", min: 0.01, step: "0.01" }), date("Date"), f("method", "Method", { options: ["UPI", "Cash", "Bank transfer", "Card"], optional: true }), f("paidTo", who, { optional: true }), f("reference", "Reference", { optional: true })];

export const MODULES: Record<string, ModuleConfig> = {
  Maintenance: {
    module: "complaints", title: "Complaints & maintenance", sub: "Assign, track and resolve requests from residents and staff.", icon: "wrench", subject: "subject",
    fields: [f("subject", "Complaint subject"), f("priority", "Priority", { options: ["Low", "Medium", "High", "Emergency"] }), f("assignee", "Assignee", { optional: true }), text("details", "Description")],
    columns: ["subject", "category", "priority", "assignee"], resident: "optional",
  },
  Electricity: {
    module: "electricity", title: "Electricity billing", sub: "Record meter readings. Units and charges are calculated for you.", icon: "bolt", subject: "room", resident: "optional",
    fields: [f("room", "Room"), amount("previous", "Previous reading"), amount("current", "Current reading"), amount("rate", "Rate per unit"), date("Reading date")], columns: ["room", "previous", "current", "units", "rate", "amount", "date"], money: ["rate", "amount"],
  },
  Food: {
    module: "menu", title: "Food & mess", sub: "Publish a menu for each day of the week, and for single days that are different. Separate dishes with commas.", icon: "meal", subject: "day",
    fields: [f("day", "Day", { options: ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"] }), f("date", "Only on this date", { type: "date", optional: true, hint: "Leave it empty for every week." }), f("breakfast", "Breakfast"), f("lunch", "Lunch"), f("dinner", "Dinner"), f("snacks", "Snacks", { optional: true }),
      ...["breakfast", "lunch", "snacks", "dinner"].flatMap((m) => [f(m + "NonVeg", `${m[0].toUpperCase()}${m.slice(1)}, non-veg`, { optional: true }), f(m + "Time", `${m[0].toUpperCase()}${m.slice(1)} time`, { type: "time", optional: true })])], columns: ["day", "breakfast", "lunch", "snacks", "dinner"],
  },
  Visitors: { module: "visitors", title: "Visitors & security", sub: "Check passes, and see who is inside.", icon: "users", subject: "name", create: false, fields: [f("name", "Visitor name"), f("resident", "Visiting"), f("phone", "Phone", { type: "tel" }), date("Visit date")], columns: ["name", "resident", "phone", "date"] },
  Housekeeping: { module: "housekeeping", title: "Housekeeping schedules", sub: "Plan cleaning and confirm completion.", icon: "broom", subject: "subject", resident: "optional", fields: [f("room", "Room or area"), f("subject", "Task"), f("assignee", "Assigned staff"), date("Due date")], columns: ["room", "subject", "assignee", "date"] },
  Laundry: { module: "laundry", title: "Laundry tracking", sub: "Follow each load from pickup to delivery.", icon: "shirt", subject: "subject", resident: "optional", names: { Collected: "Picked up" }, fields: [f("subject", "Laundry request"), date("Pickup date"), text("details", "Notes")], columns: ["subject", "date"] },
  Parcels: { module: "parcels", title: "Parcel register", sub: "Register deliveries and confirm handover.", icon: "box", subject: "courier", resident: "optional", fields: [f("courier", "Courier company"), f("resident", "Addressed to"), f("room", "Room"), date("Delivery date"), f("receivedBy", "Received by")], columns: ["courier", "resident", "room", "date", "receivedBy"] },
  Incidents: { module: "incidents", title: "Incident management", sub: "Record incidents and see them through to resolution.", icon: "alert", subject: "category", fields: [f("category", "Category"), f("location", "Location"), f("severity", "Severity", { options: ["Low", "Medium", "High", "Critical"] }), date("Date"), text("details", "Description")], columns: ["category", "location", "severity", "date"] },
  "Food ratings": { module: "foodRatings", title: "Food ratings", sub: "Meal feedback from residents.", icon: "star", subject: "meal", fields: [f("meal", "Meal", { options: ["Breakfast", "Lunch", "Snacks", "Dinner"] }), f("rating", "Rating", { options: ["5", "4", "3", "2", "1"] }), f("hygiene", "Hygiene rating", { options: ["5", "4", "3", "2", "1"] }), date("Date"), text("comments", "Comments")], columns: ["meal", "rating", "hygiene", "date"] },
  // The register kept before stock and assets were separate. Its entries can become assets.
  "Earlier register": { module: "inventory", title: "Earlier register", sub: "What was recorded before stock and assets were kept apart.", icon: "book", subject: "subject", create: false, fields: [f("subject", "Asset"), f("category", "Category"), f("quantity", "Quantity", { type: "number", min: 1, step: "1" }), f("location", "Location")], columns: ["subject", "category", "quantity", "location"] },
  Amenities: { module: "amenities", title: "Amenities", sub: "Facilities residents can see and use.", icon: "star", subject: "name", fields: [f("name", "Amenity"), f("category", "Category"), f("location", "Location"), text("details", "Details")], columns: ["name", "category", "location"] },
  Notices: { module: "notices", title: "Notices", sub: "Published notices appear in the resident portal and to staff.", icon: "megaphone", subject: "subject", fields: [f("subject", "Subject"), f("category", "Category", { optional: true }), text("details", "Details")], columns: ["subject", "details"] },
  Expenses: { module: "expenses", title: "Expenses", sub: "Recorded expenses cannot be edited. Cancel one to correct it.", icon: "wallet", subject: "subject", fields: book("Paid to"), columns: ["category", "subject", "amount", "date", "paidTo"], money: ["amount"] },
  Income: { module: "income", title: "Other income", sub: "Money that does not come from a resident's invoice, such as parking or a shop rental.", icon: "plus", subject: "subject", fields: book("Received from"), columns: ["category", "subject", "amount", "date", "paidTo"], money: ["amount"] },
  "Move-outs": { module: "vacating", title: "Vacating & settlement", sub: "Approve a notice here, then prepare the final settlement.", icon: "exit", subject: "details", resident: "required", fields: [date("Proposed checkout"), text("details", "Reason")], columns: ["date", "details"] },
  Transfers: { module: "transfers", title: "Transfer requests", sub: "Approving a request moves the resident immediately if the bed is still free.", icon: "move", subject: "reason", create: false, fields: [f("room", "New room"), f("bed", "New bed"), text("reason", "Reason")], columns: ["room", "bed", "reason"] },
};
