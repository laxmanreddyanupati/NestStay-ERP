import { createHmac } from "node:crypto";
import { expect, type APIRequestContext, type Page } from "@playwright/test";

export const API = process.env.E2E_API ?? "http://localhost:5050/api/";
export const PASSWORD = "Workspace@12345";
export const PLATFORM = { email: "platform@example.test", password: "Platform@12345" };
export const today = (offset = 0) => new Date(Date.now() + 330 * 60_000 + offset * 86_400_000).toISOString().slice(0, 10);
export const shot = (name: string) => `test-results/screens/${name}.png`;

// The code an authenticator app would show.
export function totp(secret: string, at = Date.now()) {
  const bits = [...secret.replace(/=+$/, "")].map((c) => "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".indexOf(c).toString(2).padStart(5, "0")).join("");
  const key = Buffer.from(bits.match(/.{8}/g)!.map((b) => parseInt(b, 2))), counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(at / 30_000)));
  const hash = createHmac("sha1", key).update(counter).digest(), offset = hash[19] & 15;
  return String((hash.readUInt32BE(offset) & 0x7fffffff) % 1_000_000).padStart(6, "0");
}

export function ui(page: Page) {
  const button = (name: string) => page.getByRole("button", { name, exact: true });
  const open = (name: string) => page.locator("nav").getByRole("button", { name, exact: true }).click();
  const go = async (name: string) => {
    await open(name);
    await expect(page.getByRole("table")).toBeVisible();
  };
  const input = (key: string) => page.locator('#editor [name="' + key + '"]');
  async function fill(fields: Record<string, string>) {
    for (const [key, value] of Object.entries(fields)) {
      const control = input(key);
      if ((await control.evaluate((el) => el.tagName)) === "SELECT") await control.selectOption({ label: value });
      else await control.fill(value);
    }
  }
  async function save(fields: Record<string, string> = {}, confirm = "Save") {
    await fill(fields);
    await button(confirm).click();
    await expect(page.locator("#editor")).toHaveCount(0);
    await expect(page.getByRole("table")).toBeVisible();
  }
  async function act(q: string, name: string) {
    await page.getByRole("searchbox").fill(q);
    await page.locator("tbody tr").filter({ hasText: q }).first().getByRole("button", { name, exact: true }).click();
  }
  return { button, open, go, input, fill, save, act };
}

// A caller for one signed-in person.
export async function as(request: APIRequestContext, email: string, password = PASSWORD, key?: string) {
  const session = await request.post(API + "auth/login", { data: { email, password, code: key && totp(key) } });
  expect(session.ok(), `sign in ${email}`).toBe(true);
  const headers = { Authorization: `Bearer ${(await session.json()).accessToken}` };
  return async (method: string, path: string, data?: unknown) => {
    const response = await request.fetch(API + path, { method, headers, data });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined : response.json();
  };
}

// The person who runs the platform. platform-setup.ts has switched two-step verification on.
export const platform = (request: APIRequestContext) => as(request, PLATFORM.email, PLATFORM.password, process.env.E2E_PLATFORM_KEY!);

let count = 0;
export const unique = () => `${Date.now().toString(36)}${process.pid.toString(36)}${count++}`;

export async function signUp(request: APIRequestContext, input: { name: string; workspace: string; email: string; password: string }) {
  const response = await request.post(API + "auth/signup", { data: input });
  expect([202, 204]).toContain(response.status());
  if (response.status() !== 202) return;
  let message: { text: string } | undefined;
  for (let i = 0; i < 40 && !message; i++) {
    const all: { to: string[]; text: string }[] = await (await request.get(process.env.E2E_MAIL!)).json();
    message = all.find((entry) => entry.to[0] === input.email && entry.text.includes("#signup="));
    if (!message) await new Promise((resolve) => setTimeout(resolve, 50));
  }
  expect(message, "sign-up confirmation mail").toBeDefined();
  const url = new URL(message!.text.match(/https?:\/\/[^\s]+#signup=[^\s]+/)![0]);
  const token = new URLSearchParams(url.hash.slice(1)).get("signup");
  const confirmed = await request.post(API + "auth/signup/confirm", { data: { token, password: input.password } });
  expect(confirmed.ok(), `confirm signup: ${confirmed.status()} ${await confirmed.text()}`).toBe(true);
}

// A new owner with their own empty workspace, so tests can run at the same time.
export async function workspace(request: APIRequestContext) {
  const id = unique(), email = `owner-${id}@example.test`;
  await signUp(request, { name: "Test Owner", workspace: `Workspace ${id}`, email, password: PASSWORD });
  return { id, email, call: await as(request, email) };
}

export async function signIn(page: Page, email: string, password = PASSWORD, resident = false) {
  await page.goto("/");
  if (resident) await page.getByRole("button", { name: "Resident Login" }).click();
  await page.getByLabel("Email", { exact: true }).fill(email);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
}

export async function signInPlatform(page: Page) {
  await signIn(page, PLATFORM.email, PLATFORM.password);
  await page.getByLabel("Authenticator or recovery code").fill(totp(process.env.E2E_PLATFORM_KEY!));
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
}

export async function mail(request: APIRequestContext, to: string) {
  const all: { to: string[]; subject: string; text: string }[] = await (await request.get(process.env.E2E_MAIL!)).json();
  return all.filter((m) => m.to[0] === to);
}

// The provider's window, drawn by the test. It pays at the stand-in provider, or is closed.
export async function provider(page: Page, request: APIRequestContext) {
  await page.exposeFunction("bankPay", async (order: string, status: string) => (await request.post(`${process.env.E2E_BANK}/test/pay`, { data: { order, status } })).json());
  await page.route("https://checkout.razorpay.com/**", (route) => route.fulfill({ contentType: "application/javascript", body: `window.Razorpay = class { constructor(o) { this.o = o; } open() { const box = document.createElement("div"); box.id = "bank"; box.style.cssText = "position:fixed;inset:0;z-index:99;background:#fff"; const add = (name, run) => { const b = document.createElement("button"); b.textContent = name; b.onclick = () => { box.remove(); run(); }; box.append(b); };
    add("Bank: approve", async () => { const r = await window.bankPay(this.o.order_id, "captured"); this.o.handler({ razorpay_payment_id: r.paymentId, razorpay_signature: r.signature }); });
    add("Bank: forged", async () => { const r = await window.bankPay(this.o.order_id, "created"); this.o.handler({ razorpay_payment_id: r.paymentId, razorpay_signature: "0".repeat(64) }); });
    add("Bank: close", () => this.o.modal.ondismiss()); document.body.append(box); } };` }));
}
