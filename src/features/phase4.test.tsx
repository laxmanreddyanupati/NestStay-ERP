import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeAll, beforeEach, expect, test, vi } from "vitest";
import { pagesFor, WorkspaceProvider, type Workspace } from "../app/workspace";
import { storeSession } from "../lib/api";
import { ToastProvider } from "../ui";
import { filled, lines } from "./operations/common";
import { counted } from "./operations/LaundryBox";
import TaskDialog from "./operations/TaskDialog";
import { MealWeek } from "./portal/ServicePages";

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
const workspace = { user: { id: 1, name: "A", role: "Warden" }, owner: false, management: false, properties: [{ id: 1, name: "Palm Court", location: "", gender: "" }], go: vi.fn(), revision: 0, changed: vi.fn(), reloadProperties: vi.fn(), entry: {} } as unknown as Workspace;
const show = (node: React.ReactNode) => render(<ToastProvider><WorkspaceProvider value={workspace}>{node}</WorkspaceProvider></ToastProvider>);

test("each role sees only its own operations screens", () => {
  const names = (role: string, modules: string[]) => pagesFor(role, new Set(modules)).map((p) => p.name);
  const warden = names("Warden", ["complaints", "visitors"]), guard = names("SecurityStaff", ["visitors", "tasks"]), cook = names("KitchenManager", ["menu", "inventory"]);
  expect(warden).toEqual(expect.arrayContaining(["Work", "Assets", "My work"]));
  expect(guard).toContain("Visitors");
  for (const hidden of ["Work", "Assets", "Kitchen", "Operations reports", "Staff"]) expect(guard).not.toContain(hidden);
  expect(cook).toEqual(expect.arrayContaining(["Kitchen", "Inventory"]));
  expect(names("Owner", ["staff", "vendors"])).toEqual(expect.arrayContaining(["Work", "Staff", "Vendors", "Operations reports"]));
});

test("forms send only what was filled in", () => {
  expect(lines(" Wash \n\n Dry ")).toEqual(["Wash", "Dry"]);
  expect(filled([{ itemId: 3, quantity: "1.5" }, { itemId: 0, quantity: "2" }, { itemId: 4, quantity: "" }])).toEqual([{ itemId: 3, quantity: 1.5 }]);
  expect(counted({ "count:Shirts": "2", "count:Towels": "0" }, ["Shirts", "Towels"])).toEqual([{ category: "Shirts", count: 2 }]);
});

const task = { id: 9, module: "tasks", status: "Scheduled", propertyId: 1, property: "Palm Court", resident: null, room: null, data: { subject: "Check the lights" }, recordDate: "2027-01-01", dueAt: "2099-01-01T12:00:00Z", priority: "High", assigneeUserId: null, assigneeName: "", area: "", checklist: [{ text: "Ground floor", done: false }], requiresPhoto: false, requiresApproval: true, estimatedCost: 0, startedAt: null, completedAt: null, approvedAt: null, rating: null, feedback: "", asset: null, schedule: null, vendor: null, events: [], files: [], allowedStatuses: ["In progress", "Completed", "Cancelled"], manager: false, supervisor: true };

test("a step that could not be saved is not shown as done", async () => {
  server(({ method, path }) => method === "POST" && path === "work/9/check" ? new Response(JSON.stringify({ message: "Somebody else finished this task" }), { status: 409 }) : path === "work/9" ? task : { items: [], supplies: [], total: 0 });
  show(<TaskDialog id={9} close={() => {}} />);
  const box = await screen.findByLabelText<HTMLInputElement>("Ground floor");
  await userEvent.click(box);
  expect(await screen.findByText("Somebody else finished this task")).toBeTruthy();
  await waitFor(() => expect(screen.getByLabelText<HTMLInputElement>("Ground floor").checked).toBe(false));
});

test("finished work that needs approval is not announced as complete", async () => {
  const calls = server(({ method, path }) => method === "PATCH" ? { status: "Awaiting approval" } : path === "work/9" ? task : { items: [], supplies: [], total: 0 });
  show(<TaskDialog id={9} close={() => {}} />);
  await userEvent.click(await screen.findByRole("button", { name: "Finish" }));
  expect(await screen.findByText("Finished. A manager will approve it.")).toBeTruthy();
  expect(calls.find((c) => c.method === "PATCH")).toMatchObject({ path: "records/tasks/9", body: { status: "Completed" } });
});

test("a resident can answer only while the kitchen still takes answers", async () => {
  const meal = { id: 1, dishes: "Idli", nonVeg: "", time: null, included: true, answer: "", diet: "", guests: 0, served: false };
  const calls = server(({ path, method }) => method === "POST" ? {} : path === "resident/meals" ? { guestPrice: 50, assumeEating: true, plan: null, days: [{ date: "2099-01-01", meals: [{ ...meal, meal: "breakfast", open: false, answer: "Out", deadline: "2098-12-31T15:00:00Z" }, { ...meal, meal: "lunch", open: true, deadline: "2099-01-01T04:00:00Z" }] }] } : {});
  show(<MealWeek />);
  await userEvent.click(await screen.findByRole("button", { name: /^Skip lunch/ }));
  expect(screen.queryByRole("button", { name: /^Skip breakfast/ })).toBeNull();
  expect(screen.getByText("Skipped")).toBeTruthy();
  await waitFor(() => expect(calls.find((c) => c.method === "POST")?.body).toMatchObject({ date: "2099-01-01", meal: "lunch", answer: "Out", guests: 0 }));
});
