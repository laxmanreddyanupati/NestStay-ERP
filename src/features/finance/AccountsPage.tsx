import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, inr, moment, title, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Details, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";
import { Entries, InvoiceDialog, METHODS, PaymentDialog, Status, invoiceName, useSave, type Account, type AccountRow } from "./common";

const TABS = ["Account", "Deposit", "Rent plan"] as const;
export default function AccountsPage() {
  const { propertyId, revision, entry } = useWorkspace();
  const [open, setOpen] = useState<number | undefined>(entry.id);
  return <>
    <PageHeader title="Resident accounts" sub="Every charge, payment, credit and deposit entry for each resident." />
    <DataTable<AccountRow> path="accounts" label="Resident accounts" icon="book" exportName="Resident accounts" search="Search residents" revision={revision} params={{ propertyId }} initial={entry.status ? { status: entry.status } : {}} filters={[{ key: "status", label: "Filter accounts", options: ["Active", "Checked out", { value: "Due", label: "With dues" }, { value: "Advance", label: "With an advance" }], all: "All accounts" }]} empty={{ title: "No residents yet" }}
      columns={[{ key: "name", label: "Resident", sort: true }, { key: "property", label: "Property" }, { key: "room", label: "Room / bed", render: (r) => `${r.room} / ${r.bed ?? "—"}` }, { key: "rent", label: "Rent", numeric: true, render: (r) => <>{inr(r.rent)}{r.rentPlan !== "Monthly" && <small> {r.rentPlan.toLowerCase()}</small>}</> }, { key: "due", label: "Dues", sort: true, numeric: true, render: (r) => inr(r.due) }, { key: "advance", label: "Advance", sort: true, numeric: true, render: (r) => inr(r.advance) }, { key: "deposit", label: "Deposit", sort: true, numeric: true, render: (r) => inr(r.deposit) }, { key: "status", label: "Status", render: (r) => <Badge>{r.status}</Badge> }]}
      actions={(r) => <Button variant="link" onClick={() => setOpen(r.id)}>Open account</Button>} />
    {open !== undefined && <AccountDialog id={open} close={() => setOpen(undefined)} />}
  </>;
}

export function AccountDialog({ id, close, start = "Account" }: { id: number; close: () => void; start?: (typeof TABS)[number] }) {
  const { changed, management } = useWorkspace();
  const [range, setRange] = useState({ from: "", to: "" });
  const [tab, setTab] = useState<(typeof TABS)[number]>(start);
  const [step, setStep] = useState<"refund">();
  const [paying, setPaying] = useState(false);
  const [invoice, setInvoice] = useState<number>();
  const account = useResource<Account>(`accounts/${id}` + query(range));
  const [save, error] = useSave();
  const [failed, setFailed] = useState("");
  const toast = useToast();
  const refresh = (message: string) => { toast(message); setStep(undefined); account.reload(); changed(); };
  return <><Dialog id="editor" title={account.data?.name ?? "Resident account"} eyebrow={account.data && `${account.data.property} · room ${account.data.room}`} onClose={close} wide><Remote resource={account}>{(a) => <>
    <Stats label="Balances"><Stat label="Dues" value={inr(a.due)} note={a.overdue ? `${inr(a.overdue)} overdue` : undefined} tone={a.overdue ? "warn" : undefined} /><Stat label="Advance" value={inr(a.advance)} /><Stat label="Deposit held" value={inr(a.depositClosing)} /></Stats>
    <Tabs label="Account sections" options={a.status === "Active" && management ? TABS : TABS.slice(0, 2)} value={tab} onChange={setTab} />
    {(failed || error) && (error || <Alert>{failed}</Alert>)}
    {tab === "Account" && <>
      <div className="actions"><Button variant="primary" onClick={() => setPaying(true)}>Record payment</Button>{a.advance > 0 && a.due > 0 && <Button onClick={() => { setFailed(""); void send<{ applied: number }>("POST", `accounts/${id}/apply-advance`).then((r) => refresh(`${inr(r.applied)} applied to dues`)).catch((e) => setFailed(e.message)); }}>Use advance for dues</Button>}{a.advance > 0 && <Button onClick={() => setStep("refund")}>Return advance</Button>}</div>
      {step === "refund" && <Card title="Return an advance" level={3}><RefundForm residentId={id} source="Advance" most={a.advance} done={refresh} cancel={() => setStep(undefined)} /></Card>}
      {a.unpaid.length > 0 && <Card title="Unpaid invoices" level={3}><ul className="queue">{a.unpaid.map((i) => <li key={i.id}><div><strong>{invoiceName(i)}</strong><small>{inr(i.balance)} of {inr(i.amount)} · <span className={i.dueDate < today() ? "late" : undefined}>due {day(i.dueDate)}</span></small></div><Button onClick={() => setInvoice(i.id)} aria-label={`Open invoice ${i.id}`}>Open</Button></li>)}</ul></Card>}
      <div className="filters" role="group" aria-label="Statement period"><span className="range"><label htmlFor="acc-from">From</label><input id="acc-from" type="date" value={range.from} max={range.to || undefined} onChange={(e) => setRange({ ...range, from: e.target.value })} /><label htmlFor="acc-to">To</label><input id="acc-to" type="date" value={range.to} min={range.from || undefined} onChange={(e) => setRange({ ...range, to: e.target.value })} /></span>
        <Button onClick={() => save(`accounts/${id}/statement` + query({ ...range, format: "pdf" }), "statement.pdf")}>Statement PDF</Button><Button onClick={() => save(`accounts/${id}/statement` + query({ ...range, format: "xlsx" }), "statement.xlsx")}>Excel</Button></div>
      <Entries rows={a.entries} opening={a.opening} label="Account entries" empty="No charges or payments yet" />
    </>}
    {tab === "Deposit" && <DepositPanel id={id} done={() => { account.reload(); changed(); }} />}
    {tab === "Rent plan" && <PlanForm id={id} done={refresh} />}
  </>}</Remote></Dialog>
    {paying && <PaymentDialog residentId={id} close={() => { setPaying(false); account.reload(); }} />}
    {invoice !== undefined && <InvoiceDialog id={invoice} close={() => { setInvoice(undefined); account.reload(); }} />}</>;
}

function RefundForm({ residentId, source, most, done, cancel }: { residentId: number; source: "Advance" | "Deposit"; most: number; done: (message: string) => void; cancel: () => void }) {
  const { owner } = useWorkspace();
  // Money that came in online can go back the same way.
  const online = useResource<{ items: { id: number; amount: number; receivedOn: string }[] }>(source === "Advance" ? "receipts" + query({ residentId, status: "Online", page: 1, pageSize: 50 }) : null);
  return <><p className="quiet">{owner ? "You still record the payment to the resident under Settlements." : "The owner approves this first. Then it can be paid."}</p><Form submit="Request refund" onCancel={cancel} onSubmit={async (v, _, key) => { await send("POST", "refunds", { residentId, source, amount: Number(v.amount), reason: v.reason, receiptId: v.receiptId ? Number(v.receiptId) : null }, key); done("Refund requested. Find it under Settlements."); }}>
    <TextField label="Amount (₹)" name="amount" type="number" min={0.01} max={most} step="0.01" defaultValue={most} />
    {!!online.data?.items.length && <SelectField label="Return it" name="receiptId" options={[{ value: "", label: "Directly to the resident" }, ...online.data.items.map((r) => ({ value: r.id, label: `To online payment #${r.id}, ${inr(r.amount)} on ${day(r.receivedOn)}` }))]} optional />}
    <TextAreaField label="Reason" name="reason" maxLength={250} /></Form></>;
}

function PlanForm({ id, done }: { id: number; done: (message: string) => void }) {
  const plan = useResource<{ rentPlan: string; billingCycle: string; rent: number; depositAgreed: number | null; joinedOn: string; propertyCycle: string }>(`billing/plans/${id}`);
  return <Remote resource={plan}>{(p) => <Form key={JSON.stringify(p)} className="inline" submit="Save" onSubmit={async (v) => { await send("PUT", `billing/plans/${id}`, { rentPlan: v.rentPlan, billingCycle: v.billingCycle, rent: Number(v.rent), depositAgreed: v.depositAgreed ? Number(v.depositAgreed) : null }); done("Rent plan saved"); plan.reload(); }}>
    <SelectField label="Rent is charged" name="rentPlan" defaultValue={p.rentPlan} options={["Monthly", "Weekly", "Daily"]} /><TextField label="Rent for each month, week or day (₹)" name="rent" type="number" min={0} step="0.01" defaultValue={p.rent} />
    <SelectField label="Billing month" name="billingCycle" defaultValue={p.billingCycle} optional options={[{ value: "", label: `Same as the property (${p.propertyCycle === "Joining" ? "joining date" : "calendar month"})` }, { value: "Calendar", label: "Calendar month" }, { value: "Joining", label: `From the joining date (${day(p.joinedOn)})` }]} />
    <TextField label="Agreed deposit (₹)" name="depositAgreed" type="number" min={0} step="0.01" defaultValue={p.depositAgreed ?? ""} optional /></Form>}</Remote>;
}

// ---- Deposits ----

type Deposit = { status: string; agreed: number | null; held: number; available: number; entries: { id: number; kind: string; amount: number; method: string; reference: string; note: string; occurredOn: string | null; createdAt: string; reversed: boolean }[]; refunds: { id: number; source: string; amount: number; status: string; reason: string; createdAt: string }[] };
function DepositPanel({ id, done }: { id: number; done: () => void }) {
  const { owner } = useWorkspace();
  const deposit = useResource<Deposit>(`deposits/${id}`);
  const [step, setStep] = useState<"collect" | "deduct" | "dues" | "refund" | number>();
  const toast = useToast();
  const finish = (message: string) => { toast(message); setStep(undefined); deposit.reload(); done(); };
  const post = async (path: string, body: unknown, message: string, key?: string) => { await send("POST", `deposits/${path}`, body, key); finish(message); };
  const back = () => setStep(undefined);
  return <Remote resource={deposit}>{(d) => <>
    <Details items={[["Agreed", d.agreed === null ? "Not set" : inr(d.agreed)], ["Held", inr(d.held)], ["Free to use", inr(d.available)], ["Still to collect", d.agreed === null ? "—" : inr(Math.max(0, d.agreed - d.held))]]} />
    {d.status === "Active" && step === undefined && <div className="actions"><Button variant="primary" onClick={() => setStep("collect")}>Collect deposit</Button>{owner && d.available > 0 && <><Button onClick={() => setStep("deduct")}>Deduct for damage</Button><Button onClick={() => setStep("dues")}>Use for dues</Button></>}{d.available > 0 && <Button onClick={() => setStep("refund")}>Return deposit</Button>}</div>}
    {step === "collect" && <Card title="Collect deposit" level={3}><Form submit="Save" onCancel={back} onSubmit={(v, _, key) => post(`${id}/collect`, { amount: Number(v.amount), method: v.method, receivedOn: v.receivedOn, reference: v.reference }, "Deposit recorded", key)}><TextField label="Amount (₹)" name="amount" type="number" min={0.01} step="0.01" defaultValue={d.agreed && d.agreed > d.held ? d.agreed - d.held : ""} /><SelectField label="Method" name="method" options={METHODS} placeholder="Select…" defaultValue="" /><TextField label="Received on" name="receivedOn" type="date" max={today()} defaultValue={today()} /><TextField label="Reference" name="reference" maxLength={200} optional /></Form></Card>}
    {(step === "deduct" || step === "dues") && <Card title={step === "deduct" ? "Deduct for damage" : "Use the deposit for dues"} level={3}><Form submit={step === "deduct" ? "Deduct" : "Pay dues"} danger onCancel={back} onSubmit={(v, _, key) => post(`${id}/${step === "deduct" ? "deduct" : "pay-dues"}`, { amount: Number(v.amount), reason: v.reason }, step === "deduct" ? "Deduction recorded" : "Dues paid from the deposit", key)}><TextField label="Amount (₹)" name="amount" type="number" min={0.01} max={d.available} step="0.01" /><TextAreaField label="Reason" name="reason" maxLength={250} /></Form></Card>}
    {step === "refund" && <Card title="Return part of the deposit" level={3}><RefundForm residentId={id} source="Deposit" most={d.available} done={finish} cancel={back} /></Card>}
    {typeof step === "number" && <Card title="Reverse this entry" level={3}><p className="quiet">An opposite entry is added. Nothing is removed from the history.</p><Form submit="Reverse entry" danger onCancel={back} onSubmit={(v) => post(`entries/${step}/reverse`, { reason: v.reason }, "Entry reversed")}><TextAreaField label="Reason" name="reason" maxLength={250} /></Form></Card>}
    <Card title="Deposit history" level={3}>{d.entries.length ? <ul className="queue">{d.entries.map((e) => <li key={e.id}><div><strong>{e.kind === "Rent" ? "Used for dues" : title(e.kind)}</strong><small>{[e.occurredOn ? day(e.occurredOn) : moment(e.createdAt), e.method, e.reference, e.note].filter(Boolean).join(" · ")}</small></div><span className="nowrap">{inr(e.amount)}{e.reversed && <Badge tone="neutral">Reversed</Badge>}</span>
      {owner && d.status === "Active" && !e.reversed && e.amount > 0 && ["Collection", "Damage"].includes(e.kind) && <Button onClick={() => setStep(e.id)} aria-label={`Reverse ${e.kind.toLowerCase()} of ${inr(e.amount)}`}>Reverse</Button>}</li>)}</ul> : <EmptyState icon="shield" title="No deposit entries yet" />}</Card>
    {d.refunds.length > 0 && <Card title="Refunds" level={3}><ul className="queue">{d.refunds.map((r) => <li key={r.id}><div><strong>{inr(r.amount)} from the {r.source.toLowerCase()}</strong><small>{r.reason} · {day(r.createdAt)}</small></div><Status>{r.status}</Status></li>)}</ul></Card>}
  </>}</Remote>;
}

type DepositRow = { id: number; resident: string; property: string; room: string; status: string; agreed: number | null; collected: number; damage: number; usedForDues: number; refunded: number; refundWaiting: number; held: number };
export function DepositsPage() {
  const { propertyId, revision, go } = useWorkspace();
  const [open, setOpen] = useState<number>();
  const report = useResource<{ totals: (number | null)[] | null }>("finance/reports/deposits" + query({ propertyId, pageSize: 1, r: String(revision) }));
  return <>
    <PageHeader title="Security deposit register" sub="Money held for residents, which must be returned. It is never counted as income."><Button onClick={() => go("Ledger")}>Open ledger</Button></PageHeader>
    <Remote resource={report} rows={1}>{(r) => <Stats label="Deposits"><Stat label="Deposits held" value={inr(r.totals?.[4] ?? 0)} note="owed back to residents" /></Stats>}</Remote>
    <DataTable<DepositRow> path="deposits" label="Deposits" icon="shield" exportName="Deposits" search="Search residents" revision={revision} params={{ propertyId }} filters={[{ key: "status", label: "Filter deposits", options: [{ value: "Short", label: "Not fully collected" }, { value: "None", label: "No deposit" }, { value: "Returned", label: "Refunded" }, { value: "All", label: "Everyone" }], all: "Deposits held" }]} empty={{ title: "No deposits held" }}
      columns={[{ key: "resident", label: "Resident", sort: true }, { key: "property", label: "Property" }, { key: "room", label: "Room" }, { key: "agreed", label: "Agreed", numeric: true, render: (r) => r.agreed === null ? "—" : inr(r.agreed) }, { key: "collected", label: "Collected", numeric: true, render: (r) => inr(r.collected) }, { key: "damage", label: "Deducted", numeric: true, render: (r) => inr(r.damage + r.usedForDues) }, { key: "refunded", label: "Returned", numeric: true, render: (r) => inr(r.refunded) }, { key: "held", label: "Held now", numeric: true, render: (r) => <>{inr(r.held)}{r.refundWaiting > 0 && <Badge tone="warn">Refund waiting</Badge>}</> }]}
      actions={(r) => <Button variant="link" onClick={() => setOpen(r.id)}>Open deposit</Button>} />
    {open !== undefined && <AccountDialog id={open} start="Deposit" close={() => setOpen(undefined)} />}
  </>;
}
