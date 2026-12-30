import { test, expect } from "@playwright/test";

for (const [role, module, fields] of [
  ["Accountant", "Expenses", { category: "Maintenance", subject: "Supplies", amount: "100", date: "2026-12-30" }],
  ["Receptionist", "Bookings", { name: "Visitor", phone: "9000000000", property: "Test House", sharing: "Double", date: "2026-12-30" }],
  ["SecurityStaff", "Visitors", { name: "Visitor", resident: "Resident", phone: "9000000000", date: "2026-12-30" }],
  ["HousekeepingStaff", "Housekeeping", { room: "101", subject: "Clean room", assignee: "Housekeeper", date: "2026-12-30" }],
  ["KitchenManager", "Menu", { day: "Monday", breakfast: "Idli", lunch: "Rice", dinner: "Chapati" }],
  ["MaintenanceStaff", "Complaints", { subject: "Leaking tap", priority: "High", details: "Bathroom tap" }],
] as const) {
  test(`${role} uses its property-scoped workspace`, async ({ page, request }) => {
    const api = "http://localhost:5050/api/";
    const suffix = `${role}-${Date.now()}`;
    const owner = `${suffix}@example.test`;
    const email = `staff-${suffix}@example.test`;
    const password = "StaffBrowser@123";
    expect((await request.post(api + "auth/signup", { data: { name: "Owner", workspace: "Role Tests", email: owner, password } })).status()).toBe(204);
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
    await page.getByRole("button", { name: module, exact: true }).click();
    await page.locator('select[name="propertyId"]').selectOption(String(property.id));
    for (const [key, value] of Object.entries(fields)) await page.locator(`input[name="${key}"]`).fill(value);
    await page.getByRole("button", { name: "Save record", exact: true }).click();
    await expect(page.getByRole("status")).toContainText("Record saved");
    await expect(page.locator("article")).toHaveCount(1);
    await page.getByRole("button", { name: /^Mark / }).last().click();
    await expect(page.getByRole("status")).toContainText("Status updated");
    await page.reload();
    await page.getByRole("button", { name: module, exact: true }).click();
    await expect(page.locator("article")).toHaveCount(1);
  });
}
