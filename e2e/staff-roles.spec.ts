import { test, expect } from "@playwright/test";
import { API, signUp, ui } from "./controls";

for (const [role, module, fields] of [
  ["Accountant", "Expenses", { category: "Maintenance", subject: "Supplies", amount: "100", date: "2026-12-30" }],
  ["Receptionist", "Bookings", { name: "Visitor", phone: "9000000000", property: "Test House", sharing: "Double", date: "2026-12-30" }],
  ["SecurityStaff", "Visitors", { name: "Visitor", resident: "Resident", phone: "9000000000" }],
  ["HousekeepingStaff", "Housekeeping", { room: "101", subject: "Clean room", assignee: "Housekeeper", date: "2026-12-30" }],
  ["KitchenManager", "Food", { day: "Monday", breakfast: "Idli", lunch: "Rice", dinner: "Chapati" }],
  ["MaintenanceStaff", "Maintenance", { subject: "Leaking tap", priority: "High", details: "Bathroom tap" }],
  ["Warden", "Visitors", { name: "Visitor", resident: "Resident", phone: "9000000000" }],
] as const) {
  test(`${role} uses its property-scoped workspace`, async ({ page, request }) => {
    const api = API;
    const suffix = `${role}-${Date.now()}`;
    const owner = `${suffix}@example.test`;
    const email = `staff-${suffix}@example.test`;
    const password = "StaffBrowser@123";
    await signUp(request, { name: "Owner", workspace: "Role Tests", email: owner, password });
    const session = await (await request.post(api + "auth/login", { data: { email: owner, password } })).json();
    const headers = { Authorization: `Bearer ${session.accessToken}` };
    const property = await (await request.post(api + "properties", { headers, data: { name: "Test House", location: "Hyderabad", gender: "Co-living" } })).json();
    const staff = await (await request.post(api + "staff-access", { headers, data: { name: "Department Staff", email, temporaryPassword: password, role } })).json();
    expect((await request.put(api + `staff-access/${staff.id}/properties`, { headers, data: [property.id] })).status()).toBe(204);
    await page.goto("/");
    await page.getByLabel("Email", { exact: true }).fill(email);
    await page.getByLabel("Password", { exact: true }).fill(password);
    await page.getByRole("button", { name: "Sign in", exact: true }).click();
    await page.getByLabel("Temporary password", { exact: true }).fill(password);
    await page.getByLabel("New password", { exact: true }).fill("ChangedStaff@123");
    await page.getByLabel("Confirm password", { exact: true }).fill("ChangedStaff@123");
    await page.getByRole("button", { name: "Save password" }).click();
    await expect(page.getByRole("heading", { name: "Assigned properties" })).toBeVisible();
    await expect(page.getByRole("button", { name: "Staff access", exact: true })).toHaveCount(0);
    const { go, button, fill, act } = ui(page);
    await go(module);
    await button("Add new").click();
    await fill({ propertyId: "Test House", ...fields });
    await button("Save").click();
    await expect(page.getByRole("status").filter({ hasText: "Saved successfully" })).toBeVisible();
    await expect(page.locator("tbody tr")).toHaveCount(1);
    if (module === "Visitors") {
      // The gate has one button for the next step instead of a list of statuses.
      await expect(page.locator("tbody")).toContainText("Checked in");
      await button("Check out Visitor").click();
      await expect(page.getByRole("status").filter({ hasText: "Visitor: checked out" })).toBeVisible();
      await page.reload();
      await go(module);
      await button("All visits").click();
      await expect(page.locator("tbody tr")).toHaveCount(1);
      await expect(page.locator("tbody")).toContainText("Checked out");
      return;
    }
    const first = Object.values(fields)[0];
    await act(first, "Status");
    // Every step offered must be accepted, including the last one in the list.
    const options = await page.locator('#editor [name="status"] option:not([value=""])').allTextContents();
    expect(options.length).toBeGreaterThan(0);
    await page.locator('#editor [name="status"]').selectOption(options.at(-1)!);
    await button("Save").click();
    await expect(page.getByRole("status").filter({ hasText: "Status updated" })).toBeVisible();
    await page.reload();
    await go(module);
    await expect(page.locator("tbody tr")).toHaveCount(1);
    await expect(page.locator("tbody")).toContainText(options.at(-1)!);
  });
}
