import { test, expect } from "@playwright/test";
import { shot } from "./controls";

test("capture premium desktop and mobile application screens", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("heading", { name: "Welcome to NestStay" })).toBeVisible();
  await page.screenshot({ path: shot("premium-login"), fullPage: true });

  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByText("Occupancy rate")).toBeVisible();
  await page.screenshot({ path: shot("premium-owner-dashboard"), fullPage: true });

  await page.getByRole("button", { name: "Rooms", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Rooms & bed availability" })).toBeVisible();
  await page.screenshot({ path: shot("premium-rooms"), fullPage: true });

  await page.getByRole("button", { name: "Bookings", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Booking enquiries" })).toBeVisible();
  await page.screenshot({ path: shot("premium-bookings"), fullPage: true });

  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole("button", { name: "Open menu" }).click();
  await page.getByRole("button", { name: "Overview", exact: true }).click();
  await page.screenshot({ path: shot("premium-owner-mobile"), fullPage: true });
  const ownerOverflow = await page.evaluate(() => document.documentElement.scrollWidth > innerWidth);
  expect(ownerOverflow).toBe(false);

});
