import { cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeAll, expect, test, vi } from "vitest";
import { ApiError } from "../lib/api";
import { Dialog, Form, Problem, SelectField, TextField, ToastProvider, useToast } from ".";
import DataTable from "./DataTable";

beforeAll(() => { HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) { this.open = true; }; HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) { this.open = false; }; });
afterEach(cleanup);

test("a form saves once, shows the reason for a failure, and retries with the same key", async () => {
  const keys: string[] = [];
  let release = () => {};
  const save = vi.fn(async (_v: unknown, _f: unknown, key: string) => { keys.push(key); await new Promise<void>((r) => { release = r; }); if (keys.length === 1) throw new Error("Payment exceeds outstanding balance"); });
  render(<Form submit="Save" onSubmit={save}><TextField label="Amount" name="amount" /></Form>);
  await userEvent.type(screen.getByLabelText("Amount"), "  50 ");
  await userEvent.click(screen.getByRole("button", { name: "Save" }));
  await userEvent.click(screen.getByRole("button", { name: /wait/ }));
  expect(save).toHaveBeenCalledTimes(1);
  expect(save.mock.calls[0][0]).toEqual({ amount: "50" });
  release();
  expect((await screen.findByRole("alert")).textContent).toContain("Payment exceeds outstanding balance");
  expect((screen.getByLabelText("Amount") as HTMLInputElement).value).toContain("50");
  await userEvent.click(screen.getByRole("button", { name: "Save" }));
  release();
  await waitFor(() => expect(screen.queryByRole("alert")).toBeNull());
  expect(keys[0]).toBe(keys[1]);
});

test("hints are announced with their field", () => {
  render(<TextField label="Email" name="email" hint="We never share it" optional />);
  const input = screen.getByLabelText(/^Email/);
  expect(document.getElementById(input.getAttribute("aria-describedby")!)!.textContent).toBe("We never share it");
  expect((input as HTMLInputElement).required).toBe(false);
});

test("a toast is announced", async () => {
  const Trigger = () => { const toast = useToast(); return <button onClick={() => toast("Saved")}>go</button>; };
  render(<ToastProvider><Trigger /></ToastProvider>);
  await userEvent.click(screen.getByText("go"));
  expect(screen.getByRole("status").textContent).toContain("Saved");
});

test("the table asks the server to search, sort, filter and page, and starts again at page one", async () => {
  const asked: string[] = [];
  vi.stubGlobal("fetch", async (url: string) => {
    const q = new URL(url).searchParams;
    asked.push([...q].map(([k, v]) => `${k}=${v}`).sort().join("&"));
    return new Response(JSON.stringify({ page: Number(q.get("page")), pageSize: 10, total: q.get("search") ? 0 : 25, items: q.get("search") ? [] : [{ id: Number(q.get("page")), name: `Row ${q.get("page")}` }] }));
  });
  render(<DataTable path="things" label="Things" columns={[{ key: "name", label: "Name", sort: true }]} filters={[{ key: "status", label: "Filter status", options: ["Open"] }]} empty={{ title: "None yet" }} actions={(r) => <button>Edit {r.id}</button>} />);
  await screen.findByText("Row 1");
  expect(screen.getByText("1–10 of 25")).toBeTruthy();
  await userEvent.click(screen.getByRole("button", { name: "Next" }));
  await screen.findByText("Row 2");
  await userEvent.click(screen.getByRole("button", { name: "Sort by name" }));
  await waitFor(() => expect(asked.at(-1)).toBe("dir=asc&page=1&pageSize=10&sort=name"));
  expect(screen.getByRole("columnheader", { name: /name/i }).getAttribute("aria-sort")).toBe("ascending");
  await userEvent.selectOptions(screen.getByLabelText("Filter status"), "Open");
  await waitFor(() => expect(asked.at(-1)).toBe("dir=asc&page=1&pageSize=10&sort=name&status=Open"));
  await userEvent.type(screen.getByRole("searchbox"), "zz");
  await screen.findByText("Nothing matches these filters");
  // Typing two letters is one request, not two.
  expect(asked).toHaveLength(5);
  expect(within(screen.getByRole("table")).queryByText(/Row/)).toBeNull();
});

test("a button whose request failed says why", async () => {
  render(<ToastProvider><p /></ToastProvider>);
  const event = Object.assign(new Event("unhandledrejection", { cancelable: true }), { reason: new ApiError("The plan has already ended.", 409) });
  window.dispatchEvent(event);
  expect(await screen.findByText("The plan has already ended.")).toBeTruthy();
  expect(event.defaultPrevented).toBe(true);
});

test("a click outside or Escape does not throw away what was typed", async () => {
  const close = vi.fn(), ask = vi.spyOn(window, "confirm").mockReturnValue(false);
  render(<Dialog title="New" onClose={close}><Form submit="Save" onSubmit={async () => {}}><TextField label="Name" name="name" /></Form></Dialog>);
  const dialog = document.querySelector("dialog")!, cancel = () => dialog.dispatchEvent(new Event("cancel", { cancelable: true }));
  await userEvent.type(screen.getByLabelText("Name"), "A");
  await userEvent.pointer({ target: dialog, keys: "[MouseLeft]" });
  cancel();
  expect(close).not.toHaveBeenCalled();
  ask.mockReturnValue(true);
  cancel();
  expect(close).toHaveBeenCalledTimes(1);
  await userEvent.click(screen.getByRole("button", { name: "Close" }));
  expect(close).toHaveBeenCalledTimes(2);
});

test("a saved choice is kept until the list of choices arrives", () => {
  render(<SelectField label="Resident" name="residentId" optional placeholder="Nobody" value="7" onChange={() => {}} options={[]} />);
  expect((screen.getByLabelText(/^Resident/) as HTMLSelectElement).value).toBe("7");
});

test("a screen that fails leaves a way to continue", () => {
  const quiet = vi.spyOn(console, "error").mockImplementation(() => {});
  const Broken = () => { throw new Error("no"); };
  render(<Problem><Broken /></Problem>);
  expect(screen.getByRole("button", { name: "Retry" })).toBeTruthy();
  quiet.mockRestore();
});
