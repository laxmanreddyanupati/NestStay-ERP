import { test, expect } from "@playwright/test";

test("capture premium desktop and mobile application screens", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("heading", { name: "Welcome to NestStay" })).toBeVisible();
  await page.screenshot({ path: "screenshots/premium-login.png", fullPage: true });

  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByText("Occupancy rate")).toBeVisible();
  await page.screenshot({ path: "screenshots/premium-owner-dashboard.png", fullPage: true });

  await page.getByRole("button", { name: "Rooms", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Rooms & bed availability" })).toBeVisible();
  await page.screenshot({ path: "screenshots/premium-rooms.png", fullPage: true });

  await page.getByRole("button", { name: "Bookings", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Booking enquiries" })).toBeVisible();
  await page.screenshot({ path: "screenshots/premium-bookings.png", fullPage: true });

  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole("button", { name: "Open menu" }).click();
  await page.getByRole("button", { name: "Overview", exact: true }).click();
  await page.screenshot({ path: "screenshots/premium-owner-mobile.png", fullPage: true });
  const ownerOverflow = await page.evaluate(() => document.documentElement.scrollWidth > innerWidth);
  expect(ownerOverflow).toBe(false);

});
