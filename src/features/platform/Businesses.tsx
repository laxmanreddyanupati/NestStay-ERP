import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, get, send } from "../../lib/api";
import { day, inr, moment, title as words } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Details, Dialog, EmptyState, Form, Notice, PageHeader, Remote, SelectField, Tabs, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";
import { planStatus, UsageLines } from "../account/SubscriptionPage";
import type { Plan } from "../account/plans";

type Detail = {
  id: number; publicId: string; name: string; status: string; statusReason: string; statusAt: string | null; ownerName: string; email: string; phone: string; emailVerified: boolean; phoneVerified: boolean; billingName: string; billingEmail: string; gstin: string; address: string; city: string; state: string; pincode: string;
  verification: string; createdAt: string; onboardedAt: string | null; customDomain: string | null; domainValue: string; domainVerifiedAt: string | null; referralCode: string;
  subscription: { status: string; cycle: string; price: number; planId: number | null; plan: string; startsOn: string | null; endsOn: string | null; graceUntil: string | null; cancelAtEnd: boolean; mrr: number }; limits: Parameters<typeof UsageLines>[0]["lines"]; credit: number;
  history: { id: number; createdAt: string; kind: string; fromPlan: string; toPlan: string; detail: string }[];
  invoices: { id: number; number: string; status: string; planName: string; cycle: string; periodStart: string; periodEnd: string; total: number; dueOn: string; paidAt: string | null }[];
  payments: { id: number; invoiceId: number; amount: number; status: string; method: string; reference: string; problem: string; completedAt: string | null; refunded: number }[];
  access: { reason: string; expiresAt: string } | null;
};
const STATES = ["Pending", "Active", "Suspended", "Archived", "Rejected"];
const tone = (status: string) => (status === "Active" ? "good" : status === "Pending" ? "warn" : status === "Suspended" || status === "Rejected" ? "danger" : "neutral");

export function BusinessesPage() {
  const { entry, user } = useWorkspace();
  const [open, setOpen] = useState<number | undefined>(entry.id), [revision, setRevision] = useState(0);
  const plans = useResource<{ plans: { plan: Plan }[] }>(user.role === "SuperAdmin" || user.permissions?.includes("plans") ? "super-admin/plans" : null);
  const filters = [{ key: "status", label: "Status", all: "All businesses", options: [...STATES, { value: "Trialing", label: "On trial" }, { value: "PastDue", label: "Payment due" }, { value: "Expired", label: "Plan ended" }] },
    ...(plans.data ? [{ key: "plan", label: "Plan", all: "All plans", options: plans.data.plans.map(({ plan }) => ({ value: plan.id, label: plan.name })) }] : [])];
  return <>
    <PageHeader title="Businesses" sub="The hostels and PGs that use NestStay. Here you see their account, plan and use, and not their residents." />
    <DataTable path="super-admin/businesses" label="Businesses" icon="building" search="Search businesses" revision={revision} filters={filters} initial={entry.status ? { status: entry.status } : {}} exportName="Businesses"
      columns={[{ key: "name", label: "Business", render: (r) => <>{r.name}<small>{r.publicId} · {r.owner}</small></> }, { key: "status", label: "Account", render: (r) => <Badge tone={tone(r.status)}>{r.status}</Badge> }, { key: "subscription", label: "Plan", render: (r) => <>{planStatus(r.subscription)}{r.endsOn && <small>until {day(r.endsOn)}</small>}</> }, { key: "properties", label: "Properties", numeric: true }, { key: "beds", label: "Beds", numeric: true }, { key: "residents", label: "Residents", numeric: true }, { key: "createdAt", label: "Joined", render: (r) => day(r.createdAt) }]}
      empty={{ title: "No businesses yet" }} actions={(r) => <Button variant="link" aria-label={`Open ${r.name}`} onClick={() => setOpen(r.id)}>Open</Button>} />
    {open !== undefined && <Business id={open} onClose={() => setOpen(undefined)} changed={() => setRevision((n) => n + 1)} />}
  </>;
}

const TABS = ["Account", "Usage", "Billing", "History", "Records"] as const;
type Ask = { title: string; text: string; submit: string; path: string; danger?: boolean };
function Business({ id, onClose, changed }: { id: number; onClose: () => void; changed: () => void }) {
  const { user } = useWorkspace();
  const business = useResource<Detail>(`super-admin/businesses/${id}`);
  const [tab, setTab] = useState<(typeof TABS)[number]>("Account"), [ask, setAsk] = useState<Ask>(), [more, setMore] = useState<"trial" | "plan" | "credit">();
  const toast = useToast(), path = `super-admin/businesses/${id}`;
  const may = (permission: string) => user.role === "SuperAdmin" || !!user.permissions?.includes(permission);
  const done = (message: string) => { setAsk(undefined); setMore(undefined); toast(message); business.reload(); changed(); };
  const tabs = TABS.filter((t) => (t !== "Billing" || may("billing")) && (t !== "Records" || may("support")));
  return <Dialog title={business.data?.name ?? "Business"} eyebrow={business.data?.publicId} onClose={onClose} drawer wide><Remote resource={business} rows={8}>{(b) => {
    const s = b.subscription;
    return <>
      <div className="tools"><Badge tone={tone(b.status)}>{b.status}</Badge>{planStatus(s.status)}<Badge tone={b.verification === "Verified" ? "good" : "neutral"}>{b.verification === "Verified" ? "Verified" : "Not verified"}</Badge></div>
      {b.statusReason && b.status !== "Active" && <p className="quiet">{`${b.status} ${moment(b.statusAt)}: ${b.statusReason}`}</p>}
      <Tabs label="Business" options={tabs} value={tab} onChange={setTab} />
      {tab === "Account" && <>
        <Details items={[["Owner", b.ownerName], ["Email", <>{b.email} {b.emailVerified && <Badge tone="good">Confirmed</Badge>}</>], ["Mobile", <>{b.phone || "—"} {b.phoneVerified && <Badge tone="good">Confirmed</Badge>}</>], ["Address", [b.address, b.city, b.state, b.pincode].filter(Boolean).join(", ")], ["Invoices go to", b.billingEmail || b.email], ["GSTIN", b.gstin], ["Joined", day(b.createdAt)], ["Setup finished", b.onboardedAt ? day(b.onboardedAt) : "Not yet"], ["Web address", b.customDomain ? `${b.customDomain}${b.domainVerifiedAt ? ", checked" : ", not checked"}` : ""]]} />
        <div className="actions">
          {b.status === "Pending" && <><Button variant="primary" onClick={async () => { await send("POST", `${path}/approve`); done(`${b.name} is approved`); }}>Approve</Button><Button variant="danger" onClick={() => setAsk({ title: `Reject ${b.name}?`, text: "They cannot start using NestStay. The owner sees your reason.", submit: "Reject", path: "reject", danger: true })}>Reject</Button></>}
          {b.status === "Active" && <Button variant="danger" onClick={() => setAsk({ title: `Suspend ${b.name}?`, text: "Staff and residents cannot use NestStay until you reactivate it. The owner can still sign in, pay, ask for help and download their records. Nothing is deleted.", submit: "Suspend", path: "suspend", danger: true })}>Suspend</Button>}
          {["Suspended", "Archived", "Rejected"].includes(b.status) && <Button variant="primary" onClick={() => setAsk({ title: `Reactivate ${b.name}?`, text: "Everything opens again as their plan allows.", submit: "Reactivate", path: "reactivate" })}>Reactivate</Button>}
          {b.status !== "Archived" && <Button onClick={() => setAsk({ title: `Archive ${b.name}?`, text: "For a business that has left. The account closes and every record is kept.", submit: "Archive", path: "archive", danger: true })}>Archive</Button>}
          <Button onClick={() => setAsk({ title: "Sign everyone out?", text: "For a stolen device or a changed owner. Everyone in this business signs in again.", submit: "Sign everyone out", path: "sign-out", danger: true })}>Sign everyone out</Button>
        </div>
        <Form key={b.verification} submit="Save verification" plain onSubmit={async (v) => { await send("POST", `${path}/verification`, { result: v.result, note: v.note }); done("Verification saved"); }}><SelectField label="Business verification" name="result" options={[{ value: "Unverified", label: "Not verified" }, "Verified", "Rejected"]} defaultValue={b.verification} /><TextField label="What was checked" name="note" maxLength={300} optional /></Form>
        {b.customDomain && !b.domainVerifiedAt && <div className="result-link"><p>Look up the TXT record <code>{`_neststay.${b.customDomain}`}</code>. Confirm only if it holds this value. NestStay does not change any DNS.</p><code>{b.domainValue}</code><Button onClick={async () => { await send("POST", `${path}/domain`); done("Domain confirmed"); }}>The record is there</Button></div>}
      </>}
      {tab === "Usage" && <UsageLines lines={b.limits} />}
      {tab === "Billing" && <Billing business={b} done={done} more={setMore} />}
      {tab === "History" && (b.history.length ? <ul className="notes">{b.history.map((h) => <li key={h.id}><strong>{h.kind}</strong><p>{[h.fromPlan && h.toPlan && h.fromPlan !== h.toPlan ? `${h.fromPlan} to ${h.toPlan}` : h.toPlan || h.fromPlan, h.detail].filter(Boolean).join(". ")}</p><small>{moment(h.createdAt)}</small></li>)}</ul> : <EmptyState icon="book" title="No changes yet" />)}
      {tab === "Records" && <Records id={id} access={b.access} />}

      {ask && <Dialog title={ask.title} onClose={() => setAsk(undefined)}><p>{ask.text}</p><Form submit={ask.submit} danger={ask.danger} onCancel={() => setAsk(undefined)} onSubmit={async (v) => { await send("POST", `${path}/${ask.path}`, { reason: v.reason }); done("Done"); }}><TextField label="Reason" name="reason" maxLength={300} hint="Kept in the audit log of both sides" wide /></Form></Dialog>}
      {more === "trial" && <Dialog title="Extend the trial" onClose={() => setMore(undefined)}><Form submit="Extend" onCancel={() => setMore(undefined)} onSubmit={async (v) => { await send("POST", `${path}/extend-trial`, { days: Number(v.days), reason: v.reason }); done("Trial extended"); }}><TextField label="Days to add" name="days" type="number" min={1} max={90} defaultValue={7} /><TextField label="Reason" name="reason" maxLength={300} /></Form></Dialog>}
      {more === "plan" && <GivePlan path={path} id={id} onClose={() => setMore(undefined)} done={done} />}
      {more === "credit" && <Dialog title="Change account credit" onClose={() => setMore(undefined)}><p>Credit reduces their next invoices. It is not paid out. The balance is {inr(b.credit)}.</p><Form submit="Save" onCancel={() => setMore(undefined)} onSubmit={async (v) => { await send("POST", `${path}/credit`, { amount: Number(v.amount), reason: v.reason }); done("Credit changed"); }}><TextField label="Amount" name="amount" type="number" step="0.01" hint="Use a minus to take credit away" /><TextField label="Reason" name="reason" maxLength={300} /></Form></Dialog>}
    </>;
  }}</Remote></Dialog>;
}

function GivePlan({ path, id, onClose, done }: { path: string; id: number; onClose: () => void; done: (message: string) => void }) {
  const { user } = useWorkspace();
  const may = user.role === "SuperAdmin" || user.permissions?.includes("plans"), plans = useResource<{ plans: { plan: Plan; isArchived: boolean; forTenantId: number | null }[] }>(may ? "super-admin/plans" : null);
  return <Dialog title="Give a plan without payment" onClose={onClose}><p>For partners and special agreements. It does not count as revenue.</p>{!may ? <Alert>You need the Plans and offers permission to choose a plan.</Alert> : <Remote resource={plans} rows={2}>{(p) => <Form submit="Give plan" onCancel={onClose} onSubmit={async (v) => { await send("POST", `${path}/give-plan`, { planId: Number(v.planId), until: v.until || null, reason: v.reason }); done("Plan given"); }}>
    <SelectField label="Plan" name="planId" options={p.plans.filter((x) => !x.isArchived && !x.plan.isTrial && (x.forTenantId === null || x.forTenantId === id)).map((x) => ({ value: x.plan.id, label: x.plan.name }))} /><TextField label="Until" name="until" type="date" hint="Leave empty for no end date" optional /><TextField label="Reason" name="reason" maxLength={300} wide /></Form>}</Remote>}</Dialog>;
}

type Action = { kind: "payment" | "void"; id: number; number: string; total: number } | { kind: "refund"; id: number; number: string; total: number; online: boolean };
function Billing({ business: b, done, more }: { business: Detail; done: (message: string) => void; more: (kind: "trial" | "plan" | "credit") => void }) {
  const [act, setAct] = useState<Action>(), [error, setError] = useState("");
  const path = `super-admin/businesses/${b.id}`, s = b.subscription, close = () => setAct(undefined);
  const after = (message: string) => { close(); done(message); };
  return <>
    <Details items={[["Plan", s.plan], ["Price", s.price ? `${inr(s.price)} ${s.cycle === "Annual" ? "a year" : "a month"}` : "Nothing to pay"], ["Runs until", s.endsOn ? day(s.endsOn) : "No end date"], ["Recurring revenue", `${inr(s.mrr)} a month`], ["Account credit", inr(b.credit)], ...(s.cancelAtEnd ? [["Ends", "Cancelled by the owner"] as [string, string]] : [])]} />
    <div className="actions">{s.status === "Trialing" && <Button onClick={() => more("trial")}>Extend the trial</Button>}<Button onClick={() => more("plan")}>Give a plan</Button><Button onClick={() => more("credit")}>Change credit</Button></div>
    {error && <Alert>{error}</Alert>}
    <h3>Invoices</h3>{b.invoices.length ? <div className="table-scroll" role="region" aria-label="Invoices of this business" tabIndex={0}><table><thead><tr><th scope="col">Invoice</th><th scope="col">Status</th><th scope="col">Due</th><th scope="col" className="numeric">Total</th><th scope="col">Actions</th></tr></thead><tbody>{b.invoices.map((i) => <tr key={i.id}><td data-label="Invoice">{i.number}<small>{i.planName}, {i.cycle.toLowerCase()}</small></td><td data-label="Status"><Badge>{i.status === "Void" ? "Cancelled" : i.status}</Badge></td><td data-label="Due">{day(i.dueOn)}</td><td data-label="Total" className="numeric">{inr(i.total)}</td>
      <td data-label="Actions"><div className="row-actions"><Button variant="link" aria-label={`PDF of ${i.number}`} onClick={() => { setError(""); download(`${path}/invoices/${i.id}/pdf`, `${i.number}.pdf`).catch((e) => setError(e.message)); }}>PDF</Button>{i.status === "Open" && <><Button variant="link" aria-label={`Record payment for ${i.number}`} onClick={() => setAct({ kind: "payment", id: i.id, number: i.number, total: i.total })}>Record payment</Button><Button variant="link" aria-label={`Cancel ${i.number}`} onClick={() => setAct({ kind: "void", id: i.id, number: i.number, total: i.total })}>Cancel</Button></>}</div></td></tr>)}</tbody></table></div> : <EmptyState icon="receipt" title="No invoices yet" />}
    {b.payments.length > 0 && <><h3>Payments</h3><div className="table-scroll" role="region" aria-label="Payments of this business" tabIndex={0}><table><thead><tr><th scope="col">Paid</th><th scope="col">Method</th><th scope="col">Status</th><th scope="col" className="numeric">Amount</th><th scope="col">Actions</th></tr></thead><tbody>{b.payments.map((p) => <tr key={p.id}><td data-label="Paid">{moment(p.completedAt)}<small>{b.invoices.find((i) => i.id === p.invoiceId)?.number}</small></td><td data-label="Method">{p.method || "Online"}{p.reference && <small>{p.reference}</small>}</td><td data-label="Status"><Badge tone={p.status === "Paid" ? "good" : p.status === "Failed" ? "danger" : "warn"}>{p.status}</Badge>{p.problem && <small>{p.problem}</small>}</td><td data-label="Amount" className="numeric">{inr(p.amount)}{p.refunded > 0 && <small>{inr(p.refunded)} refunded</small>}</td>
      <td data-label="Actions">{p.status === "Paid" && p.amount > p.refunded && <Button variant="link" aria-label={`Refund ${inr(p.amount)}`} onClick={() => setAct({ kind: "refund", id: p.id, number: b.invoices.find((i) => i.id === p.invoiceId)?.number ?? "", total: p.amount - p.refunded, online: p.method === "Online" || p.method === "" })}>Refund</Button>}</td></tr>)}</tbody></table></div></>}
    {act?.kind === "payment" && <Dialog title={`Record payment for ${act.number}`} onClose={close}><p>Only when {inr(act.total)} has really arrived. The plan starts at once.</p><Form submit="Record payment" onCancel={close} onSubmit={async (v) => { await send("POST", `${path}/invoices/${act.id}/payment`, { method: v.method, reference: v.reference }); after("Payment recorded"); }}><SelectField label="Method" name="method" options={["Bank transfer", "UPI", "Cheque"]} /><TextField label="Reference" name="reference" maxLength={100} hint="From the bank statement" /></Form></Dialog>}
    {act?.kind === "void" && <Dialog title={`Cancel ${act.number}?`} onClose={close}><p>The customer can choose a plan again. Credit and codes used on it are given back.</p><Form submit="Cancel invoice" cancel="Keep it" danger onCancel={close} onSubmit={async () => { await send("POST", `${path}/invoices/${act.id}/void`); after("Invoice cancelled"); }} /></Dialog>}
    {act?.kind === "refund" && <Dialog title={`Refund a payment for ${act.number}`} onClose={close}><p>{act.online ? "The payment provider sends the money back to the customer." : "Send the money yourself first, and write down the reference here."} A refund does not change the plan.</p><Form submit="Refund" danger onCancel={close} onSubmit={async (v, _, key) => { await send("POST", `${path}/payments/${act.id}/refund`, { amount: Number(v.amount), reason: v.reason, reference: v.reference || null }, key); after("Refund saved"); }}><TextField label="Amount" name="amount" type="number" min={0.01} max={act.total} step="0.01" defaultValue={act.total} /><TextField label="Reason" name="reason" maxLength={300} />{!act.online && <TextField label="Transfer reference" name="reference" maxLength={100} />}</Form></Dialog>}
  </>;
}

const KINDS = ["properties", "residents", "invoices", "imports"] as const;
function Records({ id, access }: { id: number; access: Detail["access"] }) {
  const [kind, setKind] = useState<(typeof KINDS)[number]>(), [rows, setRows] = useState<Record<string, unknown>[]>(), [error, setError] = useState("");
  async function look(next: (typeof KINDS)[number]) { setKind(next); setRows(undefined); setError(""); try { setRows(await get(`super-admin/businesses/${id}/records/${next}`)); } catch (e) { setError((e as Error).message); } }
  if (!access) return <EmptyState icon="shield" title="The owner has not allowed this">Ask them to allow support access on their Account page. It ends by itself, and every look is written in both audit logs.</EmptyState>;
  const show = (value: unknown) => value === null || value === "" ? "—" : typeof value === "boolean" ? (value ? "Yes" : "No") : typeof value === "string" && /^\d{4}-\d\d-\d\d/.test(value) ? day(value) : String(value);
  return <><Notice>{`Allowed until ${moment(access.expiresAt)}. Reason: ${access.reason}`}</Notice><p className="quiet">You can only read. Each list you open is written in the audit log of both sides.</p>
    <div className="tools">{KINDS.map((k) => <Button key={k} aria-pressed={k === kind} onClick={() => void look(k)}>{words(k)}</Button>)}</div>{error && <Alert>{error}</Alert>}
    {rows && (rows.length ? <div className="table-scroll" role="region" aria-label={words(kind!)} tabIndex={0}><table><thead><tr>{Object.keys(rows[0]).map((k) => <th scope="col" key={k}>{words(k)}</th>)}</tr></thead><tbody>{rows.map((r) => <tr key={String(r.id)}>{Object.entries(r).map(([k, v]) => <td key={k} data-label={words(k)}>{show(v)}</td>)}</tr>)}</tbody></table></div> : <EmptyState title="Nothing recorded" />)}</>;
}

