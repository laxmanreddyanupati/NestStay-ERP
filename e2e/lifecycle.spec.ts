import { readFileSync } from "node:fs";
import { expect, test, type Page } from "@playwright/test";
import { as, mail, PASSWORD, platform, provider, shot, signIn, today, ui, unique } from "./controls";

test.use({ actionTimeout: 15_000 });
const photo = { name: "me.jpg", mimeType: "image/jpeg", buffer: readFileSync("public/stay/room.jpg") };
const identity = { name: "id.pdf", mimeType: "application/pdf", buffer: Buffer.from("%PDF-1.7\nidentity") };
const toast = (page: Page, text: string | RegExp) => expect(page.locator(".toasts").getByText(text).last()).toBeVisible();
async function pdf(page: Page, press: () => Promise<void>) {
  const waiting = page.waitForEvent("download");
  await press();
  return readFileSync(await (await waiting).path()).toString("latin1");
}

// One business and one person, from the first visit to the last rupee, on the real screens. The amounts are worked out by hand.
test("A business registers, subscribes, and a resident stays from enquiry to deposit refund", async ({ page, browser, request, baseURL }) => {
  test.setTimeout(240_000);
  const id = unique(), email = `life-${id}@example.test`, guest = `asha-${id}@example.test`, { button, open, go, save, act, input } = ui(page), dialog = page.locator("#editor");
  const admin = await platform(request);
  await admin("POST", "super-admin/plans", { key: `life-${id}`, name: `House ${id}`, tagline: "For this test", trialDays: 0, published: true, sortOrder: 70, forTenantId: null, version: null,
    terms: { plan: `House ${id}`, monthlyPrice: 1000, annualPrice: 10000, properties: 3, beds: 200, staff: 15, storageMb: 1024, notifications: 5000, automations: null, modules: ["bookings", "registration", "website", "accounting"], features: ["advanced-reports"], support: "Standard" } });

  await test.step("Business registration", async () => {
    await page.goto("/#/welcome");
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
    await expect(page.getByRole("heading", { name: "Setup guide" })).toBeVisible();
  });
  const owner = await as(request, email);

  await test.step("Subscription", async () => {
    await provider(page, request);
    await open("Subscription");
    await button(`Choose House ${id}`).click();
    await expect(page.getByRole("dialog").locator(".sum .total")).toContainText("1,000");
    await page.getByRole("dialog").getByRole("button", { name: "Create invoice" }).click();
    await button("Pay ₹1,000").click();
    await button("Bank: approve").click();
    await expect(page.getByRole("status").filter({ hasText: "is paid and your plan is active" })).toBeVisible();
  });

  await test.step("Property and rooms", async () => {
    await go("Properties");
    await button("Add new").click();
    await save({ name: "Palm Court", location: "Madhapur", gender: "Women" });
    await go("Rooms");
    for (const [number, rent] of [["101", "6000"], ["102", "7500"]]) {
      await button("Add new").click();
      await save({ propertyId: "Palm Court", number, floor: "1", capacity: "2", rent });
    }
    await expect(page.locator("tbody tr")).toHaveCount(2);
  });

  await test.step("Booking", async () => {
    await go("Bookings");
    await button("Add new").click();
    await save({ name: "Asha Rao", phone: "9000044444", sharing: "Double", propertyId: "Palm Court", budget: "7000", source: "Referral" });
    await act("Asha Rao", "Details");
    await button("Reserve a bed").click();
    await dialog.getByLabel("Free bed").selectOption({ index: 1 });
    await button("Hold this bed").click();
    await expect(dialog.getByText(/Room 101, bed 1, until/)).toBeVisible();
    await button("Take advance").click();
    await dialog.getByLabel("Amount (₹)").fill("2000");
    await button("Record advance").click();
    await expect(dialog.getByText("₹2,000")).toBeVisible();
  });

  const phone = await browser.newPage({ baseURL, viewport: { width: 390, height: 844 } });
  phone.setDefaultTimeout(15_000);
  await test.step("Resident onboarding and bed allocation", async () => {
    await button("Send registration link").click();
    await page.locator("#invite").getByLabel("Email").fill(guest);
    await button("Create link").click();
    const link = (await page.locator("#invite code").textContent())!;
    await phone.goto("/" + new URL(link).hash);
    await phone.getByLabel(/Identity proof/).setInputFiles(identity);
    await expect(phone.getByText("id.pdf")).toBeVisible();
    await phone.getByLabel(/Photograph/).setInputFiles(photo);
    await expect(phone.getByText("me.jpg")).toBeVisible();
    await phone.getByRole("button", { name: "Continue" }).click();
    await phone.getByLabel("Permanent address").fill("4 Hill Street, Pune");
    await phone.getByLabel("Emergency contact name").fill("Ravi Rao");
    await phone.getByLabel("Emergency contact number").fill("9000055555");
    await phone.getByLabel("Joining date").fill(today());
    await phone.getByLabel("I have read and accept these policies").check();
    await phone.getByRole("button", { name: "Send registration" }).click();
    await expect(phone.getByText("Thank you. Your registration has been sent.")).toBeVisible();
    await page.reload();
    await open("Onboarding");
    await button("Open Asha Rao").click();
    await button("Verify Identity").click();
    await button("Verify Photo").click();
    await button("Approve").click();
    await button("Give a bed").click();
    await dialog.getByLabel("Room", { exact: true }).selectOption({ label: "Palm Court · 101" });
    await dialog.getByLabel("Bed", { exact: true }).selectOption("1");
    await button("Hold this bed").click();
    await button("Check in").click();
    await dialog.getByLabel("Deposit (₹)").fill("12000");
    await dialog.getByLabel("Enable resident login").check();
    await page.screenshot({ path: shot("life-checkin"), fullPage: true });
    await button("Confirm check-in").click();
    await toast(page, /Checked in/);
    await button("Close").click();
    await open("Bed board");
    await expect(page.getByRole("button", { name: "Bed 101-A, Occupied, Asha Rao" })).toBeVisible();
  });
  const [asha] = await owner("GET", "residents"), account = () => owner("GET", `accounts/${asha.id}`);
  // The first month is charged in full, and the 2,000 paid to hold the bed is part of the 12,000 deposit.
  const start = await account();
  expect([start.due, start.advance, start.depositClosing]).toEqual([6000, 0, 12000]);

  const ahead = new Date(Date.parse(today().slice(0, 7) + "-15") + 31 * 86_400_000).toISOString().slice(0, 7);
  await test.step("Rent generation", async () => {
    await open("Billing");
    await page.getByLabel("Month", { exact: true }).fill(ahead);
    await expect(page.getByRole("row", { name: /Asha Rao/ })).toContainText("₹6,000");
    await button("Issue 1 invoice").click();
    await toast(page, "1 invoice issued");
    await expect(page.getByText(/^Nothing to bill for/)).toBeVisible();
    expect((await account()).due).toBe(12000);
  });

  const portal = phone, r = ui(portal), visit = (name: string) => portal.getByLabel("Resident navigation").selectOption(name);
  await test.step("Payment and receipt", async () => {
    await open("Payments");
    await button("Record payment").click();
    await input("residentId").selectOption(String(asha.id));
    await input("amount").fill("12000");
    await input("method").selectOption("UPI");
    await input("reference").fill("UTR-LIFE-1");
    await button("Save").click();
    await expect(dialog).toHaveCount(0);
    expect((await account()).due).toBe(0);
    const password = (await mail(request, guest)).map((m) => m.text.match(/Temporary password: (\S+)/)?.[1]).find(Boolean)!;
    await signIn(portal, guest, password, true);
    await portal.getByLabel("Temporary password", { exact: true }).fill(password);
    await portal.getByLabel("New password", { exact: true }).fill(PASSWORD);
    await portal.getByLabel("Confirm password", { exact: true }).fill(PASSWORD);
    await portal.getByRole("button", { name: "Save password" }).click();
    await expect(portal.getByRole("heading", { name: "Hello, Asha" })).toBeVisible();
    await visit("Rent & Payments");
    const receipt = await pdf(portal, () => portal.getByRole("button", { name: "Download receipt" }).first().click());
    expect(receipt).toContain("(INR 12,000.00)");
  });

  await test.step("Service request", async () => {
    await visit("Complaints");
    await portal.getByRole("button", { name: "Plumbing" }).click();
    await portal.getByLabel("Issue").fill("Kitchen tap leaking");
    await portal.getByLabel("Details").fill("Drips all night");
    await r.button("Submit request").click();
    await expect(portal.locator(".requests")).toContainText("Kitchen tap leaking");
    await go("Maintenance");
    await act("Kitchen tap", "Status");
    await save({ status: "Resolved", note: "New washer fitted" });
    await portal.reload();
    await visit("Complaints");
    await expect(portal.locator(".steps [aria-current]")).toHaveText("Resolved");
  });

  await test.step("Room transfer", async () => {
    await visit("Room Transfer Requests");
    await portal.getByLabel("Room", { exact: true }).selectOption({ label: "Palm Court · 102 · ₹7,500" });
    await portal.getByLabel("Bed", { exact: true }).selectOption("2");
    await portal.getByLabel("Reason").fill("Closer to the stairs");
    await r.button("Request transfer").click();
    await expect(portal.getByText("Your request is waiting for review.")).toBeVisible();
    await go("Transfers");
    await act("Asha Rao", "Status");
    await save({ status: "Approved" });
    await open("Bed board");
    await expect(page.getByRole("button", { name: "Bed 102-B, Occupied, Asha Rao" })).toBeVisible();
    await expect(page.getByRole("button", { name: "Bed 101-A, Available" })).toBeVisible();
    // The new rent of 7,500 starts with the next invoice, because this property does not split a month.
    expect([(await account()).rent, (await account()).due]).toEqual([7500, 0]);
  });
  await test.step("Notice", async () => {
    await portal.reload();
    await visit("Vacating Requests");
    await portal.getByLabel("Checkout date").fill(today(3));
    await portal.getByLabel("Reason").fill("New job");
    await r.button("Submit request").click();
    await expect(portal.getByText("You have given notice.")).toBeVisible();
    await go("Move-outs");
    await act("Asha Rao", "Status");
    await save({ status: "Approved" });
  });

  await test.step("Checkout and deposit settlement", async () => {
    await open("Settlements");
    await button("Prepare a settlement").click();
    await input("residentId").selectOption(String(asha.id));
    await input("noticeCharge").fill("0");
    await button("Add damage").click();
    await dialog.getByLabel("Damage 1, description").fill("Broken lamp");
    await dialog.getByLabel("Damage 1, amount").fill("750");
    await button("Work out the settlement").click();
    await expect(dialog.getByText("Broken lamp")).toBeVisible();
    // 12,000 held, less 750 for the lamp.
    await expect(dialog.locator(".stat").filter({ hasText: "To return" })).toContainText("₹11,250");
    await page.screenshot({ path: shot("life-settlement"), fullPage: true });
    await button("Send for approval").click();
    await button("Approve settlement").click();
    await toast(page, "Approved. Complete it when the resident leaves.");
    await button("Complete checkout").click();
    await toast(page, "Checked out. The bed is free.");
    await page.keyboard.press("Escape");
    await button("Refunds").click();
    await expect(page.getByRole("row", { name: /Asha Rao/ })).toContainText("₹11,250");
    await page.getByRole("button", { name: "Record payment", exact: true }).click();
    await input("method").selectOption("Bank transfer");
    await input("reference").fill("NEFT-LIFE");
    await button("Save").click();
    await toast(page, "Refund recorded as paid");
    const closed = await account();
    expect([closed.status, closed.due, closed.advance, closed.depositClosing]).toEqual(["Checked out", 0, 0, 0]);
    await open("Bed board");
    await expect(page.getByRole("button", { name: "Bed 102-B, Available" })).toBeVisible();
    await portal.reload();
    await expect(portal.getByRole("status").filter({ hasText: "You have been signed out" })).toBeVisible();
  });
  await phone.close();
});
