import { expect } from "@playwright/test";
import type { Page } from "@playwright/test";
export function ui(page: Page) {
  const button = (name: string) =>
    page.getByRole("button", { name, exact: true });
  const go = async (name: string) => {
    await page
      .locator("nav")
      .getByRole("button", { name, exact: true })
      .click();
    await expect(page.getByRole("table")).toBeVisible();
  };
  const input = (key: string) => page.locator('#editor [name="' + key + '"]');
  async function save(fields: Record<string, string> = {}, confirm = "Save") {
    for (const [key, value] of Object.entries(fields)) {
      const control = input(key);
      if ((await control.evaluate((el) => el.tagName)) === "SELECT")
        await control.selectOption({ label: value });
      else await control.fill(value);
    }
    await button(confirm).click();
    await expect(page.locator("#editor")).toHaveCount(0);
    await expect(page.getByRole("table")).toBeVisible();
  }
  async function act(q: string, name: string) {
    await page.getByRole("searchbox").fill(q);
    await page
      .locator("tbody tr")
      .filter({ hasText: q })
      .first()
      .getByRole("button", { name, exact: true })
      .click();
  }
  return { button, go, input, save, act };
}
