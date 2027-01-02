import { useEffect, useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, inr, month, plural, today } from "../../lib/format";
import { useDebounced, useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Button, Card, CheckField, Details, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Skeleton, Stat, Stats, Tabs, TextField, useToast } from "../../ui";
import { AccountField } from "./common";

type Line = { kind: string; description: string; amount: number };
type Draft = { residentId: number; resident: string; property: string; room: string; key: string; periodStart: string; periodEnd: string; dueDate: string; lines: Line[]; total: number; outstanding: number; advance: number };
type Run = { count: number; total: number; rent: number; extras: number; discounts: number; advance: number; invoices: Draft[] };
type Item = { id: number; residentId: number; resident: string; kind: string; description: string; mode: string; amount: number; recurring: boolean; startsOn: string; endsOn: string | null; invoiceId: number | null };
type Settings = { id: number; name: string; billingCycle: string; rentDueDay: number | null; paymentDueDays: number; prorateFirstMonth: boolean; prorateTransfers: boolean; creditUnusedDays: boolean; chargeShortNotice: boolean; noticeDays: number; lateFeeMode: string; lateFeeAmount: number; lateFeeGraceDays: number; lateFeeCap: number; expenseApprovalOver: number };
const TABS = ["Rent invoices", "Services and discounts", "Billing rules"] as const;
type Tab = (typeof TABS)[number];

export default function BillingPage() {
  const { entry } = useWorkspace();
  const [tab, setTab] = useState<Tab>(TABS.find((t) => t === entry.status) ?? TABS[0]);
  const [charging, setCharging] = useState(false);
  return <>
    <PageHeader title="Billing" sub="Check what will be charged, then issue it. The same period is never billed twice."><Button icon="plus" onClick={() => setCharging(true)}>Charge a resident</Button></PageHeader>
    <Tabs label="Billing sections" options={TABS} value={tab} onChange={setTab} />
    {tab === TABS[0] ? <RentRun /> : tab === TABS[1] ? <Items /> : <Rules />}
    {charging && <Charge close={() => setCharging(false)} />}
  </>;
}

function RentRun() {
  const { propertyId, revision, changed } = useWorkspace();
  const [period, setPeriod] = useState(today().slice(0, 7));
  const [due, setDue] = useState("");
  const [skip, setSkip] = useState<Set<number>>(new Set());
  const [preview, setPreview] = useState<Run & { asked: string }>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const toast = useToast();
  const wanted = JSON.stringify({ month: period, dueDate: due || null, propertyId: propertyId ?? null }), settled = useDebounced(wanted);
  // Only figures for the month, date and property chosen now may be shown or issued.
  const run = preview?.asked === wanted ? preview : undefined;
  useEffect(() => {
    let live = true;
    setError("");
    setSkip(new Set());
    if (!JSON.parse(settled).month) return;
    send<Run>("POST", "billing/preview", JSON.parse(settled)).then((r) => { if (live) setPreview({ ...r, asked: settled }); }).catch((e) => { if (live) { setPreview(undefined); setError(e.message); } });
    return () => { live = false; };
  }, [settled, attempt, revision]);
  // Choosing people changes the totals the server will compare with, so they are added up from the same rows.
  const chosen = run?.invoices.filter((i) => !skip.has(i.residentId)) ?? [];
  const total = Math.round(chosen.reduce((s, i) => s + i.total * 100, 0)) / 100;
  return <>
    <div className="filters" role="group" aria-label="Billing period">
      <span className="range"><label htmlFor="bill-month">Month</label><input id="bill-month" type="month" value={period} onChange={(e) => setPeriod(e.target.value)} /></span>
      <span className="range"><label htmlFor="bill-due">Due date</label><input id="bill-due" type="date" value={due} min={period ? `${period}-01` : undefined} onChange={(e) => setDue(e.target.value)} /></span>
      <small>{due ? "Every invoice gets this due date." : "Leave the due date empty to use each property's rule."}</small>
    </div>
    {error && <Alert onRetry={() => setAttempt((n) => n + 1)}>{error}</Alert>}
    {!run && !error && period && <Skeleton />}
    {run && (run.count === 0 ? <EmptyState icon="check" title={`Nothing to bill for ${month(period)}`}>Everyone is billed, or no rent falls in this period.</EmptyState> : <>
      <Stats label="Before you issue"><Stat label="Invoices" value={chosen.length} note={`for ${month(period)}`} /><Stat label="Total" value={inr(total)} note={`rent ${inr(run.rent)}`} /><Stat label="Services" value={inr(run.extras)} /><Stat label="Discounts" value={inr(run.discounts)} /><Stat label="Paid from advances" value={inr(run.advance)} /></Stats>
      <Card title="What will be charged" action={<Form className="bare" submit={`Issue ${plural(chosen.length, "invoice")}`} disabled={!chosen.length} onSubmit={async () => {
        const result = await send<{ added: number }>("POST", "billing/confirm", { ...JSON.parse(settled), residentIds: skip.size ? [...new Set(chosen.map((i) => i.residentId))] : null, expectedCount: chosen.length, expectedTotal: total });
        toast(`${plural(result.added, "invoice")} issued`); changed(); setAttempt((n) => n + 1);
      }} />}>
        <div className="table-scroll" role="region" aria-label="Draft invoices" tabIndex={0}><table><caption className="sr-only">Draft invoices</caption><thead><tr><th scope="col">Include</th><th scope="col">Resident</th><th scope="col">Period</th><th scope="col">Charges</th><th scope="col">Due</th><th scope="col" className="numeric">Already owed</th><th scope="col" className="numeric">Total</th></tr></thead>
          <tbody>{run.invoices.map((i) => <tr key={`${i.residentId}:${i.key}`}>
            <td data-label="Include"><input type="checkbox" aria-label={`Bill ${i.resident} for ${day(i.periodStart)}`} checked={!skip.has(i.residentId)} onChange={(e) => { const next = new Set(skip); if (e.target.checked) next.delete(i.residentId); else next.add(i.residentId); setSkip(next); }} /></td>
            <td data-label="Resident"><div>{i.resident}<br /><small className="quiet">{i.property} / {i.room}</small></div></td><td data-label="Period">{day(i.periodStart)} to {day(i.periodEnd)}</td>
            <td data-label="Charges"><ul>{i.lines.map((l, n) => <li key={n}>{l.description} <span className="nowrap">{inr(l.amount)}</span></li>)}{i.advance > 0 && <li className="quiet">{inr(i.advance)} comes from their advance</li>}</ul></td>
            <td data-label="Due" className="nowrap">{day(i.dueDate)}</td><td data-label="Already owed" className="numeric">{inr(i.outstanding)}</td><td data-label="Total" className="numeric">{inr(i.total)}</td></tr>)}</tbody></table></div>
      </Card>
    </>)}
  </>;
}

function Charge({ close }: { close: () => void }) {
  const { changed } = useWorkspace();
  const toast = useToast();
  const [person, setPerson] = useState(0);
  return <Dialog id="editor" title="Charge a resident" onClose={close}><p>Creates a separate invoice now. Use Services and discounts for something that belongs on the next rent invoice.</p>
    <Form submit="Save" onCancel={close} onSubmit={async (v, _, key) => { await send("POST", "billing/charges", { residentId: person, kind: v.kind, description: v.description, amount: Number(v.amount), dueDate: v.dueDate }, key); toast("Invoice issued"); changed(); close(); }}>
      <AccountField value={person} onChange={setPerson} /><SelectField label="For" name="kind" options={["Food", "Service", "Other"]} /><TextField label="Description" name="description" maxLength={150} /><TextField label="Amount (₹)" name="amount" type="number" min={0.01} step="0.01" /><TextField label="Due date" name="dueDate" type="date" min={today()} defaultValue={today()} />
    </Form></Dialog>;
}

function Items() {
  const { propertyId, revision, changed, owner } = useWorkspace();
  const items = useResource<Item[]>("billing/items" + query({ propertyId }));
  useReloadOn(revision, items.reload);
  const [adding, setAdding] = useState(false);
  const [ending, setEnding] = useState<Item>();
  const [person, setPerson] = useState(0);
  const [kind, setKind] = useState("Food");
  const toast = useToast();
  return <><Card title="Services and discounts" action={<Button variant="primary" icon="plus" onClick={() => setAdding(true)}>Add to an invoice</Button>}><p className="quiet">Each one is added to the resident's next rent invoice, or to every invoice until it ends.</p>
    <Remote resource={items}>{(list) => list.length ? <ul className="queue">{list.map((i) => <li key={i.id}><div><strong>{i.resident}: {i.description}</strong><small>{i.kind} · {i.mode === "Percent" ? `${i.amount}% of rent` : inr(i.amount)} · {i.recurring ? `every invoice from ${day(i.startsOn)}${i.endsOn ? ` to ${day(i.endsOn)}` : ""}` : i.invoiceId ? `on invoice #${i.invoiceId}` : `next invoice from ${day(i.startsOn)}`}</small></div>
      {(i.recurring ? !i.endsOn || i.endsOn > today() : !i.invoiceId) && (owner || i.kind !== "Discount") && <Button onClick={() => setEnding(i)} aria-label={`${i.recurring ? "End" : "Remove"} ${i.description} for ${i.resident}`}>{i.recurring ? "End" : "Remove"}</Button>}</li>)}</ul> : <EmptyState icon="receipt" title="No services or discounts yet" />}</Remote></Card>
    {adding && <Dialog id="editor" title="Add to an invoice" onClose={() => setAdding(false)}><Form submit="Save" onCancel={() => setAdding(false)} onSubmit={async (v) => { await send("POST", "billing/items", { residentId: person, kind, description: v.description, amount: Number(v.amount), mode: v.mode || "Amount", recurring: v.recurring === "yes", startsOn: v.startsOn, endsOn: v.endsOn || null }); toast("Saved. It will be on the next rent invoice."); changed(); setAdding(false); }}>
      <AccountField value={person} onChange={setPerson} />
      <SelectField label="Type" name="kind" options={["Food", "Service", "Other", ...(owner ? ["Discount"] : [])]} value={kind} onChange={(e) => setKind(e.target.value)} />
      <TextField label="Description" name="description" maxLength={150} />
      {kind === "Discount" && <SelectField label="Discount by" name="mode" options={[{ value: "Amount", label: "Amount" }, { value: "Percent", label: "Percentage of rent" }]} />}
      <TextField label="Amount" name="amount" type="number" min={0.01} step="0.01" />
      <SelectField label="How often" name="recurring" options={[{ value: "no", label: "Once" }, { value: "yes", label: "Every rent invoice" }]} />
      <TextField label="From" name="startsOn" type="date" defaultValue={today()} /><TextField label="Until" name="endsOn" type="date" optional />
    </Form></Dialog>}
    {ending && <Dialog id="editor" title={`${ending.recurring ? "End" : "Remove"} ${ending.description}`} onClose={() => setEnding(undefined)}><p>Invoices already issued do not change.</p><Form submit="Confirm" danger onCancel={() => setEnding(undefined)} onSubmit={async (v) => { await send("POST", `billing/items/${ending.id}/end`, { on: v.on || null }); toast("Saved"); changed(); setEnding(undefined); }}>{ending.recurring && <TextField label="Last day" name="on" type="date" defaultValue={today()} />}</Form></Dialog>}
  </>;
}

const fees: Record<string, string> = { None: "No late fee", Fixed: "A fixed amount, once", Percent: "A percentage of what is unpaid, once", Daily: "An amount for each day late" };
function Rules() {
  const { owner, propertyId, revision, changed } = useWorkspace();
  const settings = useResource<Settings[]>("billing/settings");
  useReloadOn(revision, settings.reload);
  const [editing, setEditing] = useState<Settings>();
  return <Remote resource={settings}>{(all) => { const list = all.filter((s) => !propertyId || s.id === propertyId); return list.length ? <>{list.map((s) => <Card key={s.id} title={s.name} action={owner && <Button onClick={() => setEditing(s)} aria-label={`Edit billing rules for ${s.name}`}>Edit</Button>}>
    <Details items={[["Billing month", s.billingCycle === "Joining" ? "From each joining date" : "Calendar month"], ["Rent is due", s.billingCycle === "Joining" || !s.rentDueDay ? `${plural(s.paymentDueDays, "day")} after the period starts` : `Day ${s.rentDueDay} of the month`], ["First month", s.prorateFirstMonth ? "Only the days stayed" : "Full rent"], ["Room change", s.prorateTransfers ? "Rent split by days" : "New rent from the next invoice"], ["Leaving early in a paid month", s.creditUnusedDays ? "Unused days are credited" : "No credit"], ["Short notice", s.chargeShortNotice ? `Charged, up to ${s.noticeDays} days` : "Not charged"],
      ["Late fee", s.lateFeeMode === "None" ? "None" : `${s.lateFeeMode === "Percent" ? `${s.lateFeeAmount}%` : inr(s.lateFeeAmount)}${s.lateFeeMode === "Daily" ? " a day" : ""}, after ${plural(s.lateFeeGraceDays, "day")}${s.lateFeeCap ? `, up to ${inr(s.lateFeeCap)}` : ""}`], ["Expense approval", s.expenseApprovalOver ? `Above ${inr(s.expenseApprovalOver)}` : "Not needed"]]} /></Card>)}
    {editing && <EditRules s={editing} close={() => setEditing(undefined)} done={changed} />}</> : <EmptyState icon="building" title="No properties yet" />; }}</Remote>;
}

function EditRules({ s, close, done }: { s: Settings; close: () => void; done: () => void }) {
  const [cycle, setCycle] = useState(s.billingCycle);
  const [fee, setFee] = useState(s.lateFeeMode);
  const toast = useToast();
  return <Dialog id="editor" title={`Billing rules for ${s.name}`} onClose={close} wide><p>Changes apply from the next invoice. Issued invoices stay as they are.</p><Form submit="Save" onCancel={close} onSubmit={async (v) => {
    await send("PUT", `billing/settings/${s.id}`, { billingCycle: cycle, rentDueDay: Number(v.rentDueDay || 0) || null, paymentDueDays: Number(v.paymentDueDays), prorateFirstMonth: !!v.prorateFirstMonth, prorateTransfers: !!v.prorateTransfers, creditUnusedDays: !!v.creditUnusedDays, chargeShortNotice: !!v.chargeShortNotice, lateFeeMode: fee, lateFeeAmount: Number(v.lateFeeAmount || 0), lateFeeGraceDays: Number(v.lateFeeGraceDays || 0), lateFeeCap: Number(v.lateFeeCap || 0), expenseApprovalOver: Number(v.expenseApprovalOver || 0) });
    toast("Billing rules saved"); done(); close();
  }}>
    <SelectField label="Billing month" name="billingCycle" value={cycle} onChange={(e) => setCycle(e.target.value)} options={[{ value: "Calendar", label: "Calendar month" }, { value: "Joining", label: "From each joining date" }]} />
    {cycle === "Calendar" && <TextField label="Due on day" name="rentDueDay" type="number" min={0} max={28} defaultValue={s.rentDueDay ?? ""} hint="Empty counts days from the start instead" optional />}
    <TextField label="Days to pay" name="paymentDueDays" type="number" min={0} max={60} defaultValue={s.paymentDueDays} hint="From the start of the period, when no day is set" />
    <CheckField label="Charge only the days stayed in the first month" name="prorateFirstMonth" value="yes" defaultChecked={s.prorateFirstMonth} /><CheckField label="Split rent by days after a room change" name="prorateTransfers" value="yes" defaultChecked={s.prorateTransfers} />
    <CheckField label="Credit unused days at checkout" name="creditUnusedDays" value="yes" defaultChecked={s.creditUnusedDays} /><CheckField label="Charge for short notice at checkout" name="chargeShortNotice" value="yes" defaultChecked={s.chargeShortNotice} />
    <SelectField label="Late fee" name="lateFeeMode" value={fee} onChange={(e) => setFee(e.target.value)} options={Object.entries(fees).map(([value, label]) => ({ value, label }))} hint={fee === "None" ? undefined : "Switch on Late fees under Automations to charge it every day."} />
    {fee !== "None" && <><TextField label={fee === "Percent" ? "Percentage" : "Amount (₹)"} name="lateFeeAmount" type="number" min={0.01} max={fee === "Percent" ? 100 : undefined} step="0.01" defaultValue={s.lateFeeAmount || ""} /><TextField label="Days after the due date" name="lateFeeGraceDays" type="number" min={0} max={60} defaultValue={s.lateFeeGraceDays} /><TextField label="Most for one invoice (₹)" name="lateFeeCap" type="number" min={0} step="0.01" defaultValue={s.lateFeeCap || ""} hint="Empty means no limit" optional /></>}
    <TextField label="Owner approves expenses above (₹)" name="expenseApprovalOver" type="number" min={0} step="0.01" defaultValue={s.expenseApprovalOver || ""} hint="Empty means approval is not needed" optional />
  </Form></Dialog>;
}
