import { expect, test } from "@playwright/test";
import { mail, shot, signIn, today, ui, workspace } from "./controls";

test.use({ actionTimeout: 12_000 });

test("A resident with no email is given access, activates by mobile and uses the portal", async ({ page, browser, request, baseURL }) => {
  const owner = await workspace(request), { button, go, fill, input, save, act } = ui(page), phone = "9" + String(Date.now()).slice(-9);
  const property = await owner.call("POST", "properties", { name: "Lakeside", location: "City", gender: "Women" });
  await owner.call("POST", "rooms", { propertyId: property.id, number: "1", floor: 1, capacity: 3, rent: 5000, isAc: false });
  await signIn(page, owner.email);
  await go("Residents");
  await button("Add resident").click();
  await input("portalEnabled").check();
  await fill({ name: "Mira Rao", phone, roomId: "Lakeside · 1", bed: "1" });
  await page.screenshot({ path: shot("mobile-admission") });
  await button("Save").click();
  await expect(page.getByText("They can now sign in with their mobile number.")).toBeVisible();
  await act("Mira Rao", "Details");
  await expect(page.locator("#editor")).toContainText("Waiting for first sign-in (mobile)");
  await button("Close").click();

  const resident = await browser.newPage({ baseURL, viewport: { width: 390, height: 844 } }), r = ui(resident);
  await resident.goto("/");
  await r.button("Resident Login").click();
  await resident.screenshot({ path: shot("mobile-login") });
  await r.button("Sign in with mobile OTP").click();
  await resident.getByLabel("Mobile number").fill(phone);
  await r.button("Send code").click();
  await resident.getByLabel("6 digit code").fill((await resident.locator(".dev-code strong").textContent())!);
  await r.button("Verify and sign in").click();
  await expect(resident.getByRole("heading", { name: "Hello, Mira" })).toBeVisible();
  await resident.getByLabel("Resident navigation").selectOption("Security");
  await expect(resident.getByText("there is no password to remember")).toBeVisible();
  await expect(resident.getByLabel("Current password")).toHaveCount(0);

  await act("Mira Rao", "Manage login");
  await save({ loginAction: "Deactivate" });
  await resident.reload();
  await expect(resident.getByRole("status").filter({ hasText: "You have been signed out" })).toBeVisible();
  await act("Mira Rao", "Manage login");
  await save({ loginAction: "Activate or reset" });
  await expect(page.getByText("They can now sign in with their mobile number.")).toBeVisible();
  expect((await mail(request, owner.email)).filter((m) => !m.text.includes("#signup="))).toHaveLength(0);

  // Someone else already living there asks for access with only their number.
  const second = "8" + phone.slice(1);
  await owner.call("POST", "residents", { name: "Asha Das", phone: second, roomId: (await owner.call("GET", "rooms"))[0].id, bed: 2, joinedOn: today(), deposit: 0 });
  await r.button("Resident Login").click();
  await r.button("Request access").click();
  await resident.getByLabel("Mobile number").fill(second);
  await r.button("Request access").click();
  await expect(resident.getByRole("status").filter({ hasText: "submitted for owner review" })).toBeVisible();
  await go("Account activation");
  await expect(page.locator("tbody")).toContainText(`Mobile ${second}`);
  await page.locator("tbody tr").getByRole("button", { name: "Approve" }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Approve" }).click();
  await expect(page.getByText("Approved. They can now sign in with their mobile number.")).toBeVisible();
  await resident.close();
});
