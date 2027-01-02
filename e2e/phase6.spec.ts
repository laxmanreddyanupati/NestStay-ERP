import { expect, test, type APIRequestContext, type Page } from "@playwright/test";
import { API, as, mail, PASSWORD, platform, provider, shot, signIn, signInPlatform, today, totp, ui, unique, workspace } from "./controls";

const BANK = process.env.E2E_BANK!;
type Call = Awaited<ReturnType<typeof as>>;
const LIMITS = { properties: 3, beds: 200, staff: 15, storageMb: 10240, notifications: 5000, automations: null };
// A plan of this test's own, so tests that run together do not change each other's prices.
async function plan(admin: Call, id: string, change: object = {}, published = true) {
  return admin("POST", "super-admin/plans", { key: `p-${id}`, name: `Plan ${id}`, tagline: "For this test", trialDays: 0, published, sortOrder: 60, forTenantId: null, version: null,
    terms: { plan: `Plan ${id}`, monthlyPrice: 1000, annualPrice: 10000, ...LIMITS, modules: ["bookings", "website", "food"], features: ["advanced-automation", "advanced-reports", "white-label"], support: "Standard", ...change } });
}
async function business(admin: Call, name: string): Promise<{ id: number }> { const list = await admin("GET", `super-admin/businesses?search=${encodeURIComponent(name)}`); return (list.items ?? list)[0]; }

test("A visitor reads about NestStay, starts a trial and is guided to a working dashboard", async ({ page, request }) => {
  test.setTimeout(120_000);
  const id = unique(), email = `trial-${id}@example.test`, { button, open } = ui(page);
  await page.goto("/#/welcome");
  await expect(page.getByRole("heading", { level: 1 })).toContainText("Run the house");
  await expect(page.locator(".plans .plan").filter({ hasText: "Free trial" })).toContainText("14 days");
  await page.locator(".web-hero").getByRole("link", { name: "Start 14 days free" }).click();

  for (const [label, value] of [["Full name", "Nila Rao"], ["PG or business name", `Lotus ${id}`], ["Email", email], ["Password", PASSWORD], ["Confirm password", PASSWORD]]) await page.getByLabel(label, { exact: true }).fill(value);
  await button("Sign up").click();
  await expect(page.getByRole("status").filter({ hasText: "Check your inbox" })).toBeVisible();
  await expect.poll(async () => (await mail(request, email)).length).toBeGreaterThan(0);
  await page.goto((await mail(request, email))[0].text.match(/https?:\/\/[^\s]+#signup=[^\s]+/)![0]);
  await page.getByLabel("Password", { exact: true }).fill(PASSWORD);
  await page.getByLabel("Confirm password", { exact: true }).fill(PASSWORD);
  await button("Confirm workspace").click();
  await page.getByLabel("Password", { exact: true }).fill(PASSWORD);
  await button("Sign in").click();

  // Each step is done by the real screen, and the guide notices it.
  await expect(page.getByRole("heading", { name: "Setup guide" })).toBeVisible();
  await page.screenshot({ path: shot("phase6-setup"), fullPage: true });
  await page.getByLabel("Mobile number", { exact: true }).first().fill("9876501234");
  await page.getByLabel("City", { exact: true }).fill("Hyderabad");
  await button("Save and continue").click();
  const steps = page.getByRole("navigation", { name: "Setup steps" });
  await expect(steps.getByRole("button", { name: /Your business/ })).toContainText("Done");

  const owner = await as(request, email);
  const property = await owner("POST", "properties", { name: "Lotus House", location: "City", gender: "Women" });
  await owner("POST", "rooms", { propertyId: property.id, number: "1", floor: 1, capacity: 2, rent: 6000, isAc: false });
  await page.reload();
  await open("Setup guide");
  for (const step of ["First property", "Rooms and beds"]) await expect(steps.getByRole("button", { name: new RegExp(step) })).toContainText("Done");

  // The trial is visible, with its limits and its end.
  await open("Subscription");
  await expect(page.locator(".card.highlight")).toContainText("Free trial");
  await expect(page.locator(".card.highlight")).toContainText("14 days left");
  await button("Usage").click();
  await expect(page.locator(".meters")).toContainText("Properties");
  await page.screenshot({ path: shot("phase6-usage"), fullPage: true });
});

test("The demo form reaches the platform team", async ({ page, browser, request, baseURL }) => {
  const id = unique(), { button } = ui(page);
  await page.goto("/#/welcome");
  await page.locator(".web-hero").getByRole("button", { name: "Request a demo" }).click();
  await page.getByLabel("Your name").fill(`Visitor ${id}`);
  await page.getByLabel("Email", { exact: true }).fill(`visitor-${id}@example.test`);
  await page.getByLabel("Number of beds").fill("60");
  await page.getByLabel("What would you like to see?").fill("Rent and the bed board");
  await page.waitForTimeout(3000); // A form sent faster than a person can type is treated as a robot.
  await page.locator("form").getByRole("button", { name: "Request a demo" }).click();
  await expect(page.getByRole("status").filter({ hasText: /thank/i })).toBeVisible();

  const admin = await browser.newPage({ baseURL });
  await signInPlatform(admin);
  await ui(admin).open("Enquiries");
  const row = admin.locator("tbody tr").filter({ hasText: `Visitor ${id}` });
  await expect(row).toContainText("60");
  await row.getByRole("button").click();
  await admin.getByLabel("Status", { exact: true }).last().selectOption("Contacted");
  await admin.getByRole("dialog").getByRole("button", { name: "Save" }).click();
  await expect(row).toContainText("Contacted");
  await admin.close();
});

test("A new platform team member must set up two-step verification and sees only their part", async ({ page, request }) => {
  const admin = await platform(request), id = unique(), email = `helper-${id}@example.test`, { button } = ui(page);
  await admin("POST", "super-admin/team", { name: "Helper", email, temporaryPassword: "Temporary@123", permissions: ["support"] });
  await signIn(page, email, "Temporary@123");
  await page.getByLabel("Temporary password", { exact: true }).fill("Temporary@123");
  await page.getByLabel("New password", { exact: true }).fill(PASSWORD);
  await page.getByLabel("Confirm password", { exact: true }).fill(PASSWORD);
  await page.locator("form button[type=submit]").click();
  // Nothing opens yet, on the screen or behind it.
  await expect(page.getByRole("heading", { name: "Set up two-step verification" })).toBeVisible();
  await expect(page.locator("nav")).toHaveCount(0);
  const early = await request.post(API + "auth/login", { data: { email, password: PASSWORD } });
  expect((await request.get(API + "super-admin/tickets", { headers: { Authorization: `Bearer ${(await early.json()).accessToken}` } })).status()).toBe(403);
  await page.getByLabel("Your password").fill(PASSWORD);
  await button("Set up authenticator").click();
  const key = (await page.locator(".setup-key").textContent())!;
  await page.screenshot({ path: shot("phase6-two-step"), fullPage: true });
  await page.getByLabel("6 digit code").fill(totp(key));
  await button("Turn on").click();
  await button("I have saved them").click();
  await expect(page.locator("nav").getByRole("button")).toHaveText(["Tickets", "Security"]);
  const helper = await request.post(API + "auth/login", { data: { email, password: PASSWORD, code: totp(key) } }), headers = { Authorization: `Bearer ${(await helper.json()).accessToken}` };
  expect((await request.get(API + "super-admin/tickets", { headers })).status()).toBe(200);
  for (const path of ["super-admin/businesses", "super-admin/plans", "super-admin/team", "super-admin/invoices"]) expect((await request.get(API + path, { headers })).status(), path).toBe(403);
});

test("The platform sells a plan, an owner buys it, and resident money is untouched", async ({ page, browser, request, baseURL }) => {
  test.setTimeout(150_000);
  const owner = await workspace(request), name = `Workspace ${owner.id}`, planName = `Gold ${owner.id}`, { open, button } = ui(page);
  const property = await owner.call("POST", "properties", { name: "Lakeside", location: "City", gender: "Women" });
  const room = await owner.call("POST", "rooms", { propertyId: property.id, number: "1", floor: 1, capacity: 2, rent: 5000, isAc: false });
  await owner.call("POST", "residents", { name: "Mira Rao", phone: "9123456780", roomId: room.id, bed: 1, joinedOn: today(), deposit: 0 });
  const rent = JSON.stringify(await owner.call("GET", "invoices"));

  // The platform administrator writes the plan and a code.
  const office = await browser.newPage({ baseURL }), o = ui(office);
  await signInPlatform(office);
  await expect(office.getByRole("heading", { name: "Platform overview" })).toBeVisible();
  await office.screenshot({ path: shot("phase6-platform"), fullPage: true });
  await o.open("Plans");
  await o.button("New plan").click();
  const form = office.getByRole("dialog");
  for (const [label, value] of [["Name", planName], ["Short key", `gold-${owner.id}`], ["Price a month", "1500"], ["Price a year", "15000"], ["Properties", "5"], ["Beds", "300"], ["Staff accounts", "20"]]) await form.getByRole("textbox", { name: new RegExp(`^${label}`) }).or(form.getByRole("spinbutton", { name: new RegExp(`^${label}`) })).fill(value);
  await form.getByLabel("Published").check();
  await form.getByRole("button", { name: "Save plan" }).click();
  await expect(office.locator(".plan").filter({ hasText: planName })).toContainText("Published");
  await office.screenshot({ path: shot("phase6-plans"), fullPage: true });
  await o.open("Offers");
  await o.button("New code").click();
  await form.getByLabel("Code", { exact: true }).fill(`TEN${owner.id.toUpperCase()}`);
  await form.getByLabel("Value").fill("10");
  await form.getByRole("button", { name: "Save code" }).click();
  await expect(office.locator("tbody")).toContainText(`TEN${owner.id.toUpperCase()}`);

  // The owner chooses it and pays at the stand-in provider. A forged answer from the browser counts for nothing.
  await provider(page, request);
  await signIn(page, owner.email);
  await open("Subscription");
  await button(`Choose ${planName}`).click();
  const order = page.getByRole("dialog");
  await expect(order.locator(".sum .total")).toContainText("1,500");
  await order.getByLabel("Promo code").fill(`ten${owner.id}`);
  await order.getByRole("button", { name: "Apply code" }).click();
  await expect(order.locator(".sum .total")).toContainText("1,350");
  await page.screenshot({ path: shot("phase6-order") });
  await order.getByRole("button", { name: "Create invoice" }).click();
  await button("Pay ₹1,350").click();
  await button("Bank: forged").click();
  await expect(page.getByRole("alert")).toBeVisible();
  expect((await owner.call("GET", "subscription")).status).toBe("Trialing");
  await button("Pay ₹1,350").click();
  await button("Bank: approve").click();
  await expect(page.getByRole("status").filter({ hasText: "is paid and your plan is active" })).toBeVisible();
  const receipt = page.waitForEvent("download");
  await page.getByRole("button", { name: /Download receipt for/ }).click();
  expect((await receipt).suggestedFilename()).toContain("receipt");
  await page.screenshot({ path: shot("phase6-invoices"), fullPage: true });
  await button("Your plan").click();
  await expect(page.locator(".card.highlight")).toContainText(planName);
  await expect(page.locator(".card.highlight")).toContainText("Active");
  expect(JSON.stringify(await owner.call("GET", "invoices"))).toBe(rent);

  // The platform sees its own revenue, and nothing of the rent.
  await o.open("Subscription billing");
  await expect(office.locator("tbody tr").filter({ hasText: name })).toContainText("1,350");
  await o.open("Platform analytics");
  await expect(office.getByText("Monthly recurring revenue", { exact: true }).first()).toBeVisible();
  await office.screenshot({ path: shot("phase6-platform-analytics"), fullPage: true });
  await office.close();
});

test("A ticket goes from the owner to the support team and back, and notes stay inside", async ({ page, browser, request, baseURL }) => {
  const owner = await workspace(request), subject = `Cannot import ${owner.id}`, { open, button } = ui(page);
  await signIn(page, owner.email);
  await open("Support");
  await button("New ticket").click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Subject").fill(subject);
  await dialog.getByLabel("What happened?").fill("The file is refused.");
  await dialog.getByLabel("Files").setInputFiles({ name: "error.pdf", mimeType: "application/pdf", buffer: Buffer.from("%PDF-1.4\n%%EOF") });
  await dialog.getByRole("button", { name: "Send" }).click();
  await expect(page.locator(".thread")).toContainText("The file is refused.");
  await expect(page.locator(".thread").getByRole("button", { name: "error.pdf" })).toBeVisible();

  const office = await browser.newPage({ baseURL }), desk = office.getByRole("dialog");
  await signInPlatform(office);
  await ui(office).open("Tickets");
  await office.getByRole("searchbox").fill(owner.id);
  await office.getByRole("button", { name: `Open ticket: ${subject}` }).click();
  const say = async (text: string, kind: string) => { await desk.getByLabel("Message").fill(text); await desk.getByLabel("Send as").selectOption(kind); await desk.getByRole("button", { name: "Send", exact: true }).click(); await expect(desk.locator(".thread")).toContainText(text); };
  await say("Looks like an old template", "internal");
  await say("Please use the new template and tell us if it works.", "waiting");
  await office.screenshot({ path: shot("phase6-ticket-desk") });
  await expect(desk.locator(".details")).toContainText("Waiting for customer");

  await page.reload();
  await open("Support");
  await button(`Open ticket: ${subject}`).click();
  await expect(page.locator(".thread")).toContainText("Please use the new template");
  await expect(page.locator("body")).not.toContainText("old template");
  await dialog.getByLabel("Reply").fill("It works now.");
  await dialog.getByRole("button", { name: "Send reply" }).click();
  await expect(page.locator(".thread")).toContainText("It works now.");
  await button("Close ticket").click();
  await dialog.getByLabel("How did we do?").selectOption("5");
  await button("Send rating").click();
  await expect(dialog).toContainText("You rated this 5 out of 5");
  await page.screenshot({ path: shot("phase6-ticket") });
  await office.close();
});

test("An owner's own brand reaches the resident portal and the public page", async ({ page, browser, request, baseURL }) => {
  test.setTimeout(120_000);
  const owner = await workspace(request), admin = await platform(request), { open, button } = ui(page), email = `res-${owner.id}@example.test`;
  const property = await owner.call("POST", "properties", { name: "Lakeside", location: "City", gender: "Women" });
  const room = await owner.call("POST", "rooms", { propertyId: property.id, number: "1", floor: 1, capacity: 2, rent: 5000, isAc: false });
  await owner.call("POST", "residents", { name: "Mira Rao", phone: "9123456780", email, roomId: room.id, bed: 1, joinedOn: today(), deposit: 0, portalEnabled: true });
  await owner.call("PUT", `properties/${property.id}/profile`, { description: "Quiet rooms.", phone: "9876543210", address: "12 Lake Road", city: "Hyderabad", amenities: "Wi-Fi", food: "", checkInTime: "10:00", checkOutTime: "11:00", depositPolicy: "", depositMonths: 1, slug: `lake-${owner.id}`, isPublished: true, faqs: [] });

  // The trial does not include it, and says so instead of hiding it.
  await signIn(page, owner.email);
  await open("Branding");
  await expect(page.locator(".upgrade")).toContainText("not part of your plan");
  await expect(button("Save branding")).toBeDisabled();

  const white = await plan(admin, owner.id, {}, false), found = await business(admin, owner.id);
  await admin("POST", `super-admin/businesses/${found.id}/give-plan`, { planId: white.id, until: null, reason: "Browser test" });
  await page.reload();
  await open("Branding");
  await page.getByLabel("Name residents see").fill("Lotus Homes");
  await page.locator('input[name="color"]').fill("#ffe08a");
  await expect(page.getByText("Too light for white text")).toBeVisible();
  await expect(button("Save branding")).toBeDisabled();
  await page.locator('input[name="color"]').fill("#1f3a6e");
  await page.locator('input[name="accent"]').fill("#f2c46d");
  await button("Save branding").click();
  await expect(page.getByRole("status").filter({ hasText: "Branding saved" })).toBeVisible();
  await page.screenshot({ path: shot("phase6-branding"), fullPage: true });

  const resident = await browser.newPage({ baseURL }), temporary = (await mail(request, email))[0].text.match(/Temporary password: (\S+)/)![1];
  await (await as(request, email, temporary))("POST", "auth/change-password", { currentPassword: temporary, newPassword: "Resident@12345" });
  await signIn(resident, email, "Resident@12345", true);
  await expect(resident.getByRole("heading", { name: "Hello, Mira" })).toBeVisible();
  await expect(resident.locator("body")).toContainText("Lotus Homes");
  expect(await resident.evaluate(() => document.documentElement.style.getPropertyValue("--brand").toLowerCase())).toBe("#1f3a6e");
  await resident.screenshot({ path: shot("phase6-portal-brand") });
  await resident.goto("about:blank");
  await resident.goto(`/#/stay/lake-${owner.id}`);
  await expect(resident.locator("body")).toContainText("Lotus Homes");
  await resident.screenshot({ path: shot("phase6-site-brand") });
  await resident.close();
});

test("A suspended business keeps its records and a way back", async ({ page, browser, request, baseURL }) => {
  const owner = await workspace(request), { open, button } = ui(page);
  await owner.call("POST", "properties", { name: "Kept House", location: "City", gender: "Men" });
  await signIn(page, owner.email);
  await expect(page.getByRole("heading", { name: "Owner overview" })).toBeVisible();

  const office = await browser.newPage({ baseURL }), drawer = office.getByRole("dialog");
  await signInPlatform(office);
  await ui(office).open("Businesses");
  await office.getByRole("searchbox").fill(owner.id);
  await office.getByRole("button", { name: `Open Workspace ${owner.id}` }).click();
  await office.screenshot({ path: shot("phase6-business") });
  await drawer.getByRole("button", { name: "Records", exact: true }).click();
  await expect(drawer).toContainText("The owner has not allowed this");
  await drawer.getByRole("button", { name: "Account", exact: true }).click();
  await drawer.getByRole("button", { name: "Suspend", exact: true }).click();
  await drawer.last().getByLabel("Reason").fill("Documents are missing");
  await drawer.last().getByRole("button", { name: "Suspend", exact: true }).click();
  await expect(drawer.first()).toContainText("Suspended");

  await page.reload();
  await expect(page.locator("nav").getByRole("button")).toHaveText(["Subscription", "Account", "Support", "Security"]);
  await expect(page.locator(".account-banner.stop")).toContainText("Documents are missing");
  await open("Account");
  await page.screenshot({ path: shot("phase6-suspended"), fullPage: true });
  const file = page.waitForEvent("download");
  await button("Download my records").click();
  expect((await file).suggestedFilename()).toMatch(/\.zip$/);

  await drawer.getByRole("button", { name: "Reactivate", exact: true }).click();
  await drawer.last().getByLabel("Reason").fill("Documents received");
  await drawer.last().getByRole("button", { name: "Reactivate", exact: true }).click();
  await expect(drawer.first().getByRole("button", { name: "Suspend", exact: true })).toBeVisible();
  await page.reload();
  await open("Properties");
  await expect(page.locator("body")).toContainText("Kept House");
  await office.close();
});

test("An owner allows support to look for a limited time, and both sides have the record", async ({ page, request }) => {
  const owner = await workspace(request), admin = await platform(request), { open, button } = ui(page);
  await owner.call("POST", "properties", { name: "Visible House", location: "City", gender: "Men" });
  const found = await business(admin, owner.id);
  await expect(admin("GET", `super-admin/businesses/${found.id}/records/properties`)).rejects.toThrow("403");
  await signIn(page, owner.email);
  await open("Account");
  await page.getByLabel("Reason", { exact: true }).fill("Import problem");
  await button("Allow access").click();
  await expect(button("End access now")).toBeVisible();
  await page.screenshot({ path: shot("phase6-account"), fullPage: true });
  expect(JSON.stringify(await admin("GET", `super-admin/businesses/${found.id}/records/properties`))).toContain("Visible House");
  await button("End access now").click();
  await expect(button("Allow access")).toBeVisible();
  await expect(admin("GET", `super-admin/businesses/${found.id}/records/properties`)).rejects.toThrow("403");
  await open("Audit");
  await expect(page.locator("tbody")).toContainText("View records by NestStay");
});

test("Analytics show earned, collected and unpaid money apart, with estimates marked", async ({ page, request }) => {
  const owner = await workspace(request), { open } = ui(page);
  const property = await owner.call("POST", "properties", { name: "Lakeside", location: "City", gender: "Women" });
  const room = await owner.call("POST", "rooms", { propertyId: property.id, number: "1", floor: 1, capacity: 2, rent: 6000, isAc: false });
  await owner.call("POST", "residents", { name: "Mira Rao", phone: "9123456780", roomId: room.id, bed: 1, joinedOn: today(-60), deposit: 10000 });
  const invoice = (await owner.call("GET", "invoices"))[0];
  await owner.call("POST", "payments", { invoiceId: invoice.id, amount: 1500, method: "UPI", paidOn: today(), reference: "UTR 1" });
  await signIn(page, owner.email);
  await open("Analytics");
  const figures = page.locator("[aria-label='Main figures']"), now = page.locator("[aria-label='As of today']");
  await expect(figures).toBeVisible();
  await expect(now).toContainText("owed back to residents, not income");
  await expect(page.getByText("Estimate", { exact: true }).first()).toBeVisible();
  await expect(page.locator(".table-scroll[aria-label='Compare properties']")).toContainText("Lakeside");
  await page.screenshot({ path: shot("phase6-analytics"), fullPage: true });
  await page.getByText("Show as table").first().click();
  await expect(page.locator("main table").first()).toBeVisible();
  for (const name of ["Summary, Excel", "Summary, PDF"]) { const file = page.waitForEvent("download"); await page.getByRole("button", { name, exact: true }).click(); expect((await file).suggestedFilename()).toContain("NestStay-summary"); }
});
