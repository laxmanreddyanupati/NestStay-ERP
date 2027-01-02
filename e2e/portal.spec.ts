import { test, expect } from "@playwright/test";
import { mail, ui } from "./controls";

const residentInbox = process.env.NESTSTAY_E2E_RESIDENT_EMAIL;

test("Owner emails resident login details; residents can only sign in", async ({
  page,
  browser,
  request,
  baseURL,
}) => {
  test.skip(!residentInbox, "Set NESTSTAY_E2E_RESIDENT_EMAIL to a deliverable test inbox.");
  const { go, save, act, button, input } = ui(page);
  const key = String(Date.now());
  const name = "Portal " + key;
  const email = residentInbox!.replace("@", "+" + key + "@");
  const room = key.slice(-8);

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
  });
  await expect(page.getByText("Resident login details emailed successfully")).toBeVisible();

  await act(name, "Manage login");
  await input("loginAction").selectOption("Deactivate");
  await save({});
  await act(name, "Manage login");
  await input("loginAction").selectOption("Activate or reset");
  await save({});
  await expect(page.getByText("Resident login details emailed successfully")).toBeVisible();

  const resident = await browser.newPage();
  await resident.goto(baseURL!);
  await resident.getByRole("button", { name: "Resident Login" }).click();
  await expect(resident.getByText(/Your PG owner will email your login details/)).toBeVisible();
  await expect(resident.getByRole("button", { name: "Resident sign up" })).toHaveCount(0);
  await expect(resident.getByRole("button", { name: "Sign in", exact: true })).toBeVisible();
  const messages = await mail(request, email);
  expect(messages).toHaveLength(2);
  const password = messages[1].text.match(/Temporary password: (\S+)/)![1];
  await resident.getByLabel("Email", { exact: true }).fill(email);
  await resident.getByLabel("Password", { exact: true }).fill(password);
  await resident.getByRole("button", { name: "Sign in", exact: true }).click();
  await resident.getByLabel("Temporary password", { exact: true }).fill(password);
  await resident.getByLabel("New password", { exact: true }).fill("ResidentNew@123");
  await resident.getByLabel("Confirm password", { exact: true }).fill("ResidentNew@123");
  await resident.getByRole("button", { name: "Save password" }).click();
  await expect(resident.getByRole("heading", { name: "Hello, Portal" })).toBeVisible();
  await resident.close();
});
