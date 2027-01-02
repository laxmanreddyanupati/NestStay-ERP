const configured = import.meta.env.VITE_API_URL?.trim();
const base = configured
  ? `${/^[a-z][a-z\d+.-]*:\/\//i.test(configured) ? "" : "https://"}${configured}`.replace(/\/$/, "")
  : import.meta.env.PROD ? "https://neststay-erp-api.onrender.com" : "http://localhost:5050";

const ACCESS = "neststay_token", REFRESH = "neststay_refresh";
// What this workspace may use, and the name it goes by.
export type AccountState = { mode: "Open" | "ReadOnly" | "Closed"; message: string; plan: string; status: string; modules: string[]; features: string[]; onboarding: boolean };
export type BrandInfo = { name: string; color: string; accent: string; footer: string; email: string; phone: string; own: boolean; logo: boolean };
export type SessionUser = { account?: AccountState | null; brand?: BrandInfo | null; id: number; name: string; email: string | null; phone?: string | null; hasPassword?: boolean; role: string; tenantId: number; mustChangePassword: boolean; twoFactorEnabled?: boolean; permissions?: string[] | null };
export type Session = { accessToken: string; refreshToken: string; user: SessionUser };
export type Paged<T> = { items: T[]; page: number; pageSize: number; total: number };

export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly correlationId?: string, readonly mfaRequired = false) { super(message); }
}

export const hasSession = () => !!sessionStorage.getItem(ACCESS);
export function storeSession(session: Pick<Session, "accessToken" | "refreshToken">) {
  sessionStorage.setItem(ACCESS, session.accessToken);
  sessionStorage.setItem(REFRESH, session.refreshToken);
}
export function clearSession() {
  sessionStorage.removeItem(ACCESS);
  sessionStorage.removeItem(REFRESH);
}

async function failure(response: Response) {
  const text = await response.text();
  let problem: { message?: string; title?: string; correlationId?: string; mfaRequired?: boolean } = {};
  try { problem = JSON.parse(text); } catch { /* not every proxy error is JSON */ }
  return new ApiError(problem.message || problem.title || `The server returned an error (${response.status}).`, response.status, problem.correlationId, problem.mfaRequired);
}

async function reach(path: string, init: RequestInit) {
  try { return await fetch(`${base}/api/${path}`, init); }
  catch (error) {
    if ((error as Error).name === "AbortError") throw error;
    throw new ApiError("Cannot reach the NestStay API. Check your connection and try again.", 0);
  }
}

// Several requests can fail at once when the access token expires. They share one renewal.
let renewal: Promise<void> | undefined;
async function renew() {
  const refreshToken = sessionStorage.getItem(REFRESH);
  if (!refreshToken) return;
  const response = await reach("auth/refresh", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ refreshToken }) });
  if (response.status === 401) return;
  if (!response.ok) throw await failure(response);
  const session = await response.json();
  if (sessionStorage.getItem(REFRESH) === refreshToken) storeSession(session);
}

async function authorized(path: string, init: RequestInit & { headers?: Record<string, string> }, retry = true): Promise<Response> {
  const token = sessionStorage.getItem(ACCESS);
  const response = await reach(path, { ...init, headers: { ...init.headers, Authorization: `Bearer ${token}` } });
  if (response.status === 401) {
    if (retry) {
      if (token === sessionStorage.getItem(ACCESS)) await (renewal ??= renew().finally(() => { renewal = undefined; }));
      const next = sessionStorage.getItem(ACCESS);
      if (next && next !== token) return authorized(path, init, false);
    }
    clearSession();
    window.dispatchEvent(new Event("neststay:signed-out"));
  }
  if (!response.ok) throw await failure(response);
  return response;
}

const reading = new Map<string, Promise<unknown>>();
export function get<T>(path: string): Promise<T> {
  // Two parts of a screen asking for the same thing at the same moment share one request.
  const key = `${sessionStorage.getItem(ACCESS)}:${path}`;
  const current = reading.get(key);
  if (current) return current as Promise<T>;
  const next = authorized(path, {}).then((r) => r.json()).finally(() => { if (reading.get(key) === next) reading.delete(key); });
  reading.set(key, next);
  return next;
}

export async function send<T = unknown>(method: "POST" | "PUT" | "PATCH" | "DELETE", path: string, body?: unknown, idempotencyKey?: string): Promise<T> {
  const form = body instanceof FormData;
  const response = await authorized(path, {
    method,
    headers: { ...(body && !form ? { "Content-Type": "application/json" } : {}), ...(idempotencyKey ? { "Idempotency-Key": idempotencyKey } : {}) },
    body: form ? body : body === undefined ? undefined : JSON.stringify(body),
  // A read that began before this change may hold the old data, so nobody who asks from now on may share it.
  }).finally(() => reading.clear());
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

// Sign-in steps. No token is sent, and a 401 is an answer rather than the end of a session.
export async function open<T = unknown>(path: string, body?: unknown): Promise<T> {
  const response = await reach(path, body === undefined ? {} : { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  if (!response.ok) throw await failure(response);
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

// Pages opened from a secret link. The token goes in a header, never in the address sent to the server.
export type Secret = { header: string; token: string };
async function withSecret(path: string, secret: Secret, body?: unknown) {
  const form = body instanceof FormData;
  const response = await reach(path, { method: body === undefined ? "GET" : "POST", headers: { [secret.header]: secret.token, ...(body !== undefined && !form ? { "Content-Type": "application/json" } : {}) }, body: body === undefined ? undefined : form ? body : JSON.stringify(body) });
  if (!response.ok) throw await failure(response);
  return response;
}
export const openSecret = async <T = unknown>(path: string, secret: Secret, body?: unknown): Promise<T> => (await withSecret(path, secret, body)).json();
export const openSecretFile = async (path: string, secret: Secret) => (await withSecret(path, secret)).blob();
export const publicUrl = (path: string) => `${base}/api/${path}`;

export async function signOut() {
  try { await authorized("auth/logout", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ refreshToken: sessionStorage.getItem(REFRESH) }) }, false); }
  catch { /* the local session ends either way */ }
  finally { clearSession(); }
}

export const fetchBlob = async (path: string) => (await authorized(path, {})).blob();

export function saveBlob(blob: Blob, name: string) {
  const link = document.createElement("a");
  link.href = URL.createObjectURL(blob);
  link.download = name;
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 1000);
}

export async function download(path: string, name: string) {
  const response = await authorized(path, {});
  const header = response.headers.get("Content-Disposition") ?? "";
  const encoded = /filename\*=UTF-8''([^;]+)/i.exec(header)?.[1];
  saveBlob(await response.blob(), encoded ? decodeURIComponent(encoded) : /filename="?([^";]+)"?/i.exec(header)?.[1] ?? name);
}

export function query(params: Record<string, string | number | boolean | undefined | null>) {
  const entries = Object.entries(params).filter(([, v]) => v !== undefined && v !== null && v !== "").map(([k, v]) => [k, String(v)]);
  return entries.length ? "?" + new URLSearchParams(entries) : "";
}
