export type Field = {
  key: string;
  label: string;
  type?: string;
  options?: string[];
};
export const moduleSpecs: Record<
  string,
  {
    endpoint: string;
    title: string;
    subtitle: string;
    fields: Field[];
    columns: string[];
  }
> = {
  Properties: {
    endpoint: "properties",
    title: "Properties & branches",
    subtitle: "Manage Hyderabad PG branches, locations and occupancy.",
    fields: [
      { key: "name", label: "Property name" },
      { key: "location", label: "Location" },
      {
        key: "gender",
        label: "Property type",
        options: ["Men", "Women", "Co-living"],
      },
    ],
    columns: ["name", "location", "gender"],
  },
  Rooms: {
    endpoint: "rooms",
    title: "Rooms & bed availability",
    subtitle: "See room capacity, pricing and live bed occupancy.",
    fields: [
      { key: "propertyId", label: "Property ID", type: "number" },
      { key: "number", label: "Room number" },
      { key: "floor", label: "Floor", type: "number" },
      { key: "capacity", label: "Beds", type: "number" },
      { key: "rent", label: "Monthly rent", type: "number" },
    ],
    columns: [
      "property",
      "number",
      "floor",
      "capacity",
      "occupied",
      "available",
      "rent",
    ],
  },
  Residents: {
    endpoint: "residents",
    title: "Residents",
    subtitle: "Resident profiles, admission status and room assignments.",
    fields: [
      { key: "name", label: "Full name" },
      { key: "phone", label: "Phone" },
      { key: "email", label: "Email", type: "email" },
      { key: "roomId", label: "Room ID", type: "number" },
      { key: "bed", label: "Bed", type: "number" },
      { key: "joinedOn", label: "Joining date", type: "date" },
      { key: "deposit", label: "Security deposit", type: "number" },
    ],
    columns: ["name", "phone", "room", "bed", "joinedOn", "status"],
  },
  Payments: {
    endpoint: "invoices",
    title: "Rent & payments",
    subtitle: "Invoices, outstanding balances and partial payment collection.",
    fields: [
      { key: "month", label: "Billing month", type: "month" },
      { key: "dueDate", label: "Due date", type: "date" },
    ],
    columns: ["resident", "month", "amount", "paid", "balance"],
  },
  Maintenance: {
    endpoint: "records/complaints",
    title: "Complaints & maintenance",
    subtitle: "Prioritize issues, assign staff and track resolution.",
    fields: [
      { key: "subject", label: "Complaint subject" },
      { key: "details", label: "Description", type: "textarea" },
      {
        key: "priority",
        label: "Priority",
        options: ["Low", "Medium", "High"],
      },
    ],
    columns: ["subject", "status", "createdAt"],
  },
  Food: {
    endpoint: "records/menu",
    title: "Food & mess",
    subtitle: "Publish weekly menus and collect meal feedback.",
    fields: [
      {
        key: "day",
        label: "Day",
        options: [
          "Monday",
          "Tuesday",
          "Wednesday",
          "Thursday",
          "Friday",
          "Saturday",
          "Sunday",
        ],
      },
      { key: "breakfast", label: "Breakfast" },
      { key: "lunch", label: "Lunch" },
      { key: "dinner", label: "Dinner" },
    ],
    columns: ["day", "breakfast", "lunch", "dinner", "status"],
  },
  Electricity: {
    endpoint: "records/electricity",
    title: "Electricity billing",
    subtitle: "Capture readings and calculate unit charges.",
    fields: [
      { key: "room", label: "Room" },
      { key: "previous", label: "Previous reading", type: "number" },
      { key: "current", label: "Current reading", type: "number" },
      { key: "rate", label: "Rate per unit", type: "number" },
      { key: "date", label: "Reading date", type: "date" },
    ],
    columns: ["room", "previous", "current", "rate", "status"],
  },
  "Move-outs": {
    endpoint: "records/vacating",
    title: "Vacating & settlement",
    subtitle: "Review notices, settle dues and release beds.",
    fields: [
      { key: "date", label: "Proposed checkout", type: "date" },
      { key: "details", label: "Reason", type: "textarea" },
    ],
    columns: ["date", "status", "details"],
  },
  Reports: {
    endpoint: "reports/summary",
    title: "Reports & exports",
    subtitle: "Review income, outstanding balances and occupancy summaries.",
    fields: [],
    columns: [
      "income",
      "outstanding",
      "invoices",
      "activeResidents",
      "properties",
    ],
  },
  Visitors: {
    endpoint: "records/visitors",
    title: "Visitors & security",
    subtitle: "Track resident visitors and entry/exit status.",
    fields: [
      { key: "name", label: "Visitor name" },
      { key: "resident", label: "Resident" },
      { key: "phone", label: "Phone" },
      { key: "date", label: "Visit date", type: "date" },
    ],
    columns: ["name", "resident", "phone", "date", "status"],
  },
  Laundry: {
    endpoint: "records/laundry",
    title: "Laundry tracking",
    subtitle: "Manage pickup, collection and delivery.",
    fields: [
      { key: "subject", label: "Laundry request" },
      { key: "date", label: "Pickup date", type: "date" },
      { key: "details", label: "Notes", type: "textarea" },
    ],
    columns: ["subject", "date", "status"],
  },
  Housekeeping: {
    endpoint: "records/housekeeping",
    title: "Housekeeping schedules",
    subtitle: "Assign cleaning tasks and monitor completion.",
    fields: [
      { key: "room", label: "Room or area" },
      { key: "subject", label: "Task" },
      { key: "assignee", label: "Assigned staff" },
      { key: "date", label: "Due date", type: "date" },
    ],
    columns: ["room", "subject", "assignee", "date", "status"],
  },
  Staff: {
    endpoint: "records/staff",
    title: "Staff management",
    subtitle: "Profiles, roles and salary records.",
    fields: [
      { key: "name", label: "Name" },
      { key: "role", label: "Role" },
      { key: "phone", label: "Phone" },
      { key: "salary", label: "Monthly salary", type: "number" },
    ],
    columns: ["name", "role", "phone", "salary", "status"],
  },
  Inventory: {
    endpoint: "records/inventory",
    title: "Inventory & assets",
    subtitle: "Track assets, quantities and maintenance state.",
    fields: [
      { key: "subject", label: "Asset" },
      { key: "category", label: "Category" },
      { key: "quantity", label: "Quantity", type: "number" },
      { key: "location", label: "Location" },
    ],
    columns: ["subject", "category", "quantity", "location", "status"],
  },
  Expenses: {
    endpoint: "records/expenses",
    title: "Expenses",
    subtitle: "Record and review category-wise operating expenses.",
    fields: [
      { key: "category", label: "Category" },
      { key: "subject", label: "Description" },
      { key: "amount", label: "Amount", type: "number" },
      { key: "date", label: "Date", type: "date" },
    ],
    columns: ["category", "subject", "amount", "date", "status"],
  },
  Bookings: {
    endpoint: "records/bookings",
    title: "Booking enquiries",
    subtitle: "Manage public enquiries and reservation status.",
    fields: [
      { key: "name", label: "Name" },
      { key: "phone", label: "Phone" },
      { key: "property", label: "Property" },
      {
        key: "sharing",
        label: "Sharing",
        options: ["Single", "Double", "Triple", "Four-sharing"],
      },
      { key: "date", label: "Move-in date", type: "date" },
    ],
    columns: ["name", "phone", "property", "sharing", "date", "status"],
  },
  Parcels: { endpoint: "records/parcels", title: "Parcel register", subtitle: "Register deliveries and confirm resident handover.", fields: [{ key: "courier", label: "Courier company" }, { key: "resident", label: "Resident" }, { key: "room", label: "Room" }, { key: "date", label: "Delivery date", type: "date" }, { key: "receivedBy", label: "Received by" }], columns: ["courier", "resident", "room", "date", "receivedBy", "status"] },
  Incidents: { endpoint: "records/incidents", title: "Incident management", subtitle: "Record and resolve property incidents with appropriate severity.", fields: [{ key: "category", label: "Category" }, { key: "location", label: "Location" }, { key: "severity", label: "Severity", options: ["Low", "Medium", "High", "Critical"] }, { key: "details", label: "Description", type: "textarea" }, { key: "date", label: "Date", type: "date" }], columns: ["category", "location", "severity", "date", "status"] },
  "Food ratings": { endpoint: "records/foodRatings", title: "Food ratings", subtitle: "Review meal quality and resident feedback.", fields: [{ key: "meal", label: "Meal", options: ["Breakfast", "Lunch", "Snacks", "Dinner"] }, { key: "rating", label: "Rating", type: "number" }, { key: "hygiene", label: "Hygiene rating", type: "number" }, { key: "comments", label: "Comments", type: "textarea" }, { key: "date", label: "Date", type: "date" }], columns: ["meal", "rating", "hygiene", "date", "status"] },
  Vendors: { endpoint: "records/vendors", title: "Vendor management", subtitle: "Maintain supplier contacts and service history.", fields: [{ key: "name", label: "Vendor name" }, { key: "category", label: "Service category" }, { key: "phone", label: "Phone" }, { key: "details", label: "Notes", type: "textarea" }], columns: ["name", "category", "phone", "status"] },
  Amenities: { endpoint: "records/amenities", title: "Amenities", subtitle: "Track property amenities and availability.", fields: [{ key: "name", label: "Amenity" }, { key: "category", label: "Category" }, { key: "location", label: "Location" }, { key: "details", label: "Details", type: "textarea" }], columns: ["name", "category", "location", "status"] },
};
