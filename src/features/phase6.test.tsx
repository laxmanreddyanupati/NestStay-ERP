import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, expect, test, vi } from "vitest";
import { pagesFor } from "../app/workspace";
import Chart, { Bars, Meter, ticks } from "../ui/Chart";
import { contrast } from "./account/BrandingPage";
import { limits, PlanCard, priceOf, storage, type Plan, type Terms } from "./account/plans";
import Login from "./auth/Login";
import Website from "./public/Website";

const terms: Terms = { plan: "Starter", monthlyPrice: 1500, annualPrice: null, properties: 1, beds: 50, staff: null, storageMb: 2048, notifications: 1000, automations: 5, modules: ["food"], features: [], support: "Standard" };
const plan: Plan = { id: 2, key: "starter", name: "Starter", tagline: "For one property", isTrial: false, trialDays: 0, terms, sortOrder: 2, version: 1, saving: 0 };
const modules = [{ key: "food", name: "Food", help: "" }, { key: "laundry", name: "Laundry", help: "" }];
const names = (role: string, permissions?: string[]) => pagesFor(role, new Set(), permissions).map((p) => p.name);
afterEach(() => { cleanup(); vi.unstubAllGlobals(); history.replaceState(null, "", "/"); });

test("Platform staff see only the pages their permissions open, and owners see none of them", () => {
  expect(names("PlatformStaff", ["support"])).toEqual(["Tickets", "Security"]);
  expect(names("PlatformStaff", [])).toEqual(["Security"]);
  // Managing the team and the platform's own rules is never a permission that can be handed out.
  const everything = names("PlatformStaff", ["overview", "businesses", "billing", "plans", "support", "marketing", "health", "audit"]);
  expect(everything).not.toContain("Team");
  expect(names("SuperAdmin")).toEqual(expect.arrayContaining(["Team", "Platform settings", "Plans"]));
  const platform = names("SuperAdmin").filter((p) => p !== "Security");
  for (const role of ["Owner", "Manager", "Accountant", "Warden"]) expect(names(role).filter((p) => platform.includes(p)), role).toEqual([]);
  expect(names("Owner")).toEqual(expect.arrayContaining(["Subscription", "Branding", "Support", "Analytics"]));
  expect(names("Manager")).not.toContain("Subscription");
});

test("Chart axes use round marks that cover the values and include zero", () => {
  expect(ticks(0, 1350)).toEqual([0, 500, 1000, 1500]);
  expect(ticks(-200, 900)[0]).toBeLessThanOrEqual(-200);
  expect(ticks(0, 0)).toEqual([0, 1]);
  for (const n of [1, 3, 9, 10, 27]) expect(ticks(0, n, true).every(Number.isInteger), String(n)).toBe(true);
});

test("A chart leaves out a missing month instead of showing zero, and can be read as a table", () => {
  render(<Chart label="Occupancy" rows={[{ label: "Nov", v: 50 }, { label: "Dec", v: null }, { label: "Jan", v: 60 }]} series={[{ key: "v", name: "Occupied" }]} format={(n) => `${n}%`} />);
  fireEvent.click(screen.getByRole("button", { name: "Show as table: Occupancy" }));
  expect(screen.getAllByRole("cell").map((c) => c.textContent)).toEqual(["Nov", "50%", "Dec", "—", "Jan", "60%"]);
});

test("A share is drawn against the whole, and a limit says in words how close it is", () => {
  const { container } = render(<><Bars label="Use" full={100} rows={[{ name: "Food", value: 10 }]} /><ul><Meter name="Beds" used="85" limit="100" percent={85} /><Meter name="Staff" used="3" limit={null} percent={null} /></ul></>);
  expect(container.querySelector<HTMLElement>(".hbars b")!.style.width).toBe("10%");
  expect(screen.getByText("85% used, close to the limit")).toBeTruthy();
  expect(screen.getByText("No limit in your plan")).toBeTruthy();
});

test("A plan says what is limited and what is not, and is not offered with a period it has no price for", () => {
  expect(limits(terms)).toEqual(["1 property", "50 beds", "Unlimited staff accounts", "2 GB of storage", "1,000 messages a month", "5 automations at a time"]);
  expect(storage(500)).toBe("500 MB");
  expect(priceOf(terms, "Annual")).toBeNull();
  render(<PlanCard plan={plan} cycle="Annual" catalog={{ modules, features: [] }} />);
  expect(screen.getByText("Not sold")).toBeTruthy();
  expect(screen.getByText(/Laundry/)).toBeTruthy();
});

test("Brand colours are judged by the same contrast rule as the server", () => {
  expect(contrast("#FFFFFF", "#000000")).toBeCloseTo(21, 1);
  expect(contrast("#123D32", "#FFFFFF")).toBeGreaterThan(4.5);
  expect(contrast("#FFE08A", "#FFFFFF")).toBeLessThan(4.5);
});

test("The website shows only plans the server publishes, and says so when prices are not ready", async () => {
  const trial: Plan = { ...plan, id: 1, key: "trial", name: "Free trial", isTrial: true, trialDays: 14, terms: { ...terms, monthlyPrice: null } };
  const answer = (plans: Plan[]) => vi.stubGlobal("fetch", vi.fn(async () => new Response(JSON.stringify({ plans, modules, features: [] }), { status: 200 })));
  answer([trial]);
  const first = render(<Website />);
  expect(await screen.findByText(/prices are being finalised/)).toBeTruthy();
  expect(screen.queryByRole("group", { name: "Billing period" })).toBeNull();
  first.unmount();
  answer([trial, plan]);
  render(<Website />);
  expect((await screen.findByRole("link", { name: "Start with Starter" })).getAttribute("href")).toBe("#start&plan=starter");
  expect(screen.getByText("₹1,500")).toBeTruthy();
  expect(screen.queryByText(/prices are being finalised/)).toBeNull();
});

test("A link from the website opens sign-up with the plan and the referral code, and both are sent", async () => {
  history.replaceState(null, "", "/#start&plan=starter&ref=ABCD2345");
  const sent = vi.fn(async (_url: string, _init?: RequestInit) => new Response(JSON.stringify({ message: "Check your inbox" }), { status: 202 }));
  vi.stubGlobal("fetch", sent);
  render(<Login onSignedIn={() => {}} />);
  expect(screen.getByRole("heading", { name: "Create your workspace" })).toBeTruthy();
  expect(location.hash).toBe("");
  for (const [label, value] of [["Full name", "Nila"], ["PG or business name", "Nila Homes"], ["Email", "nila@example.test"], ["Password", "Workspace@12345"], ["Confirm password", "Workspace@12345"]]) fireEvent.change(screen.getByLabelText(label), { target: { value } });
  fireEvent.click(screen.getByRole("button", { name: "Sign up" }));
  await waitFor(() => expect(sent.mock.calls.some(([url]) => url.endsWith("auth/signup"))).toBe(true));
  expect(JSON.parse(String(sent.mock.calls.find(([url]) => url.endsWith("auth/signup"))![1]!.body))).toMatchObject({ plan: "starter", referral: "ABCD2345", workspace: "Nila Homes" });
});

