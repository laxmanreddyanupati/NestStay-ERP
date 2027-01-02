import { useEffect, useRef, useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { payWithProvider, type Checkout } from "../../lib/checkout";
import { download, query, send } from "../../lib/api";
import { day, inr, moment, month, plural } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Confirm, Details, Dialog, EmptyState, Form, Notice, PageHeader, Remote, Tabs, TextField, useToast } from "../../ui";
import Chart, { Meter } from "../../ui/Chart";
import DataTable from "../../ui/DataTable";
import { PlanCard, priceOf, storage, type Catalog, type Cycle, type Plan, type Terms } from "./plans";
import { useAccount } from "./state";

const TABS = ["Your plan", "Usage", "Invoices", "History"] as const;
type Tab = (typeof TABS)[number];
type View = {
  status: string; cycle: string; price: number; plan: string; planId: number | null; terms: Terms; startsOn: string | null; endsOn: string | null; graceUntil: string | null; daysLeft: number | null; cancelAtEnd: boolean;
  next: { plan: string; cycle: string; from: string } | null; access: string; message: string; credit: number; newTerms: Terms | null; custom: Plan[];
};
const STATUS: Record<string, [string, "good" | "warn" | "danger" | "neutral"]> = { Trialing: ["Free trial", "good"], Active: ["Active", "good"], PastDue: ["Payment due", "warn"], Expired: ["Ended", "danger"], Cancelled: ["Cancelled", "danger"], Legacy: ["Founding customer", "good"] };
export const planStatus = (status: string) => { const [name, tone] = STATUS[status] ?? [status, "neutral" as const]; return <Badge tone={tone}>{name}</Badge>; };

export default function SubscriptionPage() {
  const { entry } = useWorkspace();
  const [tab, setTab] = useState<Tab>(TABS.find((t) => t === entry.status) ?? "Your plan");
  const view = useResource<View>("subscription");
  const account = useAccount();
  const [invoice, setInvoice] = useState<number>();
  const changed = () => { view.reload(); account.reload(); };
  return <>
    <PageHeader title="Subscription" sub="What you pay NestStay. It is separate from the rent your residents pay you." />
    <Tabs label="Subscription" options={TABS} value={tab} onChange={setTab} />
    {tab === "Your plan" && <Remote resource={view} rows={5}>{(v) => <PlanTab view={v} changed={changed} bill={(id) => { setInvoice(id); setTab("Invoices"); changed(); }} />}</Remote>}
    {tab === "Usage" && <Usage />}
    {tab === "Invoices" && <Invoices open={invoice} changed={changed} />}
    {tab === "History" && <DataTable path="subscription/history" label="Plan history" icon="book" search={false} columns={[{ key: "createdAt", label: "When", render: (r) => moment(r.createdAt) }, { key: "kind", label: "What happened" }, { key: "fromPlan", label: "From" }, { key: "toPlan", label: "To" }, { key: "detail", label: "Details" }]} empty={{ title: "No changes yet" }} />}
  </>;
}

function PlanTab({ view: v, changed, bill }: { view: View; changed: () => void; bill: (invoice: number) => void }) {
  const catalog = useResource<Catalog>("subscription/plans");
  const [cycle, setCycle] = useState<Cycle>(v.cycle === "Annual" ? "Annual" : "Monthly");
  const [choice, setChoice] = useState<Plan>();
  const [asking, setAsking] = useState<"cancel" | "terms">();
  const toast = useToast();
  const paid = v.cycle === "Monthly" || v.cycle === "Annual", running = ["Trialing", "Active", "PastDue"].includes(v.status) && !!v.endsOn;
  return <>
    <Card title={v.plan} action={planStatus(v.status)} className="highlight">
      {v.message && (v.access === "Open" ? <Notice>{v.message}</Notice> : <Alert>{v.message}</Alert>)}
      <Details items={[
        ["Price", v.price > 0 ? `${inr(v.price)} ${v.cycle === "Annual" ? "a year" : "a month"}` : "Nothing to pay"],
        [v.status === "Trialing" ? "Trial ends" : v.cancelAtEnd ? "Ends" : paid ? "Renews after" : "Ends", v.endsOn ? `${day(v.endsOn)}${v.daysLeft ? `, ${plural(v.daysLeft, "day")} left` : ""}` : "No end date"],
        ...(v.graceUntil ? [["Pay before", day(v.graceUntil)] as [string, string]] : []), ...(v.credit > 0 ? [["Account credit", inr(v.credit)] as [string, string]] : []), ["Support", v.terms.support],
      ]} />
      {v.next && <Notice>{`From ${day(v.next.from)} you will have ${v.next.plan} with ${v.next.cycle.toLowerCase()} billing.`}</Notice>}
      {v.cancelAtEnd && <div className="account-banner"><span>Your plan is set to end. Nothing will be deleted, and you can continue it until then.</span><Button onClick={async () => { await send("POST", "subscription/resume"); toast("Your plan will continue"); changed(); }}>Continue my plan</Button></div>}
      {v.newTerms && <div className="account-banner"><span>{`${v.newTerms.plan} has changed. You keep what you agreed to unless you accept the new terms.`}</span><Button onClick={() => setAsking("terms")}>See new terms</Button></div>}
      {running && !v.cancelAtEnd && v.status !== "Legacy" && <Button variant="link" onClick={() => setAsking("cancel")}>Cancel my plan</Button>}
    </Card>

    <div className="card-head"><h2>Plans</h2><div className="segmented" role="group" aria-label="Billing period">{(["Monthly", "Annual"] as const).map((c) => <button type="button" key={c} aria-pressed={cycle === c} onClick={() => setCycle(c)}>{c}</button>)}</div></div>
    <Remote resource={catalog} rows={3}>{(c) => {
      const plans = [...v.custom, ...c.plans.filter((p) => !p.isTrial)];
      return plans.length ? <ul className="plans">{plans.map((p) => {
        const mine = p.id === v.planId && v.status !== "Expired" && v.status !== "Cancelled", same = mine && cycle === v.cycle;
        return <PlanCard key={p.id} plan={p} cycle={cycle} catalog={c} mark={same ? "Your plan" : undefined}>{!same && priceOf(p.terms, cycle) !== null && <Button variant="primary" aria-label={`Choose ${p.name}`} onClick={() => setChoice(p)}>Choose {p.name}</Button>}</PlanCard>;
      })}</ul> : <EmptyState icon="card" title="No plans are on sale yet">You can keep using what you have. Contact support if you need more.</EmptyState>;
    }}</Remote>

    {choice && <Order plan={choice} cycle={cycle} onClose={() => setChoice(undefined)} onBilled={(id) => { setChoice(undefined); bill(id); }} onPlanned={() => { setChoice(undefined); toast("Your next plan is set"); changed(); }} />}
    {asking === "cancel" && <Dialog title="Cancel your plan?" onClose={() => setAsking(undefined)}><p>You can use everything until {day(v.endsOn)}. After that your records stay safe. You can still sign in, see them, download them and choose a plan again.</p>
      <Form submit="Cancel my plan" cancel="Keep my plan" danger onCancel={() => setAsking(undefined)} onSubmit={async (f) => { await send("POST", "subscription/cancel", { reason: f.reason }); setAsking(undefined); toast("Your plan will end on its last day"); changed(); }}><TextField label="What could we have done better?" name="reason" maxLength={300} optional wide /></Form></Dialog>}
    {asking === "terms" && v.newTerms && <Confirm title="Accept the new terms?" submit="Accept new terms" danger={false} onClose={() => setAsking(undefined)} onConfirm={async () => { await send("POST", "subscription/next", { planId: v.planId, cycle: v.cycle }); setAsking(undefined); toast("The new terms start with your next period"); changed(); }}>
      {`From ${v.endsOn ? "the day after " + day(v.endsOn) : "your next period"}: ${inr(priceOf(v.newTerms, v.cycle as Cycle))} ${v.cycle === "Annual" ? "a year" : "a month"}, with ${v.newTerms.properties ?? "unlimited"} properties, ${v.newTerms.beds ?? "unlimited"} beds, ${v.newTerms.staff ?? "unlimited"} staff accounts and ${v.newTerms.storageMb === null ? "unlimited storage" : storage(v.newTerms.storageMb) + " of storage"}. You pay ${inr(v.price)} now.`}
    </Confirm>}
  </>;
}

type Quote = { plan: string; cycle: string; timing: string; periodStart: string; periodEnd: string; price: number; unused: number; discount: number; promoCode: string; promoProblem: string; taxRate: number; tax: number; credit: number; total: number; problems: string[] };
function Order({ plan, cycle, onClose, onBilled, onPlanned }: { plan: Plan; cycle: Cycle; onClose: () => void; onBilled: (invoice: number) => void; onPlanned: () => void }) {
  const [code, setCode] = useState("");
  const quote = useResource<Quote>("subscription/quote" + query({ planId: plan.id, cycle, promoCode: code }));
  return <Dialog title={`${plan.name}, ${cycle.toLowerCase()} billing`} onClose={onClose}>
    <Remote resource={quote} rows={4}>{(q) => {
      const now = q.timing === "Now", lines: [string, number][] = [[`${q.plan} plan`, q.price], ["Unused part of your current plan", -q.unused], [`Discount ${q.promoCode}`, -q.discount], [`Tax at ${q.taxRate}%`, q.tax], ["Account credit", -q.credit]];
      return <>
        <p>{now ? `For ${day(q.periodStart)} to ${day(q.periodEnd)}.` : `You keep your current plan until ${day(q.periodStart)}, when this one starts. There is nothing to pay today.`}</p>
        {q.problems.length > 0 && <Alert><b>This plan is too small for what you use now.</b><ul>{q.problems.map((p) => <li key={p}>{p}</li>)}</ul></Alert>}
        {now && <>
          <dl className="sum">{lines.filter(([, amount], i) => i === 0 || amount !== 0).map(([name, amount]) => <div key={name}><dt>{name}</dt><dd>{inr(amount)}</dd></div>)}<div className="total"><dt>To pay</dt><dd>{inr(q.total)}</dd></div></dl>
          <Form submit="Apply code" plain onSubmit={async (v) => setCode(v.code.trim())}><TextField label="Promo code" name="code" maxLength={30} autoComplete="off" defaultValue={code} optional /></Form>
          {q.promoProblem && <Alert>{q.promoProblem}</Alert>}
        </>}
        <Form submit={now ? (q.total > 0 ? "Create invoice" : "Start this plan") : "Use this plan next"} disabled={q.problems.length > 0 || !!q.promoProblem} onCancel={onClose} onSubmit={async (_, __, key) => {
          if (!now) { await send("POST", "subscription/next", { planId: plan.id, cycle }); onPlanned(); return; }
          onBilled((await send<{ id: number }>("POST", "subscription/order", { planId: plan.id, cycle, promoCode: code || null, expectedTotal: q.total }, key)).id);
        }} />
      </>;
    }}</Remote>
  </Dialog>;
}

type UsageLine = { key: string; name: string; used: number; limit: number | null; unit: string; percent: number | null };
type UsageMonth = { month: string; residents: number; beds: number; storageBytes: number; notifications: number; automationRuns: number; reports: number; apiCalls: number };
export function UsageLines({ lines }: { lines: UsageLine[] }) {
  const write = (l: UsageLine, n: number) => (l.key === "StorageMb" ? storage(n) : n.toLocaleString("en-IN"));
  return <ul className="meters">{lines.map((l) => <Meter key={l.key} name={l.name} used={write(l, l.used)} limit={l.limit === null ? null : write(l, l.limit)} percent={l.percent} />)}</ul>;
}
function Usage() {
  const usage = useResource<{ plan: string; limits: UsageLine[]; activity: { residents: number; automationRuns: number; reports: number; apiCalls: number }; months: UsageMonth[] }>("usage");
  return <Remote resource={usage} rows={5}>{(u) => { const rows = u.months.map((m) => ({ ...m, label: month(m.month) })); return <>
    <Card title={`Used from your ${u.plan} plan`}><UsageLines lines={u.limits} /><p className="quiet">We tell you before you reach a limit. Nothing is removed when you do; you only cannot add more.</p></Card>
    <Card title="This month"><Details items={[["Active residents", u.activity.residents], ["Automated tasks", u.activity.automationRuns.toLocaleString("en-IN")], ["Reports opened", u.activity.reports.toLocaleString("en-IN")], ["Requests to the app", u.activity.apiCalls.toLocaleString("en-IN")]]} /></Card>
    {rows.length > 1 && <div className="grid two"><Card title="Messages sent"><Chart label="Messages sent each month" rows={rows} series={[{ key: "notifications", name: "Messages" }]} kind="column" /></Card><Card title="Active residents"><Chart label="Active residents each month" rows={rows} series={[{ key: "residents", name: "Residents" }]} /></Card></div>}
  </>; }}</Remote>;
}

type Invoice = { id: number; number: string; status: string; planName: string; cycle: string; periodStart: string; periodEnd: string; total: number; dueOn: string; paidAt: string | null };
type Payment = { id: number; invoiceId: number; amount: number; status: string; method: string; reference: string; problem: string; createdAt: string; completedAt: string | null; refunded: number };
function Invoices({ open, changed }: { open?: number; changed: () => void }) {
  const list = useResource<{ invoices: Invoice[]; payments: Payment[]; online: boolean; testMode: boolean; instructions: string }>("subscription/invoices");
  const [busy, setBusy] = useState(0), [error, setError] = useState(""), [done, setDone] = useState("");
  const due = useRef<HTMLDivElement>(null);
  useEffect(() => { if (open && list.data) due.current?.scrollIntoView({ block: "nearest" }); }, [open, list.data]);
  async function pay(invoice: Invoice) {
    setBusy(invoice.id); setError(""); setDone("");
    try {
      const order = await send<Checkout>("POST", `subscription/invoices/${invoice.id}/pay`);
      const proof = await payWithProvider(order, `${invoice.planName} plan, ${invoice.number}`);
      if (proof) {
        const result = await send<{ status: string; problem: string }>("POST", `subscription/payments/${order.id}/verify`, proof);
        setDone(result.status === "Paid" ? `Thank you. ${invoice.number} is paid and your plan is active.` : result.problem || "The bank has not confirmed this payment yet. It will be recorded as soon as it does.");
        changed();
      }
    } catch (e) { setError((e as Error).message); } finally { setBusy(0); list.reload(); }
  }
  const file = (path: string, name: string) => { setError(""); download(path, name).catch((e) => setError(e.message)); };
  return <Remote resource={list} rows={4}>{(l) => { const waiting = l.invoices.filter((i) => i.status === "Open"); return <>
    {error && <Alert>{error}</Alert>}{done && <Notice>{done}</Notice>}
    {l.online && l.testMode && <p className="quiet">Payments are in test mode. No money moves.</p>}
    {waiting.map((i) => <div key={i.id} ref={due}><Card title={`${i.number} is waiting for payment`} className="highlight">
      <Details items={[["Plan", `${i.planName}, ${i.cycle.toLowerCase()}`], ["Period", `${day(i.periodStart)} to ${day(i.periodEnd)}`], ["Due", day(i.dueOn)], ["To pay", inr(i.total)]]} />
      {!l.online && <p>{l.instructions || "Online payment is not available yet. Contact support to pay this invoice."}</p>}
      <div className="tools">{l.online && <Button variant="primary" busy={busy === i.id} onClick={() => void pay(i)}>Pay {inr(i.total)}</Button>}<Button onClick={() => file(`subscription/invoices/${i.id}/pdf`, `${i.number}.pdf`)}>Download invoice</Button></div>
      {l.online && l.instructions && <details><summary>Pay another way</summary><p className="prose">{l.instructions}</p></details>}
    </Card></div>)}
    <Card title="Invoices">{l.invoices.length ? <div className="table-scroll" role="region" aria-label="Subscription invoices" tabIndex={0}><table><thead><tr><th scope="col">Invoice</th><th scope="col">Plan</th><th scope="col">Period</th><th scope="col">Status</th><th scope="col" className="numeric">Total</th><th scope="col">Actions</th></tr></thead>
      <tbody>{l.invoices.map((i) => { const payment = l.payments.find((p) => p.invoiceId === i.id && (p.status === "Paid" || p.status === "Refunded")); return <tr key={i.id}><td data-label="Invoice">{i.number}</td><td data-label="Plan">{i.planName}</td><td data-label="Period">{day(i.periodStart)} to {day(i.periodEnd)}</td><td data-label="Status"><Badge>{i.status === "Void" ? "Cancelled" : i.status}</Badge></td><td data-label="Total" className="numeric">{inr(i.total)}</td>
        <td data-label="Actions"><div className="row-actions"><Button variant="link" aria-label={`Download invoice ${i.number}`} onClick={() => file(`subscription/invoices/${i.id}/pdf`, `${i.number}.pdf`)}>Invoice</Button>{payment && <Button variant="link" aria-label={`Download receipt for ${i.number}`} onClick={() => file(`subscription/payments/${payment.id}/receipt`, `${i.number}-receipt.pdf`)}>Receipt</Button>}</div></td></tr>; })}</tbody></table></div> : <EmptyState icon="receipt" title="No invoices yet">They appear here when you choose a plan.</EmptyState>}</Card>
    {l.payments.length > 0 && <Card title="Payments"><div className="table-scroll" role="region" aria-label="Subscription payments" tabIndex={0}><table><thead><tr><th scope="col">Date</th><th scope="col">Invoice</th><th scope="col">Method</th><th scope="col">Status</th><th scope="col" className="numeric">Amount</th></tr></thead>
      <tbody>{l.payments.map((p) => <tr key={p.id}><td data-label="Date">{moment(p.completedAt ?? p.createdAt)}</td><td data-label="Invoice">{l.invoices.find((i) => i.id === p.invoiceId)?.number}</td><td data-label="Method">{p.method || "Online"}{p.reference && <small>{p.reference}</small>}</td><td data-label="Status"><Badge tone={p.status === "Paid" ? "good" : p.status === "Failed" ? "danger" : "warn"}>{p.status === "Created" ? "Started" : p.status}</Badge>{p.problem && <small>{p.problem}</small>}{p.refunded > 0 && <small>{inr(p.refunded)} refunded</small>}</td><td data-label="Amount" className="numeric">{inr(p.amount)}</td></tr>)}</tbody></table></div></Card>}
  </>; }}</Remote>;
}
