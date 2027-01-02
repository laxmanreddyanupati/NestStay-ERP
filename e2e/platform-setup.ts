import { request } from "@playwright/test";
import { API, PLATFORM, totp } from "./controls";

// The platform account needs two-step verification before anything opens for it. It is switched on once, and every
// worker makes its codes from the same key. Only the private stack of scripts/e2e.sh has this account.
export default async function setup() {
  if (!process.env.E2E_MAIL) return;
  const http = await request.newContext();
  const call = async (path: string, data: object, token?: string) => {
    const response = await http.post(API + path, { data, headers: token ? { Authorization: `Bearer ${token}` } : {} });
    if (!response.ok()) throw new Error(`${path}: ${response.status()} ${await response.text()}`);
    return response.json();
  };
  const { accessToken } = await call("auth/login", PLATFORM);
  const { key } = await call("auth/mfa/setup", { password: PLATFORM.password }, accessToken);
  await call("auth/mfa/enable", { code: totp(key) }, accessToken);
  process.env.E2E_PLATFORM_KEY = key;
  await http.dispose();
}
