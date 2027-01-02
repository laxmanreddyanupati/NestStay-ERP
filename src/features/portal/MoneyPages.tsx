import { useState, type ReactNode } from "react";
import { download, get, query, send } from "../../lib/api";
import { day, inr, month, title, today } from "../../lib/format";
import { useRefreshOnReturn, useResource, type Resource } from "../../lib/hooks";
import { payWithProvider, type Checkout } from "../../lib/checkout";
import { Alert, Badge, Button, Card, Details, EmptyState, Form, Notice, PageHeader, Remote, Stat, Stats, TextField } from "../../ui";

type Line = { id: number; kind: string; description: string; amount: number };
type Attempt = { id: number; createdAt: string; amount: number; status: string; problem: string; receiptId: number | null };
export type MoneyData = {
  due: number; overdue: number; advance: number; rent: number; rentPlan: string; online: boolean;
  invoices: { id: number; kind: string; month: string; periodStart: string | null; periodEnd: string | null; dueDate: string; amount: number; paid: number; balance: number; cancelled: boolean; lines: Line[] }[];
  receipts: { id: number; amount: number; method: string; receivedOn: string; reference: string; status: string }[];
  deposit: { held: number; agreed: number | null; entries: { id: number; kind: string; amount: number; occurredOn: string | null; method: string; note: string }[] };
  refunds: { id: number; source: string; amount: number; status: string; method: string; paidOn: string | null; createdAt: string }[];
  electricity: { id: number; meter: string; sharing: string; fromOn: string; readOn: string; previous: number; current: number; total: number; rate: number; days: number; units: number; amount: number }[];
  settlement: { id: number; status: string; checkoutOn: string; charges: number; credits: number; depositHeld: number; payable: number; refundable: number } | null;
  attempts: Attempt[];
};

function useMoney() {
  const money = useResource<MoneyData>("resident/money");
  useRefreshOnReturn(money.reload);
  return money;
}
export function useDownload() {
  const [error, setError] = useState("");
  return [(path: string, name: string) => { setError(""); download(path, name).catch((e) => setError(e.message)); }, error && <Alert>{error}</Alert>] as const;
}
const REFUND: Record<string, string> = { Requested: "Waiting for approval", Approved: "Approved, not paid yet", Processing: "On its way to you", Paid: "Paid", Rejected: "Not approved" };
function Refunds({ data }: { data: MoneyData }) {
  return data.refunds.length ? <Card title="Refunds"><ul className="queue">{data.refunds.map((r) => <li key={r.id}><div><strong>{inr(r.amount)}</strong><small>From your {r.source.toLowerCase()} · {r.paidOn ? `paid ${day(r.paidOn)} by ${r.method}` : `asked ${day(r.createdAt)}`}</small></div><Badge tone={r.status === "Paid" ? "good" : r.status === "Rejected" ? "danger" : "warn"}>{REFUND[r.status] ?? r.status}</Badge></li>)}</ul></Card> : null;
}

export function MoneyPage() {
  const money = useMoney();
  return <><PageHeader title="Rent & Payments" sub={money.data && !money.data.online ? "Pay your property directly. They record it here and your receipt appears." : "See what you owe, pay it, and download receipts."} /><Remote resource={money} rows={5}>{(data) => <Money data={data} money={money} />}</Remote></>;
}

function Money({ data, money }: { data: MoneyData; money: Resource<MoneyData> }) {
  const [save, error] = useDownload();
  const [range, setRange] = useState({ from: "", to: "" });
  const s = data.settlement;
  return <>
    <Stats label="Rent"><Stat label="Outstanding dues" value={inr(data.due)} note={data.overdue ? `${inr(data.overdue)} overdue` : data.due ? "not yet overdue" : "All paid"} tone={data.overdue ? "warn" : undefined} /><Stat label={data.rentPlan === "Monthly" ? "Monthly rent" : `${data.rentPlan} rent`} value={inr(data.rent)} /><Stat label="Advance" value={inr(data.advance)} note={data.advance ? "used for your next invoice" : undefined} /></Stats>
    {error}
    {data.online && data.due > 0 && <PayOnline data={data} done={money.reload} />}
    {s && <Card title="Final settlement" action={<Button onClick={() => save(`resident/money/settlement/${s.id}`, `settlement-${s.id}.pdf`)}>Download settlement</Button>}><Details items={[["Checkout", day(s.checkoutOn)], ["Charges", inr(s.charges)], ["Paid and credited", inr(s.credits)], ["Deposit held", inr(s.depositHeld)], s.payable > 0 ? ["You pay", inr(s.payable)] : ["Returned to you", inr(s.refundable)], ["Status", s.status === "Completed" ? "Completed" : "Approved by your property"]]} /></Card>}
    <div className="grid two">
      <Card title="Invoices">{data.invoices.length ? <ul className="queue">{data.invoices.map((i) => <li key={i.id}><div><strong>{i.kind === "Rent" ? month(i.month) : `${i.kind}, ${month(i.month)}`}</strong><small>{i.cancelled ? "Cancelled" : <>Due {day(i.dueDate)} · {i.balance > 0 ? `${inr(i.balance)} of ${inr(i.amount)} unpaid` : `${inr(i.amount)} paid`}</>}</small>
        {i.lines.length > 0 && <details><summary>Charges</summary><ul>{i.lines.map((l) => <li key={l.id}>{l.description || l.kind}: {inr(l.amount)}</li>)}</ul></details>}</div><Button onClick={() => save(`resident/invoices/${i.id}/pdf`, `invoice-${i.id}.pdf`)}>Download invoice</Button></li>)}</ul> : <EmptyState icon="card" title="No invoices yet" />}</Card>
      <Card title="Payment history">{data.receipts.length ? <ul className="queue">{data.receipts.map((r) => <li key={r.id}><div><strong>{inr(r.amount)}</strong><small>{[day(r.receivedOn), r.method, r.reference].filter(Boolean).join(" · ")}</small>{r.status !== "Completed" && <Badge tone="neutral">{r.status}</Badge>}</div><Button onClick={() => save(`resident/money/receipts/${r.id}`, `receipt-${r.id}.pdf`)}>Download receipt</Button></li>)}</ul> : <EmptyState icon="receipt" title="No payments recorded yet" />}</Card>
    </div>
    {data.attempts.length > 0 && <Card title="Online payments"><ul className="queue">{data.attempts.map((a) => <li key={a.id}><div><strong>{inr(a.amount)}</strong><small>{day(a.createdAt)}{a.problem && ` · ${a.problem}`}</small></div><Badge tone={a.status === "Paid" ? "good" : a.status === "Failed" ? "danger" : a.status === "Cancelled" ? "neutral" : "warn"}>{a.status === "Created" ? "Not finished" : a.status === "Review" ? "Being checked" : a.status}</Badge></li>)}</ul></Card>}
    <Refunds data={data} />
    <Card title="Account statement"><div className="filters" role="group" aria-label="Statement period"><span className="range"><label htmlFor="st-from">From</label><input id="st-from" type="date" value={range.from} max={range.to || today()} onChange={(e) => setRange({ ...range, from: e.target.value })} /><label htmlFor="st-to">To</label><input id="st-to" type="date" value={range.to} min={range.from || undefined} onChange={(e) => setRange({ ...range, to: e.target.value })} /></span><Button onClick={() => save("resident/money/statement" + query(range), "statement.pdf")}>Download statement</Button></div><p className="quiet">Leave the dates empty for everything since you joined.</p></Card>
  </>;
}

const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
// The provider's window only collects the money. Our server decides whether it was paid.
export function PayOnline({ data, done }: { data: Pick<MoneyData, "due" | "overdue">; done: () => void }) {
  const [result, setResult] = useState<{ tone: "good" | "wait" | "bad"; text: ReactNode }>();
  return <Card title="Pay online"><Form className="inline" submit="Pay now" onSubmit={async (v) => {
    setResult(undefined);
    // Asking again for the same amount continues the same order, so no key is needed to avoid a second one.
    const order = await send<Checkout>("POST", "resident/online-payments", { amount: Number(v.amount) });
    const proof = await payWithProvider(order);
    if (!proof) { await send("POST", `resident/online-payments/${order.id}/cancel`).catch(() => {}); setResult({ tone: "bad", text: "You closed the payment window. If money left your account, it will appear here once the bank confirms it." }); done(); return; }
    let status = await send<Attempt>("POST", `resident/online-payments/${order.id}/verify`, proof);
    for (let i = 0; i < 4 && status.status === "Created"; i++) { await wait(2500); status = await get<Attempt>(`resident/online-payments/${order.id}`); }
    setResult(status.status === "Paid" ? { tone: "good", text: <>Payment of {inr(status.amount)} received. Your receipt is in the payment history.</> } : status.status === "Failed" ? { tone: "bad", text: status.problem || "The payment failed. Nothing was recorded." } : { tone: "wait", text: "Your payment is being confirmed by the bank. You do not need to pay again. This page shows the receipt once it arrives." });
    done();
  }}><TextField label="Amount (₹)" name="amount" type="number" min={1} max={data.due} step="0.01" defaultValue={data.due} key={data.due} hint="Your oldest dues are paid first." /></Form>
    {result && (result.tone === "bad" ? <Alert>{result.text}</Alert> : <Notice>{result.text}</Notice>)}</Card>;
}

const ENTRY: Record<string, string> = { Collection: "Collected", Rent: "Used for dues", Damage: "Deducted for damage" };
export function DepositCard() {
  const money = useMoney();
  return <Remote resource={money}>{(data) => <Deposit data={data} />}</Remote>;
}
function Deposit({ data }: { data: MoneyData }) {
  const d = data.deposit;
  return <><Stats label="Deposit"><Stat label="Held by your property" value={inr(d.held)} />{d.agreed !== null && <Stat label="Agreed" value={inr(d.agreed)} note={d.agreed > d.held && d.held > 0 ? `${inr(d.agreed - d.held)} still to pay` : undefined} />}</Stats>
    <Card title="Deposit history">{d.entries.length ? <ul className="queue">{d.entries.map((e) => <li key={e.id}><div><strong>{ENTRY[e.kind] ?? title(e.kind)}</strong><small>{[e.occurredOn && day(e.occurredOn), e.method, e.note].filter(Boolean).join(" · ")}</small></div><span className="nowrap">{inr(e.amount)}</span></li>)}</ul> : <EmptyState icon="shield" title="No deposit entries" />}</Card><Refunds data={data} /></>;
}

// Charges worked out from a shared or individual meter.
export function MeterCharges({ legacy }: { legacy: ReactNode }) {
  const money = useMoney();
  return <Remote resource={money}>{(data) => data.electricity.length || legacy ? <>{data.electricity.length > 0 && <Card title="Electricity bills"><ul className="queue">{data.electricity.map((e) => <li key={e.id}><div><strong>{e.meter}, {day(e.fromOn)} to {day(e.readOn)}</strong><small>Meter {e.previous} to {e.current}, {e.total} units at {inr(e.rate)}. Your share is {e.units} units{e.sharing === "Days" && ` for ${e.days} days`}.</small></div><strong className="nowrap">{inr(e.amount)}</strong></li>)}</ul></Card>}{legacy}</> : <EmptyState icon="bolt" title="No meter readings for your stay yet" />}</Remote>;
}
