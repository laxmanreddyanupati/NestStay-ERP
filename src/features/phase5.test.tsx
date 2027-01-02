import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeAll, beforeEach, expect, test, vi } from "vitest";
import { Connection, PushPanel } from "../app/Device";
import { WorkspaceProvider, type Workspace } from "../app/workspace";
import { storeSession } from "../lib/api";
import { Form, SelectField, ToastProvider } from "../ui";
import { AutomationsPage } from "./admin/Autopilot";
import IntegrationsPage from "./admin/IntegrationsPage";
import { PreferencesPanel } from "./communications";
import BillingPage from "./finance/BillingPage";

beforeAll(() => { HTMLDialogElement.prototype.showModal ??= function () { this.open = true; }; HTMLDialogElement.prototype.close ??= function () { this.open = false; }; });
beforeEach(() => { sessionStorage.clear(); storeSession({ accessToken: "a", refreshToken: "r" }); });
afterEach(cleanup);

type Call = { method: string; path: string; body: unknown };
// An invented server. Each test says what it answers.
function server(answer: (call: Call) => unknown) {
  const calls: Call[] = [];
  vi.stubGlobal("fetch", async (url: string, init: RequestInit = {}) => {
    const call = { method: init.method ?? "GET", path: url.split("/api/")[1], body: typeof init.body === "string" ? JSON.parse(init.body) : undefined };
    calls.push(call);
    const result = answer(call);
    return result instanceof Response ? result : new Response(JSON.stringify(result), { status: 200 });
  });
  return calls;
}
const workspace = { user: { id: 1, name: "A", role: "Owner" }, owner: true, management: true, properties: [{ id: 1, name: "Palm Court", location: "", gender: "" }], go: vi.fn(), revision: 0, changed: vi.fn(), entry: {} } as unknown as Workspace;
const show = (node: React.ReactNode) => render(<ToastProvider><WorkspaceProvider value={workspace}>{node}</WorkspaceProvider></ToastProvider>);

const automation = { key: "payment-due-soon", name: "Upcoming payment reminder", description: "Lists rent.", cadence: "Daily", enabled: false, always: false, dueDay: 5, runHour: 6, runMinute: 0, timeZone: "Asia/Kolkata", leadDays: 3,
  channels: ["InApp"], channelOptions: ["InApp", "Email", "SMS"], recipients: "Owners", recipientOptions: ["Owners", "OwnersAndResidents"], canEmail: true, email: false, nextAt: null, targets: null, propertySpecific: true };
const overview = { automations: [automation, { ...automation, key: "scheduled-moves", name: "Planned moves", enabled: true, always: true, channelOptions: [], recipientOptions: [] }], completedToday: 4, handledToday: 9, minutesSaved: 75, failed: 0, upcoming: [] };

test("an automation is saved with the time, people and channels that were chosen", async () => {
  const user = userEvent.setup(), calls = server((c) => c.method === "PUT" ? new Response(null, { status: 204 }) : overview);
  show(<AutomationsPage />);
  // The figure is a guess, and is called one.
  expect(await screen.findByText("Time saved today (estimate)")).toBeTruthy();
  expect(screen.getByText("1 h 15 min")).toBeTruthy();
  // Work that the product depends on has no switch.
  expect(screen.queryByRole("button", { name: /(Turn on|Settings): Planned moves/ })).toBeNull();
  await user.click(screen.getByRole("button", { name: "Turn on: Upcoming payment reminder" }));
  await user.clear(screen.getByLabelText("Days ahead"));
  await user.type(screen.getByLabelText("Days ahead"), "7");
  await user.selectOptions(screen.getByLabelText("Send to"), "OwnersAndResidents");
  await user.click(screen.getByLabelText("Email"));
  await user.click(screen.getByRole("button", { name: "Turn on" }));
  await waitFor(() => expect(calls.some((c) => c.method === "PUT")).toBe(true));
  expect(calls.find((c) => c.method === "PUT")).toMatchObject({ path: "automations/payment-due-soon", body: { enabled: true, runHour: 6, runMinute: 0, leadDays: 7, channels: ["InApp", "Email"], recipients: "OwnersAndResidents", timeZone: "Asia/Kolkata" } });
});

test("a service that is not connected says what it needs and cannot be tested", async () => {
  const row = { mode: "Off", connectivity: "Not connected", lastSuccess: null, lastTest: null, usage: 0, pending: 2, failures: 0, attention: "2 waiting for this service.", requirements: "An approved sender.", configured: false, canTest: false };
  const calls = server((c) => c.method === "POST" ? { ok: false, message: "The service did not accept the connection." } : [{ ...row, key: "SMS", name: "SMS" }, { ...row, key: "Email", name: "Email", configured: true, canTest: true, mode: "Sandbox", attention: null }]);
  show(<IntegrationsPage />);
  expect(await screen.findByText(/Needed: An approved sender/)).toBeTruthy();
  expect(screen.queryByRole("button", { name: "Test connection: SMS" })).toBeNull();
  await userEvent.click(screen.getByRole("button", { name: "Test connection: Email" }));
  expect((await screen.findByRole("alert")).textContent).toContain("did not accept");
  expect(calls.filter((c) => c.method === "POST").map((c) => c.path)).toEqual(["integrations/Email/test"]);
});

test("texts and WhatsApp messages start switched off, and quiet hours can be cleared", async () => {
  const calls = server((c) => c.method === "PUT" ? new Response(null, { status: 204 }) : { email: true, push: true, whatsApp: false, sms: false, quietStart: 22, quietEnd: 7, timeZone: "Asia/Kolkata" });
  show(<PreferencesPanel />);
  expect((await screen.findByLabelText<HTMLInputElement>(/WhatsApp messages/)).checked).toBe(false);
  await userEvent.selectOptions(screen.getByLabelText(/Quiet from/), "");
  await userEvent.selectOptions(screen.getByLabelText(/Quiet until/), "");
  await userEvent.click(screen.getByRole("button", { name: "Save preferences" }));
  await waitFor(() => expect(calls.find((c) => c.method === "PUT")?.body).toEqual({ email: true, push: true, whatsApp: false, sms: false, quietStart: null, quietEnd: null, timeZone: "Asia/Kolkata" }));
});

test("a saved choice survives saving before the list of choices has arrived", async () => {
  const save = vi.fn(async () => {});
  const form = (options: { value: number; label: string }[]) => <ToastProvider><Form submit="Save" onSubmit={save}><SelectField key={options.length} label="Supplier" name="vendorId" optional placeholder="Not set" defaultValue={7} options={options} /></Form></ToastProvider>;
  const view = render(form([]));
  await userEvent.click(screen.getByRole("button", { name: "Save" }));
  expect(save).toHaveBeenLastCalledWith({ vendorId: "7" }, expect.anything(), expect.anything());
  view.rerender(form([{ value: 7, label: "Fresh Foods" }]));
  expect(screen.getByRole("option", { selected: true }).textContent).toBe("Fresh Foods");
  expect(screen.queryByText("Current choice")).toBeNull();
});

test("rent cannot be issued from the figures of a month that is no longer chosen", async () => {
  const calls = server((c) => c.path === "billing/preview" ? { count: 1, total: 5000, rent: 5000, extras: 0, discounts: 0, advance: 0, invoices: [{ residentId: 1, key: "k", resident: "Asha", property: "Palm Court", room: "101", periodStart: "2027-01-01", periodEnd: "2027-01-31", dueDate: "2027-01-05", total: 5000, outstanding: 0, advance: 0, lines: [] }] } : { added: 1 });
  show(<BillingPage />);
  await screen.findByRole("button", { name: "Issue 1 invoice" });
  fireEvent.change(screen.getByLabelText("Month"), { target: { value: "2027-05" } });
  expect(screen.queryByRole("button", { name: /^Issue/ })).toBeNull();
  await userEvent.click(await screen.findByRole("button", { name: "Issue 1 invoice" }));
  await waitFor(() => expect(calls.find((c) => c.path === "billing/confirm")?.body).toMatchObject({ month: "2027-05", expectedTotal: 5000 }));
});

test("losing the connection is announced and nothing is promised", () => {
  const online = vi.spyOn(navigator, "onLine", "get").mockReturnValue(false);
  show(<Connection />);
  expect(screen.getByText(/Offline · Changes cannot be saved/)).toBeTruthy();
  online.mockRestore();
});

test("push is not offered when the server or the browser cannot do it", async () => {
  server(() => ({ configured: false, subscribed: false, publicKey: null }));
  show(<PushPanel />);
  expect(await screen.findByText("Web push is not configured.")).toBeTruthy();
  expect(screen.queryByRole("button")).toBeNull();
});
