import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeAll, beforeEach, expect, test, vi } from "vitest";
import { storeSession } from "../lib/api";
import { inr } from "../lib/format";
import { ToastProvider } from "../ui";
import { PayOnline } from "./portal/MoneyPages";

beforeAll(() => { Element.prototype.scrollIntoView ??= () => {}; window.matchMedia ??= (() => ({ matches: false })) as never; });
beforeEach(() => { sessionStorage.clear(); storeSession({ accessToken: "a", refreshToken: "r" }); });
afterEach(() => { cleanup(); document.head.querySelectorAll("script").forEach((s) => s.remove()); });

type Call = { path: string; body: unknown };
type Options = { order_id: string; amount: number; handler: (r: object) => void; modal: { ondismiss: () => void } };
// The server and the provider's window, both invented. `act` is what the resident does in that window.
function setup(act: (o: Options) => void, verified: object) {
  const calls: Call[] = [], seen: Options[] = [];
  vi.stubGlobal("fetch", async (url: string, init: RequestInit = {}) => {
    const path = url.split("/api/")[1];
    calls.push({ path, body: init.body ? JSON.parse(init.body as string) : undefined });
    const answer = path === "resident/online-payments" ? { id: 7, amount: 1500, amountInPaise: 150000, currency: "INR", provider: "Razorpay", script: `https://provider.test/${Math.random()}.js`, keyId: "rzp_test_1", providerOrderId: "order_1" } : verified;
    return new Response(JSON.stringify(answer), { status: 200 });
  });
  vi.stubGlobal("Razorpay", class { constructor(private o: Options) { seen.push(o); } open() { act(this.o); } });
  const append = document.head.append.bind(document.head);
  vi.spyOn(document.head, "append").mockImplementation((...nodes) => { append(...nodes); for (const n of nodes) if (n instanceof HTMLScriptElement) setTimeout(() => n.onload?.(new Event("load"))); });
  const done = vi.fn();
  render(<ToastProvider><PayOnline data={{ due: 1500, overdue: 0 }} done={done} /></ToastProvider>);
  return { calls, seen, done };
}
const paid = { razorpay_payment_id: "pay_1", razorpay_order_id: "order_1", razorpay_signature: "sig" };

test("negative amounts keep the sign in front", () => expect([inr(-850), inr(-12.5), inr(1500)]).toEqual(["-₹850", "-₹12.50", "₹1,500"]));

test("a payment is called received only when the server says it was paid", async () => {
  const { calls, seen, done } = setup((o) => o.handler(paid), { id: 7, amount: 1500, status: "Paid", problem: "", receiptId: 3 });
  await userEvent.click(screen.getByRole("button", { name: "Pay now" }));
  expect(await screen.findByText(/Payment of ₹1,500 received/)).toBeTruthy();
  expect(seen[0]).toMatchObject({ order_id: "order_1", amount: 150000 });
  // Only the provider's proof goes back. The browser never states an amount or a result.
  expect(calls[1]).toEqual({ path: "resident/online-payments/7/verify", body: { paymentId: "pay_1", signature: "sig" } });
  expect(done).toHaveBeenCalled();
});

test("a failed payment is not shown as received", async () => {
  setup((o) => o.handler(paid), { id: 7, amount: 1500, status: "Failed", problem: "The bank declined the card", receiptId: null });
  await userEvent.click(screen.getByRole("button", { name: "Pay now" }));
  expect(await screen.findByText("The bank declined the card")).toBeTruthy();
  expect(screen.queryByText(/received/)).toBeNull();
});

test("closing the provider's window cancels the attempt and verifies nothing", async () => {
  const { calls } = setup((o) => o.modal.ondismiss(), {});
  await userEvent.click(screen.getByRole("button", { name: "Pay now" }));
  expect(await screen.findByText(/You closed the payment window/)).toBeTruthy();
  await waitFor(() => expect(calls.map((c) => c.path)).toEqual(["resident/online-payments", "resident/online-payments/7/cancel"]));
});
