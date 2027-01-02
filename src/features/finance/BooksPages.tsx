import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, inr, moment, plural, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Details, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import RecordsPage, { type RecordRow } from "../operations/RecordsPage";
import { AccountField, FileList, METHODS, useSave } from "./common";

// ---- Income and expenses ----

function EntryDialog({ row, close }: { row: RecordRow; close: () => void }) {
  const d = row.data;
  return <Dialog id="editor" title={d.subject} eyebrow={d.category} onClose={close}>
    <Details items={[["Amount", inr(d.amount)], ["Date", day(d.date || row.recordDate)], ["Status", <Badge key="s" tone={row.status === "Recorded" ? "good" : row.status === "Cancelled" ? "neutral" : "warn"}>{row.status}</Badge>], ["Property", row.property ?? "All properties"], ["Method", d.method], [row.allowedStatuses.length && "paidTo" in d ? "Paid to" : "Paid to or by", d.paidTo], ["Reference", d.reference], ["Recorded", moment(row.createdAt)]]} />
    <FileList base={`cashbook/entries/${row.id}/files`} title="Bills and receipts" accept="image/jpeg,image/png,application/pdf" hint="PDF, JPG or PNG, up to 5 MB" />
  </Dialog>;
}

type Recurring = { id: number; property: string | null; category: string; subject: string; amount: number; method: string; paidTo: string; dayOfMonth: number; startsOn: string; endsOn: string | null };
export function ExpensesPage() {
  const [recurring, setRecurring] = useState(false);
  return <RecordsPage page="Expenses" header={<Button onClick={() => setRecurring(true)}>Recurring expenses</Button>} details={(row, close) => <EntryDialog row={row} close={close} />} extra={recurring && <RecurringDialog close={() => setRecurring(false)} />} />;
}
export const IncomePage = () => <RecordsPage page="Income" details={(row, close) => <EntryDialog row={row} close={close} />} />;

function RecurringDialog({ close }: { close: () => void }) {
  const { properties, propertyId, owner } = useWorkspace();
  const list = useResource<Recurring[]>("cashbook/recurring" + query({ propertyId }));
  const [error, setError] = useState("");
  const toast = useToast();
  return <Dialog id="editor" title="Recurring expenses" onClose={close} wide><p>Each one is added to your expenses on its day of the month.</p>{error && <Alert>{error}</Alert>}
    <Remote resource={list} rows={2}>{(rows) => rows.length ? <ul className="queue">{rows.map((r) => <li key={r.id}><div><strong>{r.subject}, {inr(r.amount)}</strong><small>{[r.category, r.property ?? "All properties", `day ${r.dayOfMonth}`, r.paidTo, r.endsOn && `until ${day(r.endsOn)}`].filter(Boolean).join(" · ")}</small></div>{(!r.endsOn || r.endsOn > today()) && <Button aria-label={`Stop ${r.subject}`} onClick={() => { setError(""); void send("POST", `cashbook/recurring/${r.id}/end`).then(() => { toast("Stopped. Earlier entries stay."); list.reload(); }).catch((e) => setError(e.message)); }}>Stop</Button>}</li>)}</ul> : <EmptyState icon="calendar" title="No recurring expenses yet" />}</Remote>
    <Card title="Add one" level={3}><Form submit="Add recurring expense" onSubmit={async (v) => { await send("POST", "cashbook/recurring", { propertyId: v.propertyId ? Number(v.propertyId) : null, category: v.category, subject: v.subject, amount: Number(v.amount), method: v.method, paidTo: v.paidTo, dayOfMonth: Number(v.dayOfMonth), startsOn: v.startsOn, endsOn: v.endsOn || null }); toast("Recurring expense added"); list.reload(); }}>
      <SelectField label="Property" name="propertyId" optional={owner} placeholder={owner ? "All properties" : "Select…"} defaultValue={propertyId ?? ""} options={properties.map((p) => ({ value: p.id, label: p.name }))} /><TextField label="Category" name="category" maxLength={60} suggestions={CATEGORIES} /><TextField label="Description" name="subject" maxLength={200} /><TextField label="Amount (₹)" name="amount" type="number" min={0.01} step="0.01" />
      <SelectField label="Paid by" name="method" options={METHODS} placeholder="Not set" optional defaultValue="" /><TextField label="Paid to" name="paidTo" maxLength={150} optional /><TextField label="Day of the month" name="dayOfMonth" type="number" min={1} max={28} defaultValue={1} /><TextField label="From" name="startsOn" type="date" defaultValue={today()} /><TextField label="Until" name="endsOn" type="date" optional />
    </Form></Card></Dialog>;
}
const CATEGORIES = ["Food", "Staff salary", "Maintenance", "Electricity", "Water", "Internet", "Rent", "Supplies", "Taxes"];

// ---- Cashbook ----

type Book = { from: string; to: string; opening: number; received: number; paid: number; closing: number; page: number; pageSize: number; total: number; items: { id: number; date: string; kind: string; details: string; property: string | null; method: string; amount: number; balance: number }[] };
export function CashbookPage() {
  const { propertyId, revision } = useWorkspace();
  const [range, setRange] = useState({ from: today().slice(0, 8) + "01", to: today() });
  const [method, setMethod] = useState("");
  const criteria = { ...range, method, propertyId };
  const [position, setPosition] = useState({ key: "", page: 1 });
  const key = JSON.stringify(criteria), page = position.key === key ? position.page : 1;
  const book = useResource<Book>(range.from && range.to ? "cashbook" + query({ ...criteria, page }) : null);
  useReloadOn(revision, book.reload);
  const [save, error] = useSave();
  return <>
    <PageHeader title="Cashbook" sub="All money in and out, including deposits. Deposits and advances are not income."><Button onClick={() => save("cashbook" + query({ ...criteria, format: "xlsx" }), "cashbook.xlsx")}>Export Excel</Button><Button onClick={() => save("cashbook" + query({ ...criteria, format: "pdf" }), "cashbook.pdf")}>Download PDF</Button></PageHeader>{error}
    <div className="filters" role="group" aria-label="Cashbook period"><span className="range"><label htmlFor="cb-from">From</label><input id="cb-from" type="date" value={range.from} max={range.to} onChange={(e) => setRange({ ...range, from: e.target.value })} /><label htmlFor="cb-to">To</label><input id="cb-to" type="date" value={range.to} min={range.from} onChange={(e) => setRange({ ...range, to: e.target.value })} /></span><select aria-label="Filter method" value={method} onChange={(e) => setMethod(e.target.value)}><option value="">All methods</option>{[...METHODS, "Online"].map((m) => <option key={m}>{m}</option>)}</select></div>
    <Remote resource={book}>{(b) => { const pages = Math.max(1, Math.ceil(b.total / b.pageSize)); return <>
      <Stats label="Cash movement"><Stat label="Opening balance" value={inr(b.opening)} /><Stat label="Money in" value={inr(b.received)} /><Stat label="Money out" value={inr(b.paid)} /><Stat label="Closing balance" value={inr(b.closing)} /></Stats>
      {b.items.length ? <div className="table-scroll" role="region" aria-label="Cashbook entries" tabIndex={0}><table><caption className="sr-only">Cashbook entries</caption><thead><tr><th scope="col">Date</th><th scope="col">Entry</th><th scope="col">Details</th><th scope="col">Property</th><th scope="col">Method</th><th scope="col" className="numeric">In</th><th scope="col" className="numeric">Out</th><th scope="col" className="numeric">Balance</th></tr></thead><tbody>{b.items.map((i, n) => <tr key={n}><td data-label="Date" className="nowrap">{day(i.date)}</td><td data-label="Entry">{i.kind}</td><td data-label="Details">{i.details || "—"}</td><td data-label="Property">{i.property ?? "All"}</td><td data-label="Method">{i.method || "—"}</td><td data-label="In" className="numeric">{i.amount > 0 ? inr(i.amount) : "—"}</td><td data-label="Out" className="numeric">{i.amount < 0 ? inr(-i.amount) : "—"}</td><td data-label="Balance" className="numeric">{inr(i.balance)}</td></tr>)}</tbody></table></div> : <EmptyState icon="wallet" title="No money moved in this period" />}
      {pages > 1 && <div className="pager"><span>Page {b.page} of {pages}</span><Button disabled={page <= 1} onClick={() => setPosition({ key, page: page - 1 })}>Previous</Button><Button disabled={page >= pages} onClick={() => setPosition({ key, page: page + 1 })}>Next</Button></div>}
    </>; }}</Remote>
  </>;
}

// ---- Reconciliation ----

type Line = Row & { postedOn: string; amount: number; reference: string; description: string; status: string; receiptId: number | null; resident: string | null; note: string };
type Receipt = Row & { resident: string; property: string; amount: number; method: string; receivedOn: string; reference: string };
type Order = Row & { createdAt: string; resident: string; property: string; amount: number; status: string; problem: string; paymentId: string | null; receiptId: number | null };
type Overview = { received: number; reconciled: number; waiting: { count: number; amount: number }; byMethod: { method: string; count: number; amount: number; reconciled: number }[]; duplicates: { reason: string; receipts: { id: number; resident: string; amount: number; method: string; receivedOn: string; reference: string }[] }[]; failed: { count: number; amount: number; review: number } };
const TABS = ["Bank statement", "Payments to check", "Online", "Summary"] as const;
export function ReconciliationPage() {
  const { entry, go, owner, propertyId, revision, changed } = useWorkspace();
  const [tab, setTab] = useState<(typeof TABS)[number]>(entry.status === "Online" ? "Online" : "Bank statement");
  const [line, setLine] = useState<Line>();
  const [error, setError] = useState("");
  const toast = useToast();
  const run = (work: Promise<unknown>, message: (r: any) => string) => { setError(""); void work.then((r) => { toast(message(r)); changed(); }).catch((e) => setError(e.message)); };
  return <>
    <PageHeader title="Reconciliation" sub="Compare your recorded payments with the bank. Matching never changes an amount.">{owner && <Button onClick={() => go("Import data", { status: "statement" })}>Import a statement</Button>}<Button variant="primary" onClick={() => run(send("POST", "reconciliation/auto-match"), (r) => r.matched ? `${plural(r.matched, "line")} matched` : "No new matches found")}>Match automatically</Button></PageHeader>
    <Tabs label="Reconciliation sections" options={TABS} value={tab} onChange={setTab} />{error && <Alert>{error}</Alert>}
    {tab === "Bank statement" && <DataTable<Line> path="reconciliation/lines" label="Statement lines" icon="card" exportName="Statement lines" search="Search reference or description" revision={revision} dates initial={{ status: "Unmatched" }} filters={[{ key: "status", label: "Filter status", options: ["Unmatched", "Matched", "Ignored"], all: "All lines" }]} empty={{ title: "No bank statement imported yet" }}
      columns={[{ key: "postedOn", label: "Date", render: (r) => day(r.postedOn) }, { key: "description", label: "Description" }, { key: "reference", label: "Reference" }, { key: "amount", label: "Amount", numeric: true, render: (r) => inr(r.amount) }, { key: "status", label: "Status", render: (r) => <><Badge tone={r.status === "Matched" ? "good" : r.status === "Unmatched" ? "warn" : "neutral"}>{r.status}</Badge>{r.receiptId && <small>{r.resident}, receipt {r.receiptId}</small>}{r.note && <small>{r.note}</small>}</> }]}
      actions={(r) => r.status === "Unmatched" ? <Button variant="link" onClick={() => setLine(r)}>Resolve</Button> : owner && <Button variant="link" onClick={() => run(send("POST", `reconciliation/lines/${r.id}/reopen`), () => "Line reopened")}>Undo</Button>} />}
    {tab === "Payments to check" && <DataTable<Receipt> path="receipts" label="Payments to check" icon="receipt" exportName="Unreconciled payments" search="Search resident or reference" revision={revision} params={{ propertyId, status: "Unreconciled" }} dates empty={{ title: "Every payment is checked" }}
      columns={[{ key: "id", label: "Receipt", render: (r) => `#${r.id}` }, { key: "resident", label: "Resident" }, { key: "receivedOn", label: "Received", render: (r) => day(r.receivedOn) }, { key: "method", label: "Method" }, { key: "reference", label: "Reference" }, { key: "amount", label: "Amount", numeric: true, render: (r) => inr(r.amount) }]}
      actions={(r) => <Button variant="link" onClick={() => run(send("POST", "reconciliation/receipts", { receiptIds: [r.id] }), () => `Receipt ${r.id} marked as checked`)}>Mark as checked</Button>} />}
    {tab === "Online" && <Online run={run} />}
    {tab === "Summary" && <Summary />}
    {line && <LineDialog line={line} close={() => setLine(undefined)} />}
  </>;
}

function LineDialog({ line, close }: { line: Line; close: () => void }) {
  const { changed } = useWorkspace();
  const found = useResource<{ id: number; resident: string; amount: number; method: string; receivedOn: string; reference: string; sameReference: boolean }[]>(`reconciliation/lines/${line.id}/suggestions`);
  const [step, setStep] = useState<"record" | "ignore">();
  const [person, setPerson] = useState(0);
  const [repeated, setRepeated] = useState(false);
  const [error, setError] = useState("");
  const toast = useToast();
  const act = async (path: string, body: unknown, message: string) => { await send("POST", `reconciliation/lines/${line.id}/${path}`, body); toast(message); changed(); close(); };
  return <Dialog id="editor" title={`${inr(line.amount)} on ${day(line.postedOn)}`} eyebrow={line.description || line.reference} onClose={close} wide>{error && <Alert>{error}</Alert>}
    <Card title="Recorded payments of this amount" level={3}><Remote resource={found} rows={1}>{(rows) => rows.length ? <ul className="queue">{rows.map((r) => <li key={r.id}><div><strong>{r.resident}</strong><small>{[`receipt ${r.id}`, r.method, day(r.receivedOn), r.reference].filter(Boolean).join(" · ")}</small></div>{r.sameReference && <Badge tone="good">Same reference</Badge>}<Button aria-label={`Match with receipt ${r.id}`} onClick={() => { setError(""); void act("match", { receiptId: r.id }, "Matched").catch((e) => setError(e.message)); }}>Match</Button></li>)}</ul> : <p className="quiet">No unmatched payment of this amount within ten days.</p>}</Remote></Card>
    {!step && <div className="actions"><Button onClick={() => setStep("record")}>Record it as a payment</Button><Button onClick={() => setStep("ignore")}>Not from a resident</Button></div>}
    {step === "record" && <Card title="Record this payment" level={3}><Form submit="Save" cancel="Back" onCancel={() => setStep(undefined)} onSubmit={async (v) => { try { await act("record", { residentId: person, method: v.method, allowDuplicate: !!v.allowDuplicate }, "Payment recorded and matched"); } catch (e) { if ((e as Error).message.includes("reference was already")) setRepeated(true); throw e; } }}><AccountField value={person} onChange={setPerson} /><SelectField label="Method" name="method" options={["UPI", "Bank transfer", "Card", "Cash"]} />{repeated && <CheckField label="This is a different payment with the same reference" name="allowDuplicate" value="yes" />}</Form></Card>}
    {step === "ignore" && <Card title="Leave this line out" level={3}><Form submit="Ignore line" cancel="Back" onCancel={() => setStep(undefined)} onSubmit={(v) => act("ignore", { reason: v.reason }, "Line ignored")}><TextAreaField label="Reason" name="reason" maxLength={250} /></Form></Card>}
  </Dialog>;
}

function Online({ run }: { run: (work: Promise<unknown>, message: (r: any) => string) => void }) {
  const { propertyId, revision } = useWorkspace();
  const unknown = useResource<{ id: number; type: string; amount: number; providerPaymentId: string | null; note: string; createdAt: string }[]>("online-payments/unmatched");
  return <>
    <DataTable<Order> path="online-payments" label="Online payments" icon="card" exportName="Online payments" search="Search resident or payment id" revision={revision} params={{ propertyId }} dates filters={[{ key: "status", label: "Filter status", options: ["Paid", "Created", "Failed", "Cancelled", { value: "Review", label: "To check" }, { value: "Problem", label: "Failed or to check" }], all: "All online payments" }]} empty={{ title: "No online payments yet" }}
      columns={[{ key: "createdAt", label: "Started", render: (r) => moment(r.createdAt) }, { key: "resident", label: "Resident" }, { key: "amount", label: "Amount", numeric: true, render: (r) => inr(r.amount) }, { key: "paymentId", label: "Payment id" }, { key: "receiptId", label: "Receipt", render: (r) => r.receiptId ? `#${r.receiptId}` : "—" }, { key: "status", label: "Status", render: (r) => <><Badge tone={r.status === "Review" ? "danger" : undefined}>{r.status === "Review" ? "To check" : r.status === "Created" ? "Not finished" : r.status}</Badge>{r.problem && <small>{r.problem}</small>}</> }]} />
    <div className="actions"><Button onClick={() => run(send("POST", "online-payments/sync"), (r) => `${plural(r.checkedOrders, "payment")} checked, ${r.settled} recorded`)}>Check unfinished payments</Button></div>
    {!!unknown.data?.length && <Card title="Not started in NestStay"><p className="quiet">The payment provider told us about this money, but no resident payment belongs to it. Check it on the provider's site.</p><ul className="queue">{unknown.data.map((u) => <li key={u.id}><div><strong>{inr(u.amount)}</strong><small>{[u.providerPaymentId, moment(u.createdAt), u.note].filter(Boolean).join(" · ")}</small></div></li>)}</ul></Card>}
  </>;
}

function Summary() {
  const { propertyId, revision } = useWorkspace();
  const overview = useResource<Overview>("reconciliation" + query({ propertyId }));
  useReloadOn(revision, overview.reload);
  return <Remote resource={overview}>{(o) => <><p className="quiet">The last 30 days.</p>
    <Stats label="Reconciliation"><Stat label="Received" value={inr(o.received)} /><Stat label="Checked" value={inr(o.reconciled)} /><Stat label="Still to check" value={inr(o.waiting.amount)} note={plural(o.waiting.count, "payment")} /><Stat label="Online problems" value={o.failed.count} note={`${o.failed.review} to check`} tone={o.failed.review ? "warn" : undefined} /></Stats>
    <div className="grid two"><Card title="By method">{o.byMethod.length ? <ul className="bars">{o.byMethod.map((m) => <li key={m.method}><div><span>{m.method}, {plural(m.count, "payment")}</span><strong>{inr(m.amount)}</strong></div><progress value={m.reconciled} max={m.amount || 1} aria-label={`${m.method}: ${inr(m.reconciled)} of ${inr(m.amount)} checked`} /><small>{inr(m.reconciled)} checked</small></li>)}</ul> : <EmptyState icon="chart" title="No payments in this period" />}</Card>
      <Card title="Possible duplicates">{o.duplicates.length ? <ul className="queue">{o.duplicates.map((d, n) => <li key={n}><div><strong>{d.reason}</strong>{d.receipts.map((r) => <small key={r.id}>Receipt {r.id}: {r.resident}, {inr(r.amount)} by {r.method} on {day(r.receivedOn)}</small>)}</div></li>)}</ul> : <EmptyState icon="check" title="No duplicates found" />}</Card></div>
  </>}</Remote>;
}
