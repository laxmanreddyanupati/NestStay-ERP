import { beforeEach, expect, test, vi } from "vitest";
import { ApiError, get, hasSession, open, query, send, storeSession } from "./api";

const reply = (status: number, body: unknown, headers: Record<string, string> = {}) => new Response(status === 204 ? null : JSON.stringify(body), { status, headers });
const server = (handle: (path: string, init: RequestInit) => Response | Promise<Response>) => {
  const mock = vi.fn(async (url: string, init: RequestInit = {}) => handle(url.split("/api/")[1], init));
  vi.stubGlobal("fetch", mock);
  return mock;
};
const token = (init: RequestInit) => (init.headers as Record<string, string>).Authorization;
beforeEach(() => { sessionStorage.clear(); storeSession({ accessToken: "old", refreshToken: "r1" }); });

test("requests that expire together share one renewal and are then repeated", async () => {
  const mock = server((path, init) => path === "auth/refresh" ? reply(200, { accessToken: "new", refreshToken: "r2" }) : token(init) === "Bearer new" ? reply(200, { path }) : reply(401, {}));
  expect(await Promise.all([get("a"), get("b"), get("c")])).toEqual([{ path: "a" }, { path: "b" }, { path: "c" }]);
  expect(mock.mock.calls.filter(([url]) => String(url).endsWith("auth/refresh"))).toHaveLength(1);
  expect(sessionStorage.getItem("neststay_refresh")).toBe("r2");
});

test("a session that cannot be renewed ends once and tells the app", async () => {
  server(() => reply(401, { message: "Session ended" }));
  const ended = vi.fn();
  window.addEventListener("neststay:signed-out", ended);
  await expect(get("a")).rejects.toMatchObject({ status: 401, message: "Session ended" });
  expect(ended).toHaveBeenCalledOnce();
  expect(hasSession()).toBe(false);
});

test("the same read at the same moment is one request, and a later read asks again", async () => {
  const mock = server(() => reply(200, []));
  await Promise.all([get("rooms"), get("rooms")]);
  expect(mock).toHaveBeenCalledTimes(1);
  await get("rooms");
  expect(mock).toHaveBeenCalledTimes(2);
});

test("a read that began before a save is not reused after it", async () => {
  let answer = (_: Response) => {}, reads = 0;
  server((_path, init) => init.method === "POST" ? reply(200, {}) : ++reads === 1 ? new Promise<Response>((done) => { answer = done; }) : reply(200, { done: true }));
  const before = get("work/1");
  await send("POST", "work/1/check", {});
  expect(await get("work/1")).toEqual({ done: true });
  answer(reply(200, { done: false }));
  expect(await before).toEqual({ done: false });
});

test("errors carry the server's message and reference, whatever the body looks like", async () => {
  server(() => reply(409, { title: "Conflict", message: "Bed is occupied", correlationId: "abc" }));
  await expect(send("POST", "residents", {})).rejects.toMatchObject({ message: "Bed is occupied", status: 409, correlationId: "abc" });
  vi.stubGlobal("fetch", async () => new Response("<html>Bad gateway</html>", { status: 502 }));
  await expect(get("x")).rejects.toThrow("The server returned an error (502).");
  vi.stubGlobal("fetch", async () => { throw new TypeError("Failed to fetch"); });
  await expect(get("y")).rejects.toThrow("Cannot reach the NestStay API");
});

test("sign-in requests carry no token, and a refusal does not end a session", async () => {
  const mock = server(() => reply(401, { message: "Enter the code", mfaRequired: true }));
  const error = (await open("auth/login", {}).catch((e) => e)) as ApiError;
  expect(error).toBeInstanceOf(ApiError);
  expect(error.mfaRequired).toBe(true);
  expect(token(mock.mock.calls[0][1]!)).toBeUndefined();
  expect(hasSession()).toBe(true);
});

test("retry keys and uploads are sent correctly", async () => {
  const mock = server(() => reply(204, null));
  await send("POST", "payments", { amount: 1 }, "key-1");
  expect(mock.mock.calls[0][1]!.headers).toMatchObject({ "Idempotency-Key": "key-1", "Content-Type": "application/json" });
  await send("POST", "photos", new FormData());
  // The browser adds the multipart boundary itself.
  expect(mock.mock.calls[1][1]!.headers).not.toHaveProperty("Content-Type");
});

test("empty filters are left out of the address", () => expect(query({ page: 1, search: "", status: undefined, propertyId: null, name: "A & B" })).toBe("?page=1&name=A+%26+B"));
