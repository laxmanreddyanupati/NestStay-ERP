import AxeBuilder from "@axe-core/playwright";
import { expect, test, type APIRequestContext, type Page } from "@playwright/test";
import { as, mail, platform, shot, signIn, signInPlatform, today, ui, workspace } from "./controls";

const OWNER = [
  ["Overview", "Floor plan", "Properties", "Rooms", "Residents"], ["Bookings", "Move-outs", "Transfers", "Daily Summary", "Photo library"], ["Payments", "Receipts", "Ledger", "Expenses", "Reports"], ["Dues follow-up", "Deposit register", "Maintenance", "Electricity", "Food"],
  ["Visitors", "Housekeeping", "Laundry", "Parcels", "Incidents"], ["Food ratings", "Staff", "Inventory", "Vendors", "Amenities"], ["Notices", "Account activation", "Staff access", "Automations", "Audit", "Security"],
  ["Bed board", "Vacancies", "Onboarding", "Import data"],
  ["Finance overview", "Billing", "Resident accounts", "Settlements"], ["Meters", "Income", "Cashbook"], ["Reconciliation", "Financial reports", "Online payments"],
  ["Work", "Servicing", "Kitchen", "Assets", "Operations reports"], ["Agreements", "Communications", "Integrations"],
  ["Analytics", "Setup guide", "Subscription", "Account", "Branding", "Support"],
];
const RESIDENT = [["Home", "Services", "My Room & Bed", "My Profile", "My Documents", "Announcements"], ["Rent & Payments", "Security Deposit", "Electricity Charges", "Weekly Food Menu", "Laundry Requests", "Housekeeping"], ["Visitor Requests", "Amenities", "Complaints", "Room Transfer Requests", "Vacating Requests", "Security"]];
// Colours fade between states. Without this, a check can catch one halfway.
test.use({ contextOptions: { reducedMotion: "reduce" } });

// At least one row on every screen, so tables, badges and row buttons are checked and not just empty states.
async function filled(request: APIRequestContext) {
  const owner = await workspace(request), { call } = owner, email = `res-${owner.id}@example.test`;
  const property = await call("POST", "properties", { name: "Palm Court Residency", location: "Madhapur, Hyderabad", gender: "Co-living" });
  const room = await call("POST", "rooms", { propertyId: property.id, number: "101", floor: 1, capacity: 4, rent: 6000, isAc: true, amenities: "Wi-Fi, Desk" });
  const resident = await call("POST", "residents", { name: "Asha Venkataraghavan", phone: "9123456780", email, roomId: room.id, bed: 1, joinedOn: today(-40), deposit: 10000, portalEnabled: true, expectedVacating: today(6) });
  await call("PUT", `rooms/${room.id}/beds/2`, { status: "Reserved", note: "Guest", previousStatus: "Available", previousNote: "" });
  await call("PUT", `rooms/${room.id}/beds/3`, { status: "Maintenance", note: "Frame", previousStatus: "Available", previousNote: "" });
  const invoice = (await call("GET", "invoices"))[0];
  await call("POST", "payments", { invoiceId: invoice.id, amount: 1500, method: "UPI", paidOn: today(), reference: "UTR 1" });
  const catalog: Record<string, { fields: string[]; statuses: string[] }> = await call("GET", "catalog");
  for (const [module, { fields }] of Object.entries(catalog)) {
    const data = Object.fromEntries(fields.filter((f) => !["subcategory", "assetId", "category"].includes(f) || module !== "complaints").filter((f) => !f.endsWith("Time")).map((f) => [f, { date: today(3), amount: "450", quantity: "2", previous: "100", current: "136", rate: "8", salary: "18000", priority: "High", severity: "High", roomId: String(room.id), bed: "4", day: "Monday", rating: "4", hygiene: "5" }[f] ?? "Sample entry"]));
    if (module === "expenses" || module === "income") data.date = today();
    const personal = ["vacating", "transfers", "electricity", "parcels", "laundry", "housekeeping", "complaints"].includes(module);
    const record = await call("POST", `records/${module}`, { data, propertyId: property.id, residentId: personal ? resident.id : null });
    if (["menu", "notices"].includes(module)) await call("PATCH", `records/${module}/${record.id}`, { status: "Published" });
  }
  await call("POST", "staff-access", { name: "Kiran", email: `k-${owner.id}@example.test`, temporaryPassword: "Temporary@123", role: "Warden" });
  for (const key of ["daily-summary", "maintenance-escalation"]) { await call("PUT", `automations/${key}`, { enabled: true, email: key === "daily-summary" }); await call("POST", `automations/${key}/run`); }
  // A published page, a registration waiting for review, a confirmed vacancy and a planned move.
  await call("PUT", `properties/${property.id}/profile`, { description: "Bright rooms close to the metro.", phone: "9876543210", address: "12 Lake Road", city: "Hyderabad", amenities: "Wi-Fi, Lift, Laundry", food: "All meals", checkInTime: "10:00", checkOutTime: "11:00", depositPolicy: "Two months", depositMonths: 2, slug: `palm-${owner.id}`, isPublished: true, faqs: [{ question: "Is there parking?", answer: "Yes, for two-wheelers." }] });
  const notice = (await call("GET", "records/vacating"))[0];
  await call("POST", `move-outs/${notice.id}/approve`, {});
  // A bill from a meter, a deposit deduction, a refund to approve and a settlement to approve.
  const meter = await call("POST", "meters", { propertyId: property.id, scope: "Room", roomId: room.id, name: "Room 101", rate: 9, startReading: 100, startOn: today(-30), sharing: "Days", fixedCharge: 0 });
  await call("POST", "meters/readings", { readings: [{ meterId: meter.id, readOn: today(-1), current: 160 }], acceptWarnings: true });
  await call("POST", "billing/charges", { residentId: resident.id, kind: "Food", description: "Guest meals", amount: 450, dueDate: today(5) });
  await call("POST", `deposits/${resident.id}/deduct`, { amount: 500, reason: "Broken lamp" });
  await call("POST", "settlements", { residentId: resident.id, checkoutOn: today(6), damages: [{ description: "Wall paint", amount: 800 }], charges: [], noticeCharge: null, allowOutstanding: true, note: null });
  // Something on every operations screen: an asset, a schedule, stock, a vendor bill, leave, an inspection and a recipe.
  const vendor = await call("POST", "vendors", { name: "CoolCare Services", category: "Air conditioning", phone: "9000012345", agreementFrom: today(-30), agreementUntil: today(20), propertyIds: [property.id] });
  const asset = await call("POST", "assets", { propertyId: property.id, name: "Split AC", category: "Air conditioner", roomId: room.id, cost: 32000, warrantyUntil: today(-5), amcUntil: today(12), amcVendorId: vendor.id });
  for (const [module, title] of [["servicing", "Clean the filters"], ["housekeeping", "Clean the corridor"]]) await call("POST", "schedules", { module, propertyId: property.id, title, nextOn: today(), frequency: "Weekly", assetId: module === "servicing" ? asset.id : null, checklist: ["Switch off", "Clean"] });
  await call("POST", "schedules/generate", { propertyId: property.id });
  const rice = await call("POST", "stock", { propertyId: property.id, name: "Rice grain", category: "Food", unit: "kg", minimum: 20, opening: 10, openingCost: 500, expiresOn: today(4) });
  await call("POST", "food/recipes", { dish: "Sample entry", servings: 10, items: [{ itemId: rice.itemId ?? rice.id, quantity: 1 }] });
  await call("POST", "food/plans", { propertyId: property.id, name: "Full board", meals: ["breakfast", "lunch", "dinner"], diet: "Veg", monthlyPrice: 3000 });
  const order = await call("POST", "work-orders", { vendorId: vendor.id, propertyId: property.id, title: "Refill the gas", estimatedCost: 1500, dueOn: today(2) });
  await call("POST", "vendor-bills", { vendorId: vendor.id, propertyId: property.id, number: "CC-1", amount: 1500, billedOn: today(), workOrderId: order.id });
  await call("POST", "inspections", { roomId: room.id, residentId: resident.id, kind: "Checkout", inspectedOn: today(), items: [{ item: "Cupboard", condition: "Damaged", note: "Door", charge: 700 }] });
  const invite = await call("POST", "onboarding", { propertyId: property.id, name: "Ila Sen", phone: "9000044444" });
  return { owner, email, property, site: `/#/stay/palm-${owner.id}`, join: "/#/join/" + invite.link.split("/#/join/")[1] };
}

function watch(page: Page) {
  const problems: string[] = [];
  page.on("console", (m) => { if (m.type() === "error") problems.push("console: " + m.text()); });
  page.on("pageerror", (e) => problems.push("error: " + e.message));
  page.on("response", (r) => { if (r.status() >= 400) problems.push(`${r.status()} ${r.url()}`); });
  return problems;
}
// Waits until every API request has been answered and drawn.
const waiting = new WeakMap<Page, Set<unknown>>();
async function settle(page: Page) {
  await expect.poll(() => waiting.get(page)?.size ?? 0, { intervals: [50] }).toBe(0);
  await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => setTimeout(done, 60))));
  await expect.poll(() => waiting.get(page)?.size ?? 0, { intervals: [50] }).toBe(0);
  await expect(page.locator(".skeleton, tr.loading")).toHaveCount(0);
}
test.beforeEach(({ page }) => {
  const open = new Set<unknown>();
  waiting.set(page, open);
  page.on("request", (r) => { if (r.url().includes("/api/")) open.add(r); });
  for (const event of ["requestfinished", "requestfailed"] as const) page.on(event as "requestfinished", (r) => open.delete(r));
});
const theme = (page: Page, dark: boolean) => page.evaluate((d) => { document.documentElement.dataset.theme = d ? "dark" : "light"; }, dark);

async function inspect(page: Page, name: string) {
  const found: string[] = [];
  const axe = async (label: string) => {
    const { violations } = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).analyze();
    for (const v of violations) found.push(`${name} [${label}] ${v.id}: ${v.nodes.slice(0, 3).map((n) => n.target.join(" ") + " " + (n.any[0]?.message ?? "")).join(" | ")}`);
  };
  const file = name.toLowerCase().replace(/\W+/g, "-");
  for (const width of [1440, 820, 390]) {
    await page.setViewportSize({ width, height: width === 390 ? 844 : 960 });
    const over = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth);
    if (over > 0) found.push(`${name} is ${over}px too wide at ${width}`);
    if (width !== 820) { await axe(`light ${width}`); await page.screenshot({ path: shot(`${file}-${width}`), fullPage: true }); }
  }
  await page.setViewportSize({ width: 1440, height: 960 });
  await theme(page, true);
  await axe("dark");
  await page.screenshot({ path: shot(file + "-dark") });
  await theme(page, false);
  return found;
}

for (const [index, pages] of OWNER.entries()) {
  test(`Owner screens are accessible and fit every width, part ${index + 1}`, async ({ page, request }) => {
    const { owner } = await filled(request), problems = watch(page), found: string[] = [];
    await signIn(page, owner.email);
    await expect(page.getByRole("heading", { name: "Owner overview" })).toBeVisible();
    for (const name of pages) {
      await ui(page).open(name);
      await settle(page);
      found.push(...(await inspect(page, name)));
    }
    expect([...found, ...problems]).toEqual([]);
  });
}

// The platform side, with a plan on sale, an invoice, a ticket and an enquiry, so that its lists have rows.
const PLATFORM_PAGES = [["Platform", "Businesses", "Platform analytics", "Subscription billing", "Plans"], ["Offers", "Tickets", "Platform news", "Enquiries", "System health"], ["Platform audit", "Team", "Platform settings"]];
async function busy(request: APIRequestContext) {
  const owner = await workspace(request), admin = await platform(request), key = `q-${owner.id}`;
  await owner.call("POST", "properties", { name: "Palm Court", location: "City", gender: "Women" });
  const plan = await admin("POST", "super-admin/plans", { key, name: `Plan ${owner.id}`, tagline: "For a growing property with a team", trialDays: 0, published: true, sortOrder: 60, forTenantId: null, version: null, terms: { plan: key, monthlyPrice: 1499, annualPrice: 14990, properties: 3, beds: 200, staff: 15, storageMb: 10240, notifications: 5000, automations: null, modules: ["bookings", "food", "laundry"], features: ["advanced-reports"], support: "Standard" } });
  await admin("POST", "super-admin/promos", { code: `Q${owner.id.toUpperCase()}`, description: "First month", kind: "Percent", value: 10, maxDiscount: 0, startsOn: null, expiresOn: null, maxRedemptions: 5, newCustomersOnly: true, referredOnly: false, planKeys: [], isActive: true });
  await admin("POST", "super-admin/announcements", { kind: "Maintenance", title: `Planned work ${owner.id}`, body: "NestStay will be slower for ten minutes.", audience: "All", targets: [], email: false, publishAt: null, expiresAt: null });
  const ticket = await owner.call("POST", "support", { subject: `Import question ${owner.id}`, category: "Data and import", priority: "Urgent", message: "Which columns are needed?" });
  await owner.call("POST", "subscription/order", { planId: plan.id, cycle: "Monthly", promoCode: null, expectedTotal: 1499 });
  return { owner, admin, ticket };
}
for (const [index, pages] of PLATFORM_PAGES.entries()) {
  test(`Platform screens are accessible and fit every width, part ${index + 1}`, async ({ page, request }) => {
    test.setTimeout(90_000);
    await busy(request);
    const found: string[] = [];
    await signInPlatform(page);
    await expect(page.getByRole("heading", { name: "Platform overview" })).toBeVisible();
    const problems = watch(page);
    for (const name of pages) {
      await ui(page).open(name);
      await settle(page);
      found.push(...(await inspect(page, "Platform " + name)));
    }
    expect([...found, ...problems]).toEqual([]);
  });
}
test("The website, subscription tabs and platform windows are accessible", async ({ page, browser, request, baseURL }) => {
  test.setTimeout(120_000);
  const { owner } = await busy(request), found: string[] = [], { open, button } = ui(page);
  await page.goto("/#/welcome");
  await expect(page.locator(".plans .plan").first()).toBeVisible();
  await settle(page);
  found.push(...(await inspect(page, "Website")));
  await signIn(page, owner.email);
  await open("Subscription");
  for (const tab of ["Usage", "Invoices", "History"]) { await button(tab).click(); await settle(page); found.push(...(await inspect(page, "Subscription " + tab))); }
  await open("Support");
  await button(`Open ticket: Import question ${owner.id}`).click();
  await settle(page);
  found.push(...(await inspect(page, "Support ticket")));
  const office = await (await browser.newContext({ baseURL, reducedMotion: "reduce" })).newPage(), o = ui(office);
  waiting.set(office, new Set());
  await signInPlatform(office);
  await o.open("Businesses");
  await office.getByRole("searchbox").fill(owner.id);
  await office.getByRole("button", { name: `Open Workspace ${owner.id}` }).click();
  const drawer = office.getByRole("dialog");
  for (const tab of ["Account", "Usage", "Billing", "History"]) { await drawer.getByRole("button", { name: tab, exact: true }).click(); await settle(office); found.push(...(await inspect(office, "Business " + tab))); }
  await office.reload();
  await o.open("Tickets");
  await office.getByRole("searchbox").fill(owner.id);
  await office.getByRole("button", { name: `Open ticket: Import question ${owner.id}` }).click();
  await expect(drawer.locator(".thread")).toBeVisible();
  found.push(...(await inspect(office, "Desk ticket")));
  await office.reload();
  await o.open("Plans");
  await o.button("New plan").click();
  found.push(...(await inspect(office, "Plan form")));
  await office.context().close();
  expect(found).toEqual([]);
});

for (const [index, pages] of RESIDENT.entries()) {
  test(`Resident screens are accessible and fit every width, part ${index + 1}`, async ({ page, request }) => {
    const { email } = await filled(request), found: string[] = [];
    const temporary = (await mail(request, email))[0].text.match(/Temporary password: (\S+)/)![1];
    await (await as(request, email, temporary))("POST", "auth/change-password", { currentPassword: temporary, newPassword: "Resident@12345" });
    const problems = watch(page);
    await signIn(page, email, "Resident@12345", true);
    for (const name of pages) {
      await ui(page).open(name);
      await settle(page);
      found.push(...(await inspect(page, "Resident " + name)));
    }
    expect([...found, ...problems]).toEqual([]);
  });
}

test("Sign-in and the public page are accessible", async ({ page, request }) => {
  const { owner } = await filled(request), { button, open } = ui(page), found: string[] = [];
  await page.goto("/");
  found.push(...(await inspect(page, "Sign in")));
  for (const mode of ["Sign up as PG owner", "Forgot password?"]) { await button(mode).click(); found.push(...(await inspect(page, mode))); await button("Back to sign in").click(); }
  await button("Resident Login").click();
  await expect(button("Sign in with mobile OTP")).toBeVisible();
  found.push(...(await inspect(page, "Resident sign in")));
  for (const mode of ["Sign in with mobile OTP", "Request access"]) { await button(mode).click(); found.push(...(await inspect(page, "Resident " + mode))); await button("Back to sign in").click(); }
  await signIn(page, owner.email);
  await open("Properties");
  await page.goto((await page.locator(".public-link a").getAttribute("href"))!);
  await page.reload();
  await expect(page.getByRole("heading", { name: "Send an enquiry" })).toBeVisible();
  found.push(...(await inspect(page, "Public page")));
  expect(found).toEqual([]);
});

test("Everyday dialogs are accessible", async ({ page, request }) => {
  // These windows were changed but not saved, so Escape asks first.
  page.on("dialog", (d) => d.accept());
  const { owner } = await filled(request), { button, open, act } = ui(page), found: string[] = [];
  await signIn(page, owner.email);
  const dialogs: [string, () => Promise<void>][] = [
    ["Manage login", async () => { await open("Residents"); await act("Asha", "Manage login"); await page.getByLabel("Account action").selectOption("Activate or reset"); }],
    ["Admission", async () => { await open("Residents"); await button("Add resident").click(); await page.getByLabel("Enable resident login").check(); }], ["Resident details", async () => { await open("Residents"); await act("Asha", "Details"); }], ["Checkout", async () => { await open("Residents"); await act("Asha", "Checkout"); }],
    ["Collect rent", async () => { await open("Payments"); await act("Asha", "Collect"); }], ["Maintenance request", async () => { await open("Maintenance"); await act("Sample", "Details"); }], ["Floor plan bed", async () => { await open("Floor plan"); await page.getByRole("button", { name: /^Room 101, bed 1, Occupied/ }).click(); }],
  ];
  for (const [name, show] of dialogs) {
    await show();
    await expect(page.getByRole("dialog")).toBeVisible();
    await settle(page);
    found.push(...(await inspect(page, name)));
    await page.keyboard.press("Escape");
    await expect(page.getByRole("dialog")).toHaveCount(0);
  }
  expect(found).toEqual([]);
});

for (const part of ["Work and asset", "Stock and vendor", "Staff and kitchen"]) test(`${part} views and dialogs are accessible`, async ({ page, request }) => {
  test.setTimeout(120_000);
  page.setDefaultTimeout(12_000);
  const { owner } = await filled(request), { button, open, act } = ui(page), found: string[] = [];
  await signIn(page, owner.email);
  const views: [string, string[]][] = part.startsWith("Work") ? [["Servicing", ["Calendar", "Schedules"]], ["Assets", ["Room inspections"]], ["Work", ["All open"]]] : part.startsWith("Stock") ? [["Inventory", ["Movements", "Earlier register"]], ["Vendors", ["Work orders", "Bills"]], ["Visitors", ["All visits"]]] : [["Staff", ["Attendance", "Leave", "Shifts", "Salaries"]], ["Kitchen", ["Serving", "Recipes", "Meal plans"]]];
  for (const [name, tabs] of views) { await open(name); for (const tab of tabs) { await button(tab).click(); await settle(page); found.push(...(await inspect(page, `${name}, ${tab}`))); } }
  const dialogs: [string, () => Promise<void>][] = part.startsWith("Work") ? [
    ["New task", async () => { await open("Work"); await button("New task").click(); }], ["Task", async () => { await open("Servicing"); await act("Clean the filters", "Open"); }], ["New schedule", async () => { await open("Servicing"); await button("Schedules").click(); await button("New schedule").click(); }], ["Asset", async () => { await open("Assets"); await page.getByRole("button", { name: /^Open Split AC/ }).click(); await button("Report condition or repair").click(); }],
    ["New asset", async () => { await open("Assets"); await button("Add new").click(); }], ["New inspection", async () => { await open("Assets"); await button("Room inspections").click(); await button("New inspection").click(); }], ["Laundry task", async () => { await open("Laundry"); await act("Sample", "Details"); await button("Count clothes").click(); }],
  ] : part.startsWith("Stock") ? [
    ["New supply", async () => { await open("Inventory"); await button("Add new").click(); }], ["Purchase", async () => { await open("Inventory"); await act("Rice", "Buy"); }], ["Use stock", async () => { await open("Inventory"); await act("Rice", "Use"); }], ["Vendor", async () => { await open("Vendors"); await act("CoolCare", "Open"); }], ["New vendor", async () => { await open("Vendors"); await button("Add new").click(); }],
    ["Work order", async () => { await open("Vendors"); await button("Work orders").click(); await act("Refill", "Open"); }], ["Vendor bill", async () => { await open("Vendors"); await button("Bills").click(); await act("CC-1", "Open"); }], ["New visitor", async () => { await open("Visitors"); await button("Add new").click(); }], ["Visiting rules", async () => { await open("Visitors"); await button("Visiting rules").click(); }],
  ] : [
    ["Staff member", async () => { await open("Staff"); await act("Sample", "Details"); }], ["New staff member", async () => { await open("Staff"); await button("Add new").click(); }], ["Salary", async () => { await open("Staff"); await button("Salaries").click(); await button("Record salary for Sample entry").click(); }], ["Meal rules", async () => { await open("Kitchen"); await button("Meal rules").click(); }], ["Recipe", async () => { await open("Kitchen"); await button("Recipes").click(); await button("New recipe").click(); }], ["Meal plan", async () => { await open("Kitchen"); await button("Meal plans").click(); await button("Residents on Full board").click(); }],
  ];
  for (const [name, show] of dialogs) {
    await show();
    await expect(page.getByRole("dialog")).toBeVisible();
    await settle(page);
    found.push(...(await inspect(page, name)));
    await page.keyboard.press("Escape");
    await expect(page.getByRole("dialog")).toHaveCount(0);
  }
  expect(found).toEqual([]);
});

for (const part of ["Payment and deposit dialogs", "Settlement, meter and expense dialogs", "Billing and refund tabs", "Meter and reconciliation tabs"]) test(`${part} are accessible`, async ({ page, request }) => {
  // These windows were changed but not saved, so Escape asks first.
  page.on("dialog", (d) => d.accept());
  page.setDefaultTimeout(12_000);
  const { owner } = await filled(request), { button, open, act } = ui(page), found: string[] = [];
  await signIn(page, owner.email);
  const views: [string, string[]][] = part.startsWith("Billing") ? [["Billing", ["Services and discounts", "Billing rules"]], ["Receipts", ["By invoice"]], ["Settlements", ["Refunds"]]] : part.startsWith("Meter") ? [["Meters", ["Readings", "Bill residents"]], ["Reconciliation", ["Payments to check", "Online", "Summary"]]] : [];
  for (const [name, tabs] of views) {
    await open(name);
    for (const tab of tabs) { await button(tab).click(); await settle(page); found.push(...(await inspect(page, `${name}, ${tab}`))); }
  }
  const account = async (tab?: string) => { await open("Resident accounts"); await act("Asha", "Open account"); if (tab) await button(tab).click(); };
  const dialogs: [string, () => Promise<void>][] = views.length ? [] : part.startsWith("Payment") ? [
    ["Record payment", async () => { await open("Payments"); await button("Record payment").click(); await page.locator("#editor [name=residentId]").selectOption({ index: 1 }); await page.getByLabel("Choose which invoices this pays").check(); }],
    ["Invoice", async () => { await open("Payments"); await act("Asha", "Details"); await button("Cancel invoice").click(); }], ["Receipt", async () => { await open("Receipts"); await act("Asha", "Details"); await button("Reverse this receipt").click(); }],
    ["Account", () => account()], ["Deposit", async () => { await account("Deposit"); await button("Collect deposit").click(); }], ["Rent plan", () => account("Rent plan")],
  ] : [
    ["New settlement", async () => { await open("Settlements"); await button("Prepare a settlement").click(); await button("Add damage").click(); }], ["Settlement", async () => { await open("Settlements"); await button("Open").click(); }],
    ["Add a meter", async () => { await open("Meters"); await button("Add meter").click(); }], ["Enter readings", async () => { await open("Meters"); await button("Enter readings").click(); await page.getByLabel("New reading for Room 101").fill("150"); await button("Check readings").click(); }], ["Reading", async () => { await open("Meters"); await button("Readings").click(); await button("Details").click(); }],
    ["Expense", async () => { await open("Expenses"); await button("Details").click(); }], ["Recurring expenses", async () => { await open("Expenses"); await button("Recurring expenses").click(); }], ["Charge", async () => { await open("Billing"); await button("Charge a resident").click(); }],
  ];
  for (const [name, show] of dialogs) {
    await show();
    await expect(page.getByRole("dialog")).toBeVisible();
    await settle(page);
    found.push(...(await inspect(page, name)));
    await page.keyboard.press("Escape");
    await expect(page.getByRole("dialog")).toHaveCount(0);
  }
  expect(found).toEqual([]);
});

for (const part of ["Public pages", "Property and booking dialogs", "Resident and registration dialogs"]) test(`${part} are accessible`, async ({ page, request }) => {
  page.setDefaultTimeout(12_000);
  const { owner, site, join } = await filled(request), { button, open, act } = ui(page), found: string[] = [];
  if (part === "Public pages") for (const [name, address, heading] of [["Property site", site, "Palm Court Residency"], ["Registration", join, "Register at Palm Court Residency"]]) {
    await page.goto(address);
    await expect(page.getByRole("heading", { name: heading })).toBeVisible();
    await settle(page);
    found.push(...(await inspect(page, name)));
  }
  if (part === "Public pages") { expect(found).toEqual([]); return; }
  await signIn(page, owner.email);
  const property = part.startsWith("Property");
  const dialogs: [string, () => Promise<void>][] = property ? [
    ["Setup wizard", async () => { await open("Properties"); await act("Palm Court", "Set up"); await page.getByRole("button", { name: /^Policies/ }).click(); }], ["Property summary", async () => { await open("Properties"); await act("Palm Court", "Summary"); }], ["Bulk changes", async () => { await open("Rooms"); await button("Bulk changes").click(); }],
    ["Booking details", async () => { await open("Bookings"); await act("Sample", "Details"); }], ["New enquiry", async () => { await open("Bookings"); await button("Add new").click(); }],
  ] : [
    ["Registration review", async () => { await open("Onboarding"); await button("Open Ila Sen").click(); }], ["Invite", async () => { await open("Onboarding"); await button("Invite someone").click(); }],
    ["Plan a transfer", async () => { await open("Transfers"); await button("Plan a transfer").click(); }], ["Notice", async () => { await open("Move-outs"); await act("Asha", "Details"); }], ["Room beds", async () => { await open("Bed board"); await button("Room 101 details").click(); }],
  ];
  for (const [name, show] of dialogs) {
    await show();
    await expect(page.getByRole("dialog")).toBeVisible();
    await settle(page);
    found.push(...(await inspect(page, name)));
    await page.keyboard.press("Escape");
    await expect(page.getByRole("dialog")).toHaveCount(0);
  }
  if (property) for (const view of ["Board", "Waiting list", "Report"]) { await open("Bookings"); await button(view).click(); await settle(page); found.push(...(await inspect(page, "Bookings " + view))); }
  else { await open("Onboarding"); await button("Required documents").click(); await settle(page); found.push(...(await inspect(page, "Document rules"))); }
  expect(found).toEqual([]);
});

for (const third of [0, 1, 2]) test(`Every screen explains a failure and recovers with Retry, part ${third + 1}`, async ({ page, request }) => {
  const { owner } = await filled(request), { open } = ui(page);
  await signIn(page, owner.email);
  await expect(page.getByRole("heading", { name: "Owner overview" })).toBeVisible();
  await settle(page);
  const wrong: string[] = [];
  for (const name of OWNER.flat().filter((_, i) => i % 3 === third)) {
    await page.route("**/api/**", (route) => route.fulfill({ status: 500, contentType: "application/problem+json", body: '{"message":"Simulated failure"}' }));
    await open(name);
    const alert = page.locator("#content").getByRole("alert").filter({ hasText: "Simulated failure" }).first();
    if (!(await alert.waitFor({ timeout: 5000 }).then(() => true, () => false))) { wrong.push(`${name}: no error shown`); await page.unroute("**/api/**"); continue; }
    await page.unroute("**/api/**");
    const retry = page.locator("#content").getByRole("button", { name: "Retry", exact: true });
    for (let i = 0; i < 6 && (await retry.count()); i++) { await retry.first().click(); await settle(page); }
    if (await page.locator("#content").getByText("Simulated failure").count()) wrong.push(`${name}: did not recover`);
  }
  expect(wrong).toEqual([]);
});

test("A new workspace shows helpful empty screens", async ({ page, request }) => {
  const owner = await workspace(request), { open } = ui(page), problems = watch(page), wrong: string[] = [];
  await signIn(page, owner.email);
  for (const name of OWNER.flat().filter((n) => !["Reports", "Daily Summary", "Automations", "Security", "Audit", "Online payments", "Integrations", "Setup guide", "Subscription", "Account", "Branding"].includes(n))) {
    await open(name);
    await settle(page);
    if (!(await page.locator("#content .empty").count())) wrong.push(name);
  }
  expect([...wrong, ...problems]).toEqual([]);
});

test("Screens ask for each thing once and an idle screen asks for nothing", async ({ page, request }) => {
  // Every owner screen, then fifteen idle seconds.
  test.setTimeout(120_000);
  const { owner } = await filled(request), { open } = ui(page);
  let calls: string[] = [];
  page.on("request", (r) => { if (r.url().includes("/api/") && r.method() !== "OPTIONS") calls.push(r.url().split("/api/")[1]); });
  await signIn(page, owner.email);
  await expect(page.getByRole("heading", { name: "Smart Action Center" })).toBeVisible();
  await settle(page);
  const load = calls.filter((c) => !c.startsWith("auth/login") && !c.startsWith("auth/otp"));
  expect(load).toHaveLength(new Set(load).size);
  // Who I am, what I may use, my properties, the figures and the badge.
  expect(load.length).toBeLessThanOrEqual(5);
  const repeated: string[] = [];
  for (const name of OWNER.flat()) {
    calls = [];
    await open(name);
    await settle(page);
    if (calls.length !== new Set(calls).size) repeated.push(`${name}: ${calls.join(", ")}`);
  }
  expect(repeated).toEqual([]);
  await open("Overview");
  await settle(page);
  calls = [];
  await page.waitForTimeout(15_000);
  expect(calls).toEqual([]);
});

test("The app works from the keyboard", async ({ page, request }) => {
  const { owner } = await filled(request), { button, open } = ui(page);
  await signIn(page, owner.email);
  await open("Residents");
  await button("Add resident").focus();
  await page.keyboard.press("Enter");
  await expect(page.getByRole("dialog")).toBeVisible();
  for (let i = 0; i < 30; i++) { await page.keyboard.press("Tab"); expect(await page.evaluate(() => !document.activeElement || document.activeElement === document.body || !!document.activeElement.closest("dialog"))).toBe(true); }
  await page.keyboard.press("Escape");
  await expect(button("Add resident")).toBeFocused();
  await page.reload();
  await expect(page.getByRole("heading", { name: "Owner overview" })).toBeVisible();
  await page.keyboard.press("Tab");
  await expect(page.getByRole("link", { name: "Skip to content" })).toBeFocused();
  await page.setViewportSize({ width: 390, height: 844 });
  await button("Open menu").click();
  await page.keyboard.press("Escape");
  await expect(page.locator(".sidebar")).not.toHaveClass(/open/);
});
