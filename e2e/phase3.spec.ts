import { readFileSync } from "node:fs";
import { expect, test, type APIRequestContext, type Page } from "@playwright/test";
import { as, mail, provider, shot, signIn, today, ui, workspace } from "./controls";

test.use({ actionTimeout: 12_000 });
const toast = (page: Page, text: string | RegExp) => expect(page.locator(".toasts").getByText(text).last()).toBeVisible();
const stat = (page: Page, name: string) => page.locator("#content .stat").filter({ hasText: name }).first();
const BANK = process.env.E2E_BANK!;
const KEYS = { keyId: "rzp_test_e2e000000001", secret: "e2e-key-secret", webhookSecret: "e2e-webhook-secret", enabled: true };

// One property with one furnished room. Residents are added with a deposit and a first invoice.
async function stay(request: APIRequestContext) {
  const owner = await workspace(request), { call } = owner;
  const property = await call("POST", "properties", { name: "Palm Court", location: "Madhapur", gender: "Co-living" });
  const room = await call("POST", "rooms", { propertyId: property.id, number: "101", floor: 1, capacity: 3, rent: 6000, isAc: false, amenities: "" });
  const live = (name: string, bed: number, more: object = {}) => call("POST", "residents", { name, phone: `91234567${10 + bed}`, email: `${name.toLowerCase().replace(/\W/g, "")}-${owner.id}@example.test`, roomId: room.id, bed, joinedOn: today(-20), deposit: 10000, ...more });
  const portal = async (name: string) => {
    const email = `${name.toLowerCase().replace(/\W/g, "")}-${owner.id}@example.test`, password = "ResidentNew@123";
    const temporary = (await mail(request, email)).at(-1)!.text.match(/Temporary password: (\S+)/)![1];
    await (await as(request, email, temporary))("POST", "auth/change-password", { currentPassword: temporary, newPassword: password });
    return { email, password, call: await as(request, email, password) };
  };
  return { owner, call, property, room, live, portal };
}
async function pdf(page: Page, press: () => Promise<void>, name: RegExp) {
  const waiting = page.waitForEvent("download");
  await press();
  const file = await waiting;
  expect(file.suggestedFilename()).toMatch(name);
  const content = readFileSync(await file.path()).toString("latin1");
  expect(content.startsWith("%PDF")).toBe(true);
  return content;
}

test("Rent is previewed, issued once, and paid in part, in full and in advance", async ({ page, request }) => {
  test.setTimeout(120_000);
  const { owner, live, call } = await stay(request);
  const asha = await live("Asha Rao", 1), ravi = await live("Ravi Kumar", 2);
  const { open, button, input } = ui(page);
  await signIn(page, owner.email);
  await open("Billing");

  // A discount that belongs on the next rent invoice.
  await button("Services and discounts").click();
  await button("Add to an invoice").click();
  await input("residentId").selectOption(String(asha.id));
  await input("kind").selectOption("Discount");
  await input("description").fill("Long stay");
  await input("mode").selectOption("Percent");
  await input("amount").fill("10");
  await button("Save").click();
  await toast(page, "Saved. It will be on the next rent invoice.");

  await button("Rent invoices").click();
  const ahead = new Date(Date.parse(today().slice(0, 7) + "-15") + 31 * 86_400_000).toISOString().slice(0, 7);
  await page.getByLabel("Month", { exact: true }).fill(ahead);
  const draft = page.getByRole("row", { name: /Asha Rao/ });
  await expect(draft).toContainText("Long stay");
  await expect(draft).toContainText("₹5,400");
  await expect(stat(page, "Total")).toContainText("₹11,400");
  await page.screenshot({ path: shot("p3-billing"), fullPage: true });
  await button("Issue 2 invoices").click();
  await toast(page, "2 invoices issued");
  await expect(page.getByText(/^Nothing to bill for/)).toBeVisible();

  // Ravi pays everything and 1,000 more. The rest waits as an advance.
  await open("Resident accounts");
  await page.getByRole("row", { name: /Ravi Kumar/ }).getByRole("button", { name: "Open account" }).click();
  const before = await call("GET", `accounts/${ravi.id}`);
  const dialog = page.locator("#editor");
  await dialog.getByRole("button", { name: "Record payment" }).click();
  const pay = page.getByRole("dialog", { name: /Record a payment/ });
  await expect(pay.getByLabel("Amount (₹)")).toHaveValue(String(before.due));
  await pay.getByLabel("Amount (₹)").fill(String(before.due + 1000));
  await expect(pay.getByText("₹1,000")).toBeVisible();
  await pay.getByLabel("Method").selectOption("UPI");
  await pay.getByLabel("Reference").fill("UTR-9001");
  await pay.getByRole("button", { name: "Save" }).click();
  await expect(pay).toHaveCount(0);
  await expect(dialog.locator(".stat").filter({ hasText: "Advance" })).toContainText("₹1,000");
  await page.screenshot({ path: shot("p3-account"), fullPage: true });
  const statement = await pdf(page, () => dialog.getByRole("button", { name: "Statement PDF" }).click(), /statement.*\.pdf$/i);
  expect(statement).toContain("Ravi Kumar");
  await page.keyboard.press("Escape");

  // The same reference again is questioned, not silently taken.
  await open("Payments");
  await button("Record payment").click();
  await input("residentId").selectOption(String(asha.id));
  await input("amount").fill("500");
  await input("method").selectOption("UPI");
  await input("reference").fill("UTR-9001");
  await button("Save").click();
  await expect(dialog.getByRole("alert")).toContainText("reference was already");
  // Escape asks before it throws away what was typed. Saying no keeps it, saying yes closes.
  const asked: string[] = [];
  page.once("dialog", (d) => { asked.push(d.message()); return d.dismiss(); });
  await page.keyboard.press("Escape");
  await expect(input("reference")).toHaveValue("UTR-9001");
  page.once("dialog", (d) => { asked.push(d.message()); return d.accept(); });
  await page.keyboard.press("Escape");
  await expect(dialog).toHaveCount(0);
  expect(asked).toEqual(Array(2).fill("Close without saving what you typed?"));

  // A bounced payment is reversed. Both entries stay.
  await open("Receipts");
  await page.getByRole("row", { name: /Ravi Kumar/ }).getByRole("button", { name: "Details" }).click();
  await dialog.getByRole("button", { name: "Reverse this receipt" }).click();
  await dialog.getByLabel("Reason").fill("The transfer was returned");
  await dialog.getByRole("button", { name: "Confirm reversal" }).click();
  await toast(page, "Receipt reversed");
  await page.keyboard.press("Escape");
  await expect(page.getByRole("row", { name: /Ravi Kumar/ })).toHaveCount(2);
  const after = await call("GET", `accounts/${ravi.id}`);
  expect([after.due, after.advance]).toEqual([before.due, 0]);
});

test("Meter readings are checked, shared and billed, and the resident sees why", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, live, portal, property, room, call } = await stay(request);
  await live("Asha Rao", 1, { portalEnabled: true });
  await live("Ravi Kumar", 2);
  await call("POST", "meters", { propertyId: property.id, scope: "Common", name: "Stairs", rate: 9, startReading: 10, startOn: today(-10), sharing: "Equal", fixedCharge: 0 });
  const { open, button, input } = ui(page);
  await signIn(page, owner.email);
  await open("Meters");
  await button("Add meter").click();
  await input("name").fill("Room 101 meter");
  await input("propertyId").selectOption(String(property.id));
  await input("roomId").selectOption(String(room.id));
  await input("rate").fill("10");
  await input("startReading").fill("1000");
  await input("startOn").fill(today(-10));
  await button("Save").click();
  await toast(page, "Meter saved");

  await button("Enter readings").click();
  const dialog = page.locator("#editor");
  await dialog.getByLabel("New reading for Room 101 meter").fill("900");
  await button("Check readings").click();
  await expect(dialog.locator(".late")).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Check readings" })).toBeDisabled();
  await dialog.getByLabel("New reading for Room 101 meter").fill("1060");
  await dialog.getByLabel("New reading for Stairs").fill("20");
  await button("Check readings").click();
  await expect(dialog.getByRole("row", { name: /Room 101 meter/ })).toContainText("₹600");
  const accept = dialog.getByLabel("I have checked the unusual readings");
  if (await accept.count()) await accept.check();
  await button("Save 2 readings").click();
  await toast(page, "2 readings saved");

  await button("Bill residents").click();
  await expect(page.getByText("Paid by the property: Stairs ₹90.")).toBeVisible();
  await expect(stat(page, "Total")).toContainText("₹600");
  await page.screenshot({ path: shot("p3-electricity"), fullPage: true });
  await button("Bill 2 residents").click();
  await toast(page, "2 electricity bills issued");
  await expect(page.getByText("Nothing to bill")).toBeVisible();

  const asha = await portal("Asha Rao"), resident = await browser.newPage({ baseURL });
  await signIn(resident, asha.email, asha.password, true);
  await resident.locator("nav").getByRole("button", { name: "Electricity Charges", exact: true }).click();
  await expect(resident.getByText("Meter 1000 to 1060, 60 units at ₹10. Your share is 30 units for 11 days.")).toBeVisible();
  await resident.screenshot({ path: shot("p3-resident-electricity"), fullPage: true });
  await resident.close();
});

test("A checkout is settled, approved, completed and refunded once", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, live, call, room } = await stay(request);
  const asha = await live("Asha Rao", 1);
  const due = (await call("GET", `accounts/${asha.id}`)).due;
  const { open, button, input } = ui(page), dialog = page.locator("#editor");
  await signIn(page, owner.email);
  // This property credits the days a resident has paid for and does not stay.
  await open("Billing");
  await button("Billing rules").click();
  await button("Edit billing rules for Palm Court").click();
  await input("creditUnusedDays").check();
  await button("Save").click();
  await toast(page, "Billing rules saved");
  await open("Settlements");
  await button("Prepare a settlement").click();
  await input("residentId").selectOption(String(asha.id));
  await input("noticeCharge").fill("0");
  await button("Add damage").click();
  await dialog.getByLabel("Damage 1, description").fill("Broken lamp");
  await dialog.getByLabel("Damage 1, amount").fill("750");
  await button("Work out the settlement").click();
  await expect(dialog.getByText("Broken lamp")).toBeVisible();
  await page.screenshot({ path: shot("p3-settlement"), fullPage: true });
  const figures = (await call("POST", "settlements/preview", { residentId: asha.id, checkoutOn: today(), damages: [{ description: "Broken lamp", amount: 750 }], charges: [], noticeCharge: 0, allowOutstanding: false, note: null }));
  const added = figures.lines.filter((l: { group: string }) => l.group === "Charge").reduce((s: number, l: { amount: number }) => s + l.amount, 0);
  expect(figures.charges).toBeCloseTo(due + added, 2);
  expect(figures.refundable).toBeCloseTo(10000 + figures.credits - figures.charges, 2);
  await expect(dialog.locator(".stat").filter({ hasText: "To return" })).toContainText(Number(figures.refundable).toLocaleString("en-IN", { minimumFractionDigits: Number.isInteger(figures.refundable) ? 0 : 2 }));
  await button("Send for approval").click();
  await toast(page, "Settlement saved. The owner can approve it now.");
  await button("Approve settlement").click();
  await toast(page, "Approved. Complete it when the resident leaves.");
  // The bed stays taken until the checkout is completed.
  const free = async () => JSON.stringify(await call("GET", `rooms/${room.id}/free-beds`));
  const taken = await free();
  await button("Complete checkout").click();
  await toast(page, "Checked out. The bed is free.");
  expect(await free()).not.toBe(taken);
  const text = await pdf(page, () => dialog.getByRole("button", { name: "Statement PDF" }).click(), /settlement.*\.pdf$/i);
  expect(text).toContain("Broken lamp");
  await page.keyboard.press("Escape");

  await button("Refunds").click();
  await page.getByRole("button", { name: "Record payment", exact: true }).click();
  await input("method").selectOption("Bank transfer");
  await input("reference").fill("NEFT-77");
  await button("Save").click();
  await toast(page, "Refund recorded as paid");
  await expect(page.getByRole("row", { name: /Asha Rao/ })).toContainText("Paid");
  await expect(page.getByRole("button", { name: "Record payment", exact: true })).toHaveCount(0);
  const closed = await call("GET", `accounts/${asha.id}`);
  expect([closed.status, closed.due, closed.depositClosing]).toEqual(["Checked out", 0, 0]);

  // The resident has no account any more, and still gets the statement from a private link.
  const link = (await call("POST", `residents/${asha.id}/receipt-link`, {})).link, former = await browser.newPage({ baseURL });
  await former.goto(link.slice(link.indexOf("/#")));
  await expect(former.getByText(/was to be returned/)).toBeVisible();
  await pdf(former, () => former.getByRole("button", { name: "Download settlement" }).click(), /settlement.*\.pdf$/i);
  await former.close();
});

test("A resident pays online, and only a payment the provider confirms counts", async ({ page, request }) => {
  test.setTimeout(120_000);
  const { owner, live, portal, call } = await stay(request);
  const resident = await live("Asha Rao", 1, { portalEnabled: true }), asha = await portal("Asha Rao");
  const { open, button } = ui(page);

  // The owner switches it on. Saved secrets never come back to the browser.
  await signIn(page, owner.email);
  await open("Online payments");
  await page.getByLabel("Key id").fill(KEYS.keyId);
  await page.getByLabel("Key secret").fill(KEYS.secret);
  await page.getByLabel("Webhook secret").fill(KEYS.webhookSecret);
  await page.getByLabel("Residents can pay online").check();
  await button("Save").click();
  await toast(page, "Online payment settings saved");
  await expect(page.getByText("On, test mode")).toBeVisible();
  await expect(page.getByLabel("Key secret")).toHaveValue("");
  await button("Check the saved keys").click();
  await expect(page.locator("#content .notice")).toBeVisible();
  await page.screenshot({ path: shot("p3-gateway"), fullPage: true });
  await page.evaluate(() => sessionStorage.clear());

  await provider(page, request);
  await page.reload();
  await signIn(page, asha.email, asha.password, true);
  await page.locator("nav").getByRole("button", { name: "Rent & Payments", exact: true }).click();
  const due = (await call("GET", `accounts/${resident.id}`)).due;
  await expect(page.getByLabel("Amount (₹)")).toHaveValue(String(due));
  await button("Pay now").click();
  await button("Bank: close").click();
  await expect(page.getByRole("alert")).toContainText("You closed the payment window");
  await page.getByLabel("Amount (₹)").fill("1000");
  await button("Pay now").click();
  await button("Bank: forged").click();
  await expect(page.getByRole("alert").filter({ hasText: "could not be verified" })).toBeVisible();
  expect((await call("GET", `accounts/${resident.id}`)).due).toBe(due);
  await page.getByLabel("Amount (₹)").fill("2000");
  await button("Pay now").click();
  await button("Bank: approve").click();
  await expect(page.getByText("Payment of ₹2,000 received.")).toBeVisible();
  await expect(stat(page, "Outstanding dues")).toContainText(new Intl.NumberFormat("en-IN").format(due - 2000));
  await page.screenshot({ path: shot("p3-resident-pay"), fullPage: true });
  expect(await pdf(page, () => button("Download receipt").click(), /payment-\d+\.pdf$/i)).toContain("2,000.00");
  await pdf(page, () => button("Download statement").click(), /statement.*\.pdf$/i);
  await page.setViewportSize({ width: 390, height: 844 });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await page.screenshot({ path: shot("p3-resident-pay-mobile"), fullPage: true });

  const receipts = (await call("GET", "receipts?status=Online&page=1&pageSize=10")).items;
  expect(receipts).toHaveLength(1);
  expect(receipts[0]).toMatchObject({ amount: 2000, method: "Online", status: "Completed" });
});

test("The books balance: expenses, bank statement, cashbook and reports", async ({ page, request }) => {
  test.setTimeout(150_000);
  const { owner, live, call, property } = await stay(request);
  const asha = await live("Asha Rao", 1);
  await call("POST", "receipts", { residentId: asha.id, amount: 3000, method: "UPI", receivedOn: today(-1), reference: "433512345678" });
  const { go, open, button, save, input } = ui(page), dialog = page.locator("#editor");
  await signIn(page, owner.email);

  await go("Expenses");
  await button("Add new").click();
  await save({ propertyId: "Palm Court", category: "Food", subject: "Vegetables", amount: "850", date: today(), method: "Cash", paidTo: "Fresh Mart" });
  await page.getByRole("row", { name: /Vegetables/ }).getByRole("button", { name: "Details" }).click();
  await dialog.getByLabel("Add a file").setInputFiles({ name: "bill.pdf", mimeType: "application/pdf", buffer: Buffer.from("%PDF-1.7\nbill") });
  await button("Upload").click();
  await expect(dialog.getByText("bill.pdf")).toBeVisible();
  await page.keyboard.press("Escape");
  await button("Recurring expenses").click();
  await input("propertyId").selectOption(String(property.id));
  await input("category").fill("Internet");
  await input("subject").fill("Broadband");
  await input("amount").fill("1200");
  await button("Add recurring expense").click();
  await expect(dialog.getByText("Broadband, ₹1,200")).toBeVisible();
  await page.keyboard.press("Escape");

  // The statement has the payment we know, and one nobody recorded.
  await open("Reconciliation");
  await button("Import a statement").click();
  await expect(page.getByRole("heading", { name: "2. Upload bank or upi statement" })).toBeVisible();
  await page.getByLabel("File").setInputFiles({ name: "bank.csv", mimeType: "text/csv", buffer: Buffer.from(`date,amount,reference,description\n${today(-1)},3000,433512345678,UPI Asha\n${today()},1500,UTR-NEW,UPI Asha again\n`) });
  await button("Check file").click();
  await button("Import 2 rows").click();
  await toast(page, "2 rows imported");
  await open("Reconciliation");
  const line = page.getByRole("row", { name: /UPI Asha again/ });
  await expect(line).toBeVisible();
  await expect(page.getByRole("row", { name: /433512345678/ })).toHaveCount(0);
  await page.screenshot({ path: shot("p3-reconciliation"), fullPage: true });
  await line.getByRole("button", { name: "Resolve" }).click();
  await button("Record it as a payment").click();
  await input("residentId").selectOption(String(asha.id));
  await button("Save").click();
  await toast(page, "Payment recorded and matched");
  await button("Summary").click();
  await expect(stat(page, "Checked")).toContainText("₹4,500");

  // The cashbook holds the deposit too. Profit does not.
  await open("Cashbook");
  await expect(page.getByRole("row", { name: /Vegetables/ })).toContainText("₹850");
  const from = today().slice(0, 8) + "01";
  const book = await call("GET", `cashbook?from=${from}&to=${today()}`), overview = await call("GET", `finance/overview?from=${from}&to=${today()}`);
  expect(book.opening + book.received - book.paid).toBe(book.closing);
  await expect(stat(page, "Closing balance")).toContainText(new Intl.NumberFormat("en-IN").format(book.closing));
  await page.screenshot({ path: shot("p3-cashbook"), fullPage: true });
  await open("Finance overview");
  await expect(stat(page, "Deposits held")).toContainText("₹10,000");
  await expect(stat(page, "Expenses")).toContainText("₹850");
  expect(overview.profit).toBe(overview.revenue - overview.expenses);
  await page.screenshot({ path: shot("p3-overview"), fullPage: true });

  await open("Financial reports");
  await expect(page.locator("#content table")).toBeVisible();
  const kinds: string[] = await page.getByLabel("Report", { exact: true }).locator("option").evaluateAll((all) => all.map((o) => (o as HTMLOptionElement).value));
  expect(kinds).toHaveLength(13);
  for (const kind of kinds) {
    await page.getByLabel("Report", { exact: true }).selectOption(kind);
    await expect(page.locator("#content").getByRole("heading", { level: 2 })).toBeVisible();
    await expect(page.locator("#content .skeleton")).toHaveCount(0);
    await expect(page.locator("#content").getByRole("alert"), kind).toHaveCount(0);
  }
  await page.getByLabel("Report", { exact: true }).selectOption(kinds[0]);
  await expect(page.locator("#content table")).toBeVisible();
  await page.screenshot({ path: shot("p3-reports"), fullPage: true });
  await pdf(page, () => button("PDF").click(), /\.pdf$/);
  const sheet = page.waitForEvent("download");
  await button("Excel").click();
  expect((await sheet).suggestedFilename()).toMatch(/\.xlsx$/);
});

test("An accountant records money, and only the owner can approve or reverse", async ({ page, request }) => {
  const { owner, live, call, property } = await stay(request), email = `acc-${owner.id}@example.test`;
  const asha = await live("Asha Rao", 1);
  await call("POST", "receipts", { residentId: asha.id, amount: 500, method: "Cash", receivedOn: today() });
  await call("POST", "refunds", { residentId: asha.id, source: "Deposit", amount: 100, reason: "Locker key" });
  const staff = await call("POST", "staff-access", { name: "Meera", email, temporaryPassword: "Temporary@123", role: "Accountant" });
  await call("PUT", `staff-access/${staff.id}/properties`, [property.id]);
  await (await as(request, email, "Temporary@123"))("POST", "auth/change-password", { currentPassword: "Temporary@123", newPassword: "Accountant@123" });
  const { open, button } = ui(page), dialog = page.locator("#editor");
  await signIn(page, email, "Accountant@123");
  await open("Receipts");
  await page.getByRole("row", { name: /Asha Rao/ }).getByRole("button", { name: "Details" }).click();
  await expect(dialog.getByText("Used for", { exact: true })).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Reverse this receipt" })).toHaveCount(0);
  await page.keyboard.press("Escape");
  await open("Settlements");
  await button("Refunds").click();
  await expect(page.getByRole("row", { name: /Locker key/ })).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve", exact: true })).toHaveCount(0);
  await expect(page.locator("nav").getByRole("button", { name: "Online payments", exact: true })).toHaveCount(0);
});
