import { readFileSync } from "node:fs";
import { expect, test, type APIRequestContext } from "@playwright/test";
import { as, mail, shot, signIn, today, ui, workspace } from "./controls";

const photo = { name: "leak.jpg", mimeType: "image/jpeg", buffer: readFileSync("public/stay/room.jpg") };

// A property with two rooms and a resident who has portal access.
async function house(request: APIRequestContext) {
  const owner = await workspace(request), email = `res-${owner.id}@example.test`;
  const property = await owner.call("POST", "properties", { name: "Palm Court", location: "Madhapur", gender: "Co-living" });
  const rooms = [];
  for (const [number, rent] of [["101", 6000], ["102", 7500]] as const) rooms.push(await owner.call("POST", "rooms", { propertyId: property.id, number, floor: 1, capacity: 2, rent, isAc: false }));
  const resident = await owner.call("POST", "residents", { name: "Asha Rao", phone: "9123456780", email, roomId: rooms[0].id, bed: 1, joinedOn: today(), deposit: 10000, portalEnabled: true });
  const temporary = (await mail(request, email))[0].text.match(/Temporary password: (\S+)/)![1];
  const first = await as(request, email, temporary);
  await first("POST", "auth/change-password", { currentPassword: temporary, newPassword: "Resident@12345" });
  return { owner, email, property, rooms, resident };
}

test("A stay from payment to transfer, notice and settlement, seen by both sides", async ({ page, browser, request, baseURL }) => {
  test.setTimeout(90_000);
  const { owner, email } = await house(request), o = ui(page);
  const portal = await browser.newPage({ baseURL }), r = ui(portal);
  await signIn(portal, email, "Resident@12345", true);
  await expect(portal.getByRole("heading", { name: "Hello, Asha" })).toBeVisible();
  await signIn(page, owner.email);

  await o.go("Payments");
  await o.act("Asha Rao", "Collect");
  await o.save({ amount: "2000", method: "UPI", reference: "UTR 778" });
  await expect(page.locator("tbody")).toContainText("Partial");
  await portal.reload();
  await r.open("Rent & Payments");
  await expect(portal.getByText("₹4,000 of ₹6,000 unpaid")).toBeVisible();
  const [ownerCopy, residentCopy] = await Promise.all([
    (async () => { await o.go("Receipts"); const d = page.waitForEvent("download"); await o.act("Asha Rao", "Receipt PDF"); return (await (await d).createReadStream()).toArray(); })(),
    (async () => { const d = portal.waitForEvent("download"); await r.button("Download receipt").click(); return (await (await d).createReadStream()).toArray(); })(),
  ]);
  const pdf = Buffer.concat(ownerCopy);
  expect(pdf.equals(Buffer.concat(residentCopy))).toBe(true);
  expect(pdf.toString("latin1")).toContain("(INR 2,000.00)");

  await r.open("Room Transfer Requests");
  await portal.getByLabel("Room", { exact: true }).selectOption({ label: "Palm Court · 102 · ₹7,500" });
  await portal.getByLabel("Bed", { exact: true }).selectOption("2");
  await portal.getByLabel("Reason").fill("Closer to the stairs");
  await r.button("Request transfer").click();
  await expect(portal.getByText("Your request is waiting for review.")).toBeVisible();
  await o.go("Transfers");
  await expect(page.locator("tbody")).toContainText("Palm Court · 102");
  await o.act("Asha Rao", "Status");
  await o.save({ status: "Approved" });
  await portal.reload();
  await expect(portal.getByText("Palm Court · Room 102 · Bed 2")).toBeVisible();

  await r.open("Vacating Requests");
  await portal.getByLabel("Checkout date").fill(today(3));
  await portal.getByLabel("Reason").fill("New job");
  await r.button("Submit request").click();
  await expect(portal.getByText("You have given notice.")).toBeVisible();
  await o.go("Residents");
  await o.act("Asha Rao", "Checkout");
  await o.input("damage").fill("500");
  await expect(o.input("refund")).toHaveValue("5500");
  // A notice must be decided before the stay can be settled.
  await o.button("Confirm checkout").click();
  await expect(page.locator("#editor").getByRole("alert")).toContainText("Approve pending notice first");
  await o.button("Cancel").click();
  await o.go("Move-outs");
  await o.act("Asha Rao", "Status");
  await o.save({ status: "Approved" });
  await o.go("Residents");
  await o.act("Asha Rao", "Checkout");
  await o.input("damage").fill("500");
  await page.screenshot({ path: shot("settlement") });
  await o.save({}, "Confirm checkout");
  await expect(page.locator("tbody")).toContainText("Checked out");
  await o.go("Ledger");
  for (const line of ["Collection", "Rent", "Damage", "Refund"]) await expect(page.locator("tbody")).toContainText(line);
  await expect(page.locator("tbody")).toContainText("₹5,500");
  await o.go("Rooms");
  await expect(page.locator("tbody tr").filter({ hasText: "102" })).toContainText("2");
  // The resident's access ended with the stay.
  await portal.reload();
  await expect(portal.getByRole("status").filter({ hasText: "You have been signed out" })).toBeVisible();
  await portal.close();
});

test("A repair from the resident's photo to assignment, resolution and reopening", async ({ page, browser, request, baseURL }) => {
  test.setTimeout(90_000);
  const { owner, email, property } = await house(request), o = ui(page);
  const worker = `fix-${owner.id}@example.test`;
  const staff = await owner.call("POST", "staff-access", { name: "Suresh", email: worker, temporaryPassword: "Temporary@123", role: "MaintenanceStaff" });
  await owner.call("PUT", `staff-access/${staff.id}/properties`, [property.id]);
  await (await as(request, worker, "Temporary@123"))("POST", "auth/change-password", { currentPassword: "Temporary@123", newPassword: "Suresh@123456" });

  const portal = await browser.newPage({ baseURL }), r = ui(portal);
  await signIn(portal, email, "Resident@12345", true);
  await r.open("Complaints");
  await r.button("Plumbing").click();
  await portal.getByLabel("Issue").fill("Kitchen tap leaking");
  await portal.getByLabel("Priority").selectOption("High");
  await portal.getByLabel("Details").fill("Drips all night");
  await portal.locator(".rs-form input[type=file]").setInputFiles(photo);
  await r.button("Submit request").click();
  await expect(portal.getByRole("img", { name: "leak.jpg" })).toBeVisible();

  await signIn(page, owner.email);
  await page.getByRole("button", { name: /Notifications, [1-9]/ }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Open 1 high priority maintenance request" }).click();
  await expect(page.getByLabel("Filter status")).toHaveValue("Unresolved");
  await o.act("Kitchen tap", "Details");
  const dialog = page.getByRole("dialog");
  await expect(dialog.getByRole("img", { name: "leak.jpg" })).toBeVisible();
  await dialog.getByLabel("Assign to").selectOption({ label: "Suresh" });
  await dialog.getByRole("button", { name: "Assign", exact: true }).click();
  await expect(dialog.locator(".timeline")).toContainText("Suresh");
  await dialog.locator("input[type=file]").setInputFiles({ ...photo, name: "part.jpg" });
  await dialog.getByRole("button", { name: "Add photo" }).click();
  await expect(dialog.getByRole("img", { name: "part.jpg" })).toBeVisible();
  await page.screenshot({ path: shot("maintenance-detail") });
  await dialog.getByRole("button", { name: "Close" }).click();

  const fixer = await browser.newPage({ baseURL }), f = ui(fixer);
  await signIn(fixer, worker, "Suresh@123456");
  await expect(fixer.getByText("Maintenance assigned to me")).toBeVisible();
  await f.go("Maintenance");
  await f.act("Kitchen tap", "Status");
  await f.save({ status: "Resolved", note: "New washer fitted" });
  await fixer.close();
  await portal.reload();
  await r.open("Complaints");
  await expect(portal.locator(".requests")).toContainText("with Suresh");
  await expect(portal.locator(".steps [aria-current]")).toHaveText("Resolved");
  await portal.close();

  await page.reload();
  await o.open("Maintenance");
  await o.button("Board").click();
  const lane = (name: string) => page.getByRole("region", { name, exact: true });
  await expect(lane("Resolved")).toContainText("Kitchen tap leaking");
  await lane("Resolved").getByRole("button", { name: "Update status" }).click();
  await o.fill({ status: "Reopened", note: "Dripping again" });
  await o.button("Save").click();
  await expect(lane("Reopened")).toContainText("Kitchen tap leaking");
  await page.screenshot({ path: shot("maintenance-board") });
});

test("A payment whose reply is lost is recorded once when saved again", async ({ page, request }) => {
  const { owner } = await house(request), o = ui(page);
  await signIn(page, owner.email);
  await o.go("Payments");
  await o.act("Asha Rao", "Collect");
  await o.fill({ amount: "1500", method: "Cash" });
  // The server saves the payment, then the connection drops before the browser hears back.
  await page.route("**/api/payments", async (route) => { await route.fetch(); await route.abort(); }, { times: 1 });
  await o.button("Save").click();
  await expect(page.locator("#editor").getByRole("alert")).toContainText("Cannot reach");
  await o.button("Save").click();
  await expect(page.locator("#editor")).toHaveCount(0);
  expect(await owner.call("GET", "payments")).toHaveLength(1);
});

test("An automation is switched on, run and reported", async ({ page, request }) => {
  const { owner } = await house(request), o = ui(page);
  await signIn(page, owner.email);
  await o.open("Automations");
  await o.button("Turn on: Daily business summary").click();
  await page.getByRole("dialog").getByLabel("Email", { exact: true }).check();
  await page.getByRole("dialog").getByRole("button", { name: "Turn on" }).click();
  await o.button("Run now: Daily business summary").click();
  await expect(page.locator(".toasts")).toContainText("Daily business summary has run");
  await page.getByRole("button", { name: "History", exact: true }).click();
  await expect(page.locator("tbody tr").filter({ hasText: "Daily business summary" })).toContainText("Succeeded");
  await o.go("Communications");
  await expect(page.locator("tbody tr").filter({ hasText: owner.email })).toContainText("Sent");
  expect((await mail(request, owner.email)).at(-1)!.text).toContain("Occupied beds: 1 of 4");
  await page.getByRole("button", { name: /^Notifications/ }).click();
  await expect(page.getByRole("dialog")).toContainText("Occupied beds: 1 of 4");
  await o.button("Mark all read").click();
  await expect(o.button("Mark all read")).toHaveCount(0);
  await page.screenshot({ path: shot("notifications") });
});

test("Gallery photos reach residents, and public enquiries reach the owner", async ({ page, browser, request, baseURL }) => {
  const { owner, email } = await house(request), o = ui(page);
  await signIn(page, owner.email);
  await o.open("Photo library");
  await page.getByLabel("Photo of").selectOption("Room");
  await page.getByLabel("Room", { exact: true }).selectOption({ label: "Room 101" });
  await page.getByLabel("Caption").fill("Morning light");
  await page.getByLabel("Image").setInputFiles(photo);
  await o.button("Upload photo").click();
  await expect(page.locator(".gallery")).toContainText("Morning light");
  await o.go("Properties");
  const link = (await page.locator(".public-link a").getAttribute("href"))!;

  const visitor = await browser.newPage({ baseURL });
  await signIn(visitor, email, "Resident@12345", true);
  await ui(visitor).open("My Room & Bed");
  await expect(visitor.getByRole("img", { name: "Morning light" })).toBeVisible();
  await visitor.goto(link);
  await expect(visitor.getByText("3 beds free")).toBeVisible();
  await visitor.screenshot({ path: shot("public-page"), fullPage: true });
  await visitor.getByLabel("Your name").fill("Devi");
  await visitor.getByLabel("Phone").fill("9000011111");
  await visitor.getByLabel("Sharing").selectOption("Double");
  await visitor.getByLabel("Move-in date").fill(today(4));
  await visitor.waitForTimeout(2100); // the form refuses anything filled in faster than a person could
  await visitor.getByRole("button", { name: "Send enquiry" }).click();
  await expect(visitor.getByRole("status").filter({ hasText: "ENQ-" })).toBeVisible();
  await visitor.close();
  await o.go("Bookings");
  await o.act("Devi", "Status");
  await o.save({ status: "Confirmed" });
  await o.open("Overview");
  await expect(page.locator("section.card").filter({ has: page.getByRole("heading", { name: "Upcoming check-ins" }) })).toContainText("Devi");
});
