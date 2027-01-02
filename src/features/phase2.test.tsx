import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeAll, beforeEach, expect, test, vi } from "vitest";
import { openSecret, storeSession } from "../lib/api";
import { ToastProvider } from "../ui";
import { BulkForm } from "./properties/PropertySetup";
import JoinPage from "./public/JoinPage";
import PropertySite from "./public/PropertySite";
import { indiaInstant } from "./stays/common";

beforeAll(() => { Element.prototype.scrollIntoView ??= () => {}; window.matchMedia ??= (() => ({ matches: false })) as never; window.scrollTo = () => {}; });
beforeEach(() => { sessionStorage.clear(); storeSession({ accessToken: "a", refreshToken: "r" }); });
afterEach(cleanup);
type Call = { path: string; init: RequestInit };
const server = (handle: (call: Call) => unknown) => {
  const calls: Call[] = [];
  vi.stubGlobal("fetch", async (url: string, init: RequestInit = {}) => { const call = { path: url.split("/api/")[1], init }; calls.push(call); const body = handle(call); return body instanceof Response ? body : new Response(JSON.stringify(body), { status: 200 }); });
  return calls;
};

test("a secret link's token travels in a header and never in the address", async () => {
  const calls = server(() => ({}));
  await openSecret("public/registration", { header: "X-Registration-Token", token: "s3cret" });
  expect(calls[0].path).toBe("public/registration");
  expect(calls[0].init.headers).toEqual({ "X-Registration-Token": "s3cret" });
});

test("a time typed in the app is India time on any device", () => expect(indiaInstant("2027-01-05T11:30")).toBe("2027-01-05T06:00:00.000Z"));

test("a bulk change is confirmed with the fingerprint of the plan that was shown", async () => {
  const plan = { fingerprint: "F1", changes: 1, problems: 0, items: [{ target: "Room 101", now: "₹5000", next: "₹5500", change: true, problem: null }] };
  const calls = server(() => plan), done = vi.fn();
  render(<ToastProvider><BulkForm propertyId={4} done={done} /></ToastProvider>);
  await userEvent.selectOptions(screen.getByLabelText("What to do"), "price");
  await userEvent.type(screen.getByLabelText("Percentage"), "10");
  await userEvent.click(screen.getByRole("button", { name: "Preview" }));
  expect(await screen.findByText("₹5500")).toBeTruthy();
  expect(calls.map((c) => c.path)).toEqual(["properties/4/bulk/preview"]);
  await userEvent.click(screen.getByRole("button", { name: "Confirm changes" }));
  await waitFor(() => expect(done).toHaveBeenCalledOnce());
  expect(JSON.parse(calls[1].init.body as string)).toMatchObject({ action: "price", mode: "percent", value: 10, fingerprint: "F1" });
});

test("a plan with problems cannot be confirmed", async () => {
  server(() => ({ fingerprint: "F1", changes: 1, problems: 1, items: [{ target: "Room 101", now: "", next: "x", change: false, problem: "This room already exists" }] }));
  render(<ToastProvider><BulkForm propertyId={4} done={() => {}} /></ToastProvider>);
  await userEvent.type(screen.getByLabelText("Monthly rent (₹)"), "1");
  await userEvent.click(screen.getByRole("button", { name: "Preview" }));
  expect(await screen.findByText("This room already exists")).toBeTruthy();
  expect((screen.getByRole("button", { name: "Confirm changes" }) as HTMLButtonElement).disabled).toBe(true);
});

const info = (documents: unknown[]) => ({ property: { name: "Palm Court", location: "City", gender: "Men", noticeDays: 30, checkInTime: "", checkOutTime: "", depositPolicy: "", visitorPolicy: "", houseRules: "", phone: "" }, status: "Invited", editable: true, reviewNote: "", expiresAt: "2027-02-01T00:00:00Z", submittedAt: null, details: null, roomOptions: [], kinds: [{ type: "Identity", label: "Identity proof", required: true }, { type: "Address", label: "Address proof", required: false }], documents });
test("registration waits for required documents, and for a rejected one to be replaced", async () => {
  server(() => info([]));
  render(<JoinPage value="t" />);
  expect(await screen.findByText("Still needed: identity proof.")).toBeTruthy();
  cleanup();
  server(() => info([{ documentType: "Identity", fileName: "a.pdf", status: "Pending", note: "" }, { documentType: "Address", fileName: "b.pdf", status: "Rejected", note: "Blurred" }]));
  render(<JoinPage value="t" />);
  expect(await screen.findByText("Needs replacing: Blurred")).toBeTruthy();
  expect((screen.getByRole("button", { name: "Continue" }) as HTMLButtonElement).disabled).toBe(true);
});

test("a property page without approved photos does not show a stock building", async () => {
  server(() => ({ name: "Palm Court", type: "Men", description: "Home", phone: "9", email: "", whatsApp: null, address: "", city: "City", state: "", pincode: "", mapUrl: "", amenities: [], food: "", checkInTime: "", checkOutTime: "", noticeDays: 30, depositPolicy: "", visitorPolicy: "", houseRules: "", faqs: [], logo: null, photos: [], categories: [] }));
  const { container } = render(<PropertySite value="palm" />);
  expect(await screen.findByRole("heading", { name: "Palm Court" })).toBeTruthy();
  expect(container.querySelector(".site-hero")!.className).toContain("plain");
  expect(container.querySelector("img")).toBeNull();
});
