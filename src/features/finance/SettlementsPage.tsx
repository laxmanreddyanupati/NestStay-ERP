import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, inr, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Details, Dialog, Form, IconButton, Notice, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import { AccountField, METHODS, SettlementLines, Status, useSave, type Lines } from "./common";

type Charge = { description: string; amount: number | string };
type Input = { residentId: number; checkoutOn: string; damages?: Charge[] | null; charges?: Charge[] | null; noticeCharge?: number | null; allowOutstanding?: boolean; note?: string | null };
type Figures = { lines: Lines; charges: number; credits: number; depositHeld: number; usedForDues: number; usedForDamage: number; depositBack: number; advanceBack: number; payable: number; refundable: number; warnings: string[] };
type Settlement = { id: number; residentId: number; resident: string; property: string; room: string; bed: number | null; checkoutOn: string; status: string; input: Input; figures: Figures | null; lines: Lines; charges: number; credits: number; depositHeld: number; payable: number; refundable: number; changed: boolean; approvedBy: string | null; completedAt: string | null; refunds: { id: number; source: string; amount: number; status: string; paidOn: string | null }[] };
type SettlementRow = Row & { resident: string; property: string; room: string; checkoutOn: string; status: string; payable: number; refundable: number };
type Refund = Row & { residentId: number; resident: string; property: string; source: string; amount: number; status: string; reason: string; method: string; paidOn: string | null; createdAt: string; online: boolean; note: string; requestedBy: string | null };
const TABS = ["Settlements", "Refunds"] as const;

export default function SettlementsPage() {
  const { entry, propertyId, revision } = useWorkspace();
  const [tab, setTab] = useState<(typeof TABS)[number]>(entry.status === "Refunds" ? "Refunds" : "Settlements");
  const [editing, setEditing] = useState<Partial<Input> | undefined>(entry.add ? { residentId: entry.id } : undefined);
  const [open, setOpen] = useState<number>();
  const [save, error] = useSave();
  return <>
    <PageHeader title="Settlements and refunds" sub="Work out the final account, have the owner approve it, then free the bed."><Button variant="primary" icon="plus" onClick={() => setEditing({})}>Prepare a settlement</Button></PageHeader>
    <Tabs label="Settlement sections" options={TABS} value={tab} onChange={setTab} />{error}
    {tab === "Settlements" ? <DataTable<SettlementRow> path="settlements" label="Settlements" icon="exit" exportName="Settlements" search="Search residents" revision={revision} params={{ propertyId }} filters={[{ key: "status", label: "Filter status", options: [{ value: "Draft", label: "Waiting for approval" }, "Approved", "Completed", "Cancelled"] }]} empty={{ title: "No settlements yet" }}
      columns={[{ key: "resident", label: "Resident" }, { key: "property", label: "Property" }, { key: "room", label: "Room" }, { key: "checkoutOn", label: "Checkout", render: (r) => day(r.checkoutOn) }, { key: "payable", label: "Resident pays", numeric: true, render: (r) => inr(r.payable) }, { key: "refundable", label: "To return", numeric: true, render: (r) => inr(r.refundable) }, { key: "status", label: "Status", render: (r) => r.status === "Draft" ? <Badge tone="warn">Waiting for approval</Badge> : <Status>{r.status}</Status> }]}
      actions={(r) => <><Button variant="link" onClick={() => setOpen(r.id)}>Open</Button>{r.status !== "Cancelled" && <Button variant="link" onClick={() => save(`settlements/${r.id}/pdf`, `settlement-${r.id}.pdf`)}>Statement PDF</Button>}</>} /> : <Refunds />}
    {editing && <SettlementEditor start={editing} close={() => setEditing(undefined)} done={(id) => { setEditing(undefined); setOpen(id); }} />}
    {open !== undefined && !editing && <SettlementDialog id={open} close={() => setOpen(undefined)} edit={(input) => setEditing(input)} />}
  </>;
}

function Result({ f }: { f: Figures }) {
  return <><Stats label="Result"><Stat label="Charges" value={inr(f.charges)} /><Stat label="Paid and credited" value={inr(f.credits)} /><Stat label="Deposit held" value={inr(f.depositHeld)} />{f.payable > 0 ? <Stat label="Resident pays" value={inr(f.payable)} tone="warn" /> : <Stat label="To return" value={inr(f.refundable)} />}</Stats>{f.warnings.map((w) => <Alert key={w}>{w}</Alert>)}<SettlementLines lines={f.lines} /></>;
}

function Charges({ label, rows, onChange }: { label: string; rows: Charge[]; onChange: (rows: Charge[]) => void }) {
  const set = (n: number, part: Partial<Charge>) => onChange(rows.map((r, i) => (i === n ? { ...r, ...part } : r)));
  return <fieldset className="wide checks"><legend>{label}</legend>{rows.map((r, n) => <div className="charge-row" key={n}><input aria-label={`${label} ${n + 1}, description`} placeholder="Description" maxLength={120} required value={r.description} onChange={(e) => set(n, { description: e.target.value })} /><input aria-label={`${label} ${n + 1}, amount`} placeholder="Amount" type="number" min={0.01} step="0.01" required value={r.amount} onChange={(e) => set(n, { amount: e.target.value })} /><IconButton icon="close" label={`Remove ${label.toLowerCase()} ${n + 1}`} onClick={() => onChange(rows.filter((_, i) => i !== n))} /></div>)}
    <div><Button icon="plus" onClick={() => onChange([...rows, { description: "", amount: "" }])}>Add {label.toLowerCase()}</Button></div></fieldset>;
}

function SettlementEditor({ start, close, done }: { start: Partial<Input>; close: () => void; done: (id: number) => void }) {
  const { changed } = useWorkspace();
  const toast = useToast();
  const [person, setPerson] = useState(start.residentId ?? 0);
  const [damages, setDamages] = useState<Charge[]>(start.damages ?? []);
  const [charges, setCharges] = useState<Charge[]>(start.charges ?? []);
  const [checked, setChecked] = useState<{ input: Input; figures: Figures }>();
  const numbers = (rows: Charge[]) => rows.map((r) => ({ description: r.description.trim(), amount: Number(r.amount) }));
  // Any change to the form makes the figures below out of date, so they are cleared.
  const stale = () => checked && setChecked(undefined);
  return <Dialog id="editor" title="Final settlement" onClose={close} wide><p>Rent, unused days, short notice, electricity, dues, advance and deposit are worked out for you. Nothing is posted until the checkout is completed.</p>
    <div onChange={stale}><Form submit="Work out the settlement" onCancel={close} onSubmit={async (v) => {
      const input: Input = { residentId: person, checkoutOn: v.checkoutOn, damages: numbers(damages), charges: numbers(charges), noticeCharge: v.noticeCharge === "" ? null : Number(v.noticeCharge), allowOutstanding: !!v.allowOutstanding, note: v.note || null };
      setChecked({ input, figures: await send<Figures>("POST", "settlements/preview", input) });
    }}>
      <AccountField value={person} onChange={(id) => { setPerson(id); stale(); }} /><TextField label="Checkout date" name="checkoutOn" type="date" defaultValue={start.checkoutOn ?? today()} /><TextField label="Notice charge (₹)" name="noticeCharge" type="number" min={0} step="0.01" defaultValue={start.noticeCharge ?? ""} hint="Empty uses the property's rule" optional />
      <Charges label="Damage" rows={damages} onChange={(r) => { setDamages(r); stale(); }} /><Charges label="Other charge" rows={charges} onChange={(r) => { setCharges(r); stale(); }} />
      <CheckField label="Let them leave with dues unpaid" name="allowOutstanding" value="yes" defaultChecked={start.allowOutstanding} hint="Only when the deposit does not cover everything." /><TextField label="Note" name="note" maxLength={500} defaultValue={start.note ?? ""} optional wide />
    </Form></div>
    {checked && <><Result f={checked.figures} /><Form submit="Send for approval" onSubmit={async () => { const saved = await send<Settlement>("POST", "settlements", checked.input); toast("Settlement saved. The owner can approve it now."); changed(); done(saved.id); }} /></>}
  </Dialog>;
}

function SettlementDialog({ id, close, edit }: { id: number; close: () => void; edit: (input: Input) => void }) {
  const { owner, management, changed, go } = useWorkspace();
  const settlement = useResource<Settlement>(`settlements/${id}`);
  const [cancelling, setCancelling] = useState(false);
  const [save, error] = useSave();
  const toast = useToast();
  const act = async (path: string, body: unknown, message: string) => { try { await send("POST", `settlements/${id}/${path}`, body); toast(message); changed(); } finally { settlement.reload(); } };
  return <Dialog id="editor" title={settlement.data?.resident ?? "Settlement"} eyebrow="Final settlement" onClose={close} wide><Remote resource={settlement}>{(s) => { const f = s.figures; return <>
    <Details items={[["Status", s.status === "Draft" ? <Badge key="s" tone="warn">Waiting for approval</Badge> : <Status key="s">{s.status}</Status>], ["Room", `${s.property}, ${s.room}${s.bed ? ` / ${s.bed}` : ""}`], ["Checkout", day(s.checkoutOn)], ["Approved by", s.approvedBy]]} />{error}
    {s.changed && <Notice>Something was billed or paid since these figures were saved. The owner approves the new figures below.</Notice>}
    {f ? <Result f={f} /> : <><Stats label="Result"><Stat label="Charges" value={inr(s.charges)} /><Stat label="Deposit held" value={inr(s.depositHeld)} /><Stat label={s.payable > 0 ? "Resident paid" : "To return"} value={inr(s.payable > 0 ? s.payable : s.refundable)} /></Stats><SettlementLines lines={s.lines} /></>}
    {s.refunds.length > 0 && <Card title="Refunds" level={3} action={<Button onClick={() => go("Settlements", { status: "Refunds" })}>Open refunds</Button>}><ul className="queue">{s.refunds.map((r) => <li key={r.id}><div><strong>{inr(r.amount)} from the {r.source.toLowerCase()}</strong>{r.paidOn && <small>Paid {day(r.paidOn)}</small>}</div><Status>{r.status}</Status></li>)}</ul></Card>}
    {f && owner && (s.status === "Draft" || s.changed) && !cancelling && <Form submit="Approve settlement" onSubmit={() => act("approve", { payable: f.payable, refundable: f.refundable }, "Approved. Complete it when the resident leaves.")} />}
    {f && management && s.status === "Approved" && !s.changed && !cancelling && <Card title="Complete the checkout" level={3}>{s.checkoutOn > today() ? <p>You can complete this on {day(s.checkoutOn)}.</p> : <><p className="quiet">This posts every entry and frees the bed. It cannot be undone.</p><Form submit="Complete checkout" danger onSubmit={(v) => act("complete", f.payable > 0 && v.method ? { payment: { amount: f.payable, method: v.method, receivedOn: v.receivedOn, reference: v.reference } } : {}, "Checked out. The bed is free.")}>
      {f.payable > 0 && <><SelectField label={`${inr(f.payable)} received by`} name="method" options={METHODS} placeholder={s.input.allowOutstanding ? "Not paid" : "Select…"} optional={s.input.allowOutstanding} defaultValue="" /><TextField label="Received on" name="receivedOn" type="date" max={today()} defaultValue={today()} /><TextField label="Reference" name="reference" maxLength={200} optional /></>}</Form></>}</Card>}
    <div className="actions">{s.status !== "Cancelled" && <Button onClick={() => save(`settlements/${id}/pdf`, `settlement-${id}.pdf`)}>Statement PDF</Button>}{["Draft", "Approved"].includes(s.status) && !cancelling && <><Button onClick={() => edit({ ...s.input, residentId: s.residentId })}>Change</Button><Button onClick={() => setCancelling(true)}>Cancel settlement</Button></>}</div>
    {cancelling && <Card title="Cancel this settlement" level={3}><Form submit="Confirm cancellation" danger cancel="Back" onCancel={() => setCancelling(false)} onSubmit={async (v) => { await act("cancel", { reason: v.reason }, "Settlement cancelled. The resident is still staying."); setCancelling(false); }}><TextAreaField label="Reason" name="reason" maxLength={250} /></Form></Card>}
  </>; }}</Remote></Dialog>;
}

function Refunds() {
  const { owner, propertyId, revision, changed } = useWorkspace();
  const [task, setTask] = useState<{ kind: "Approve" | "Reject" | "Record payment" | "Cancel" | "Send online"; row: Refund }>();
  const toast = useToast();
  const close = () => setTask(undefined);
  const act = async (path: string, body: unknown, message: string) => { await send("POST", path, body); toast(message); changed(); close(); };
  return <><DataTable<Refund> path="refunds" label="Refunds" icon="wallet" exportName="Refunds" search="Search residents" revision={revision} params={{ propertyId }} dates filters={[{ key: "status", label: "Filter status", options: [{ value: "Open", label: "Waiting" }, "Requested", "Approved", "Processing", "Paid", "Rejected", "Cancelled"], all: "All refunds" }]} empty={{ title: "No refunds yet" }}
    columns={[{ key: "id", label: "Refund", render: (r) => `#${r.id}` }, { key: "resident", label: "Resident" }, { key: "source", label: "From" }, { key: "reason", label: "Reason" }, { key: "amount", label: "Amount", numeric: true, render: (r) => inr(r.amount) }, { key: "createdAt", label: "Asked", render: (r) => day(r.createdAt) }, { key: "paidOn", label: "Paid", render: (r) => r.paidOn ? `${day(r.paidOn)}, ${r.method}` : "—" }, { key: "status", label: "Status", render: (r) => <><Status>{r.status}</Status>{r.note && <small>{r.note}</small>}</> }]}
    actions={(r) => <>{r.status === "Requested" && owner && <><Button variant="link" onClick={() => setTask({ kind: "Approve", row: r })}>Approve</Button><Button variant="link" onClick={() => setTask({ kind: "Reject", row: r })}>Reject</Button></>}{r.status === "Approved" && <>{r.online && owner && <Button variant="link" onClick={() => setTask({ kind: "Send online", row: r })}>Send online</Button>}<Button variant="link" onClick={() => setTask({ kind: "Record payment", row: r })}>Record payment</Button></>}{(r.status === "Requested" || (r.status === "Approved" && owner && !r.settlementId)) && <Button variant="link" onClick={() => setTask({ kind: "Cancel", row: r })}>Cancel</Button>}</>} />
    {task && <Dialog id="editor" title={`${task.kind === "Record payment" ? "Pay" : task.kind} refund #${task.row.id}`} eyebrow={task.row.resident} onClose={close}><p><strong>{inr(task.row.amount)}</strong> from the {task.row.source.toLowerCase()}. {task.row.reason}</p>
      {task.kind === "Record payment" ? <Form submit="Save" onCancel={close} onSubmit={(v) => act(`refunds/${task.row.id}/pay`, { method: v.method, paidOn: v.paidOn, reference: v.reference }, "Refund recorded as paid")}><SelectField label="Paid by" name="method" options={METHODS} placeholder="Select…" defaultValue="" /><TextField label="Paid on" name="paidOn" type="date" max={today()} defaultValue={today()} /><TextField label="Reference" name="reference" maxLength={200} optional /></Form>
        : task.kind === "Send online" ? <Form submit="Send refund" danger onCancel={close} onSubmit={() => act(`payment-gateway/refunds/${task.row.id}`, {}, "Refund sent to the payment provider")} />
        : <Form submit={task.kind === "Approve" ? "Approve refund" : task.kind === "Reject" ? "Reject refund" : "Cancel refund"} danger={task.kind !== "Approve"} cancel="Back" onCancel={close} onSubmit={(v) => act(`refunds/${task.row.id}/${task.kind.toLowerCase()}`, task.kind === "Reject" ? { reason: v.reason } : {}, task.kind === "Approve" ? "Refund approved. Record it once it is paid." : task.kind === "Reject" ? "Refund rejected" : "Refund cancelled")}>{task.kind === "Reject" && <TextAreaField label="Reason" name="reason" maxLength={250} />}</Form>}
    </Dialog>}</>;
}
