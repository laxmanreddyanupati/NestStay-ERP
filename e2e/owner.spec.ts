import { test, expect } from "@playwright/test";
test.beforeEach(async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByText("Occupancy rate")).toBeVisible();
});
test("Owner dashboard", async ({ page }) => {
  await page.screenshot({
    animations: "disabled",
    path: "screenshots/overview.png",
  });
  await page.setViewportSize({ width: 375, height: 844 });
  const drawer = page.locator(".sidebar");
  await expect(drawer).toHaveCSS("box-shadow", "none");
  await page.screenshot({
    animations: "disabled",
    path: "screenshots/mobile.png",
    fullPage: true,
  });
  await page.getByLabel("Open menu").click();
  await expect(drawer).not.toHaveCSS("box-shadow", "none");
  await page.screenshot({ animations: "disabled", path: "screenshots/mobile-menu.png" });
  await page.getByRole("button", { name: "Residents", exact: true }).click();
  await expect(page.getByRole("table")).toBeVisible();
});

import {ui} from "./controls";
test("Branch, room, admission, partial receipt, settlement and archive", async ({
  page,
}) => {
  const { button, go, input, save, act } = ui(page);
  const id = String(Date.now()).slice(-7),
    property = "Lake " + id,
    name = "Asha " + id;
  await go("Properties");
  await button("Add new").click();
  await save({ name: property, location: "Madhapur", gender: "Co-living" });
  await act(property, "Edit");
  await save({ location: "Jubilee Hills" });
  await go("Rooms");
  await button("Add new").click();
  await save({
    propertyId: property,
    number: id,
    floor: "1",
    capacity: "2",
    rent: "1000.50",
  });
  await act(property, "Edit");
  await input("isAc").check();
  await save();
  await go("Residents");
  await button("Add resident").click();
  await save({
    name,
    phone: "987" + id,
    roomId: property + " · " + id,
    bed: "1",
    deposit: "1500",
  });
  await act(name, "Edit");
  await save({ organization: "Studio" });
  await act(name, "Transfer");
  await save({ roomId: property + " · " + id, bed: "2" });
  await go("Move-outs");
  await button("Add new").click();
  await save({
    residentId: name + " · " + property + " / " + id + " / 2",
    details: "Relocation",
  });
  await act(name, "Status");
  await save({ status: "Approved" });
  await go("Residents");
  await act(name, "Deposit");
  await save({ amount: "100" });
  await go("Payments");
  await act(name, "Collect");
  await save({ amount: "200.25", method: "Cash", reference: id });
  await go("Receipts");
  const download = page.waitForEvent("download");
  await act(name, "Receipt PDF");
  expect((await download).suggestedFilename()).toMatch(/\.pdf$/);
  await go("Residents");
  await act(name, "Checkout");
  await expect(input("applyRent")).toHaveValue("800.25");
  await input("damage").fill("50");
  await expect(input("refund")).toHaveValue("749.75");
  await expect(page.locator("#editor .tools")).toContainText("Refund ₹749.75");
  await page.screenshot({ path: "screenshots/checkout.png" });
  await save({}, "Confirm checkout");
  await page.getByRole("searchbox").fill(name);
  await expect(page.locator("tbody")).toContainText("Checked out");
  await go("Ledger");
  await page.getByRole("searchbox").fill(name);
  await expect(page.locator("tbody")).toContainText("749.75");
  for (const p of ["Rooms", "Properties"]) {
    await go(p);
    await act(property, "Archive");
    await save({}, "Confirm archive");
  }
});
test("Complaint assignment, status, archive and audit filters", async ({
  page,
}) => {
  const { button, go, save, act } = ui(page);
  const subject = "Tap " + Date.now();
  await go("Maintenance");
  await button("Add new").click();
  await save({ subject, details: "Kitchen leak", priority: "High" });
  await act(subject, "Edit");
  await save({ assignee: "Facilities" });
  await act(subject, "Status");
  await save({ status: "Assigned" });
  await act(subject, "Archive");
  await save({}, "Confirm archive");
  await go("Audit");
  await page.getByPlaceholder("Action").fill("Archive");
  await page.getByPlaceholder("Module").fill("complaints");
  await expect(page.locator("tbody")).toContainText(/complaints/i);
  await page.screenshot({ path: "screenshots/audit.png" });
});
test("Notices publish and lock", async ({ page }) => {
  const { button, go, save, act } = ui(page);
  await go("Notices");
  const subject = "Maintenance window " + Date.now();
  await button("Add new").click();
  await save({ subject, details: "Water tank cleaning" });
  await act(subject, "Status");
  await save({ status: "Published" });
  await page.getByRole("searchbox").fill(subject);
  await expect(page.locator("tbody")).toContainText("Published");
  await expect(page.locator("tbody")).not.toContainText("Edit");
});
test("Electricity totals and billing lock", async ({ page }) => {
  const { button, go, save, act,input } = ui(page);
  await go("Electricity");
  const room = "Unit " + Date.now();
  await button("Add new").click();
  await input("residentId").selectOption({index:1});
  await save({ room, previous: "20", current: "26", rate: "7.50" });
  await act(room, "Status");
  await save({ status: "Billed" });
  await page.getByRole("searchbox").fill(room);
  await expect(page.locator("tbody")).toContainText("45");
  await expect(page.locator("tbody")).not.toContainText("Edit");
});
test("Expenses are immutable and reports export", async ({ page }) => {
  const { button, go, save } = ui(page);
  await go("Expenses");
  const subject = "Supplies " + Date.now();
  await button("Add new").click();
  await save({ category: "Cleaning", subject, amount: "100" });
  await page.getByRole("searchbox").fill(subject);
  await expect(page.locator("tbody")).toContainText(subject);
  await expect(page.locator("tbody")).not.toContainText("Edit");
  await go("Reports");
  const file = page.waitForEvent("download");
  await button("Export CSV").click();
  expect((await file).suggestedFilename()).toBe("Reports.csv");
});
test("Operations navigation, theme and logout", async ({ page }) => {
  const { button, go } = ui(page);
  for (const p of [
    "Food",
    "Visitors",
    "Housekeeping",
    "Laundry",
    "Staff",
    "Inventory",
    "Bookings",
    "Move-outs",
  ]) {
    await go(p);
    await button("Add new").click();
    await expect(page.locator("#editor")).toBeVisible();
    await button("Cancel").click();
  }
  await button("Toggle theme").click();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
  await button("Sign out").click();
  await expect(button("Sign in")).toBeVisible();
});
