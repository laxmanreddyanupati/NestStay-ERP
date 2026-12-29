import { test, expect } from "@playwright/test";
import { ui } from "./controls";
test("Owner and resident exchange requests, billing and receipts", async ({
  page,
  browser,
  request,
}) => {
  const { go, save, act, button, input } = ui(page);
  const key = String(Date.now()),
    name = "Portal " + key,
    email = key + "@example.test",
    room = key.slice(-8);
  const temporary = "Initial!" + key,
    password = "Changed!" + key;
  await page.goto("/");
  await button("Sign in").click();
  await go("Rooms");
  await button("Add new").click();
  await save({
    propertyId: "NestStay Gachibowli",
    number: room,
    floor: "2",
    capacity: "3",
    rent: "1000",
  });
  await go("Residents");
  await button("Add resident").click();
  await input("portalEnabled").check();
  await save({
    name,
    email,
    phone: "9876543210",
    roomId: "NestStay Gachibowli · " + room,
    bed: "1",
    deposit: "1500",
    temporaryPassword: temporary,
  });
  await go("Payments");
  await act(name, "Collect");
  await save({ amount: "250", method: "Cash", reference: key });
  const resident = await browser.newPage();
  await resident.goto("http://localhost:5173");
  await resident.getByRole("button", { name: "Resident Login" }).click();
  await resident.getByLabel("Email", { exact: true }).fill(email);
  await resident.getByLabel("Password", { exact: true }).fill(temporary);
  await resident.getByRole("button", { name: "Sign in" }).click();
  await resident.getByLabel("Temporary password").fill(temporary);
  await resident.getByLabel("New password").fill(password);
  await resident.getByRole("button", { name: "Change password" }).click();
  await expect(resident.getByRole("heading", { name: "Set your new password to continue" })).toBeHidden();
  await expect(resident.locator(".resident-app .welcome")).toBeVisible();
  await resident.screenshot({ path: "screenshots/premium-resident-portal.png", fullPage: true });
  await resident.setViewportSize({ width: 390, height: 844 });
  const portalOverflow = await resident.evaluate(() => document.documentElement.scrollWidth > innerWidth);
  expect(portalOverflow).toBe(false);
  await resident.screenshot({ path: "screenshots/premium-resident-mobile.png", fullPage: true });
  await resident.setViewportSize({ width: 1440, height: 960 });
  const nav = async (p: string) => {
    await resident.getByLabel("Resident navigation").selectOption(p);
    await expect(
      resident.getByRole("heading", { name: p, exact: true }),
    ).toBeVisible();
  };
  const shot = async (p: string) =>
    resident.screenshot({ path: "screenshots/resident-" + p + ".png" });
  await nav("My Profile");
  await expect(resident.locator("dl")).toContainText(email);
  await shot("profile");
  await nav("My Room & Bed");
  await expect(resident.locator("main")).toContainText(room);
  await nav("Rent & Payments");
  await expect(resident.locator("tbody")).toContainText("750");
  await nav("Payment History");
  const download = resident.waitForEvent("download");
  await resident.getByText(/Download PDF/).click();
  expect((await download).suggestedFilename()).toMatch(/pdf$/);
  await shot("payments");
  await nav("Security Deposit");
  await expect(resident.locator("tbody")).toContainText("Collection");
  await nav("Deposit Refund Status");
  await expect(resident.locator("main")).toContainText("pending checkout");
  const link = name + " · NestStay Gachibowli / " + room + " / 1";
  await go("Electricity");
  await button("Add new").click();
  await save({
    residentId: link,
    room,
    previous: "100",
    current: "110",
    rate: "5",
  });
  await act(room, "Status");
  await save({ status: "Billed" });
  await go("Food");
  await button("Add new").click();
  await save({
    day: "Monday",
    breakfast: "Idli " + key,
    lunch: "Rice",
    dinner: "Dosa",
  });
  await act(key, "Status");
  await save({ status: "Published" });
  await go("Notices");
  await button("Add new").click();
  await save({ subject: key, details: "Water schedule" });
  await act(key, "Status");
  await save({ status: "Published" });
  await resident.reload();
  await nav("Electricity Charges");
  await expect(resident.locator("tbody")).toContainText("50");
  await nav("Weekly Food Menu");
  await expect(resident.locator("tbody")).toContainText("Idli " + key);
  await nav("Announcements");
  await expect(resident.locator("tbody")).toContainText(key);
  for (const [section, owner, status] of [
    ["Complaints", "Maintenance", "Resolved"],
    ["Laundry Requests", "Laundry", "Delivered"],
    ["Visitor Requests", "Visitors", "Checked in"],
    ["Vacating Requests", "Move-outs", "Approved"],
  ]) {
    await nav(section);
    if (section !== "Vacating Requests")
      await resident.getByLabel("Subject or visitor name").fill(key);
    await resident
      .getByLabel(
        section === "Visitor Requests" ? "Contact phone" : "Details",
        { exact: true },
      )
      .fill(section === "Visitor Requests" ? "9999999999" : key);
    await resident.getByRole("button", { name: "Submit request" }).click();
    await expect(resident.locator("tbody")).toContainText(key);
    await page.reload();
    await go(owner);
    await act(key, "Status");
    await save({ status });
    await resident.reload();
    await nav(section);
    await expect(resident.locator("tbody")).toContainText(status);
    await shot(owner);
  }
  await nav("Room Transfer Requests");
  const rooms = resident.getByLabel("Available room");
  await rooms.selectOption(
    (await rooms
      .locator("option")
      .filter({ hasText: room })
      .getAttribute("value")) as string,
  );
  await resident.getByLabel("Bed number").fill("2");
  await resident.getByLabel("Reason").fill(key);
  await resident.getByRole("button", { name: "Request transfer" }).click();
  await expect(resident.locator("tbody")).toContainText("Requested");
  await go("Transfers");
  await act(key, "Status");
  await save({ status: "Approved" });
  await resident.reload();
  await nav("My Room & Bed");
  await expect(resident.locator("main")).toContainText("Bed 2");
  const token = await resident.evaluate(() =>
    sessionStorage.getItem("neststay_token"),
  );
  const headers = { Authorization: "Bearer " + token };
  expect(
    (
      await request.get("http://localhost:5050/api/dashboard", { headers })
    ).status(),
  ).toBe(403);
  // An owner payment for the other, seeded resident must be inaccessible.
  await go("Payments");
  await act("Demo Resident", "Collect");
  const response = page.waitForResponse(
    (r) => r.url().endsWith("/api/payments") && r.request().method() === "POST",
  );
  await save({ amount: "1", method: "Cash" });
  const other = await (await response).json();
  expect(
    (
      await request.get(
        "http://localhost:5050/api/resident/receipts/" + other.id,
        { headers },
      )
    ).status(),
  ).toBe(404);
  await nav("Payment History");
  await expect(resident.locator("tbody tr")).toHaveCount(1);
  await go("Residents");
  await act(name, "Manage login");
  await save({ loginAction: "Deactivate" });
  expect(
    (
      await request.get("http://localhost:5050/api/resident/dashboard", {
        headers,
      })
    ).status(),
  ).toBe(401);
  await act(name, "Manage login");
  await input("loginAction").selectOption("Activate or reset");
  await save({ temporaryPassword: "Reset!" + key });
  const reset = await request.post("http://localhost:5050/api/auth/login", {
    data: { email, password: "Reset!" + key },
  });
  expect(reset.status()).toBe(200);
  expect((await reset.json()).user.mustChangePassword).toBe(true);
  expect(
    (
      await request.get("http://localhost:5050/api/resident/dashboard", {
        headers,
      })
    ).status(),
  ).toBe(401);
  await act(name, "Checkout");
  await save({ damage: "50" }, "Confirm checkout");
  await go("Ledger");
  await page.getByRole("searchbox").fill(name);
  await expect(page.locator("tbody")).toContainText("700");
  await page.screenshot({ path: "screenshots/owner-settlement.png" });
  await resident.close();
});
