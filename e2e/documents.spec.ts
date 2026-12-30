import { test, expect } from "@playwright/test";

test("owner can open the private resident documents panel", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel("Email").fill("owner@neststay.local");
  await page.getByLabel("Password").fill("NestStay@123");
  await page.getByRole("button", { name: /sign in/i }).click();
  await expect(page.getByRole("heading", { name: /overview/i })).toBeVisible();
  await page.getByRole("button", { name: "Residents", exact: true }).click();
  await expect(page.getByRole("table")).toBeVisible();
  const row = page.locator("tbody tr").first();
  await row.getByRole("button", { name: /details/i }).click();
  await expect(page.getByRole("heading", { name: /documents/i })).toBeVisible();
  await expect(page.getByText(/private document vault/i)).toBeVisible();
  await expect(page.getByRole("button", { name: /upload document/i })).toBeVisible();
});
