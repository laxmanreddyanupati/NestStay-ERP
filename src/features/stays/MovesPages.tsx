import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send, type Paged } from "../../lib/api";
import { day, inr, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Details, Dialog, Form, Notice, Remote, SelectField, TextAreaField, TextField, useToast } from "../../ui";
import RecordsPage, { type RecordRow } from "../operations/RecordsPage";
import { BedPicker, Timeline, type Event } from "./common";

type Person = { id: number; name: string; property: string; room: string; bed: number };
function PersonPicker({ onChange }: { onChange?: (id: number) => void }) {
  const people = useResource<Person[]>("residents/lookup");
  return <SelectField label="Resident" name="residentId" placeholder={people.loading ? "Loading…" : "Select…"} defaultValue="" onChange={(e) => onChange?.(Number(e.target.value))} options={(people.data ?? []).map((p) => ({ value: p.id, label: `${p.name} · ${p.property} / ${p.room} / ${p.bed}` }))} hint={people.error || undefined} wide />;
}

// ---- Transfers ----

type Preview = { currentRent: number; newRent: number; monthlyDifference: number; thisMonthDifference: number; depositHeld: number; depositExpected: number; depositDifference: number; available: boolean; effectiveOn: string };
const change = (n: number) => (n === 0 ? "No change" : `${inr(Math.abs(n))} ${n > 0 ? "more" : "less"}`);
function MoveCost({ residentId, roomId, bed, on, rent }: { residentId: number; roomId: number; bed: number; on: string; rent?: string }) {
  const p = useResource<Preview>(residentId && roomId && bed && on ? "transfers/preview" + query({ residentId, roomId, bed, effectiveOn: on, rent }) : null);
  if (!residentId || !roomId || !bed) return null;
  return <div className="wide"><Remote resource={p} rows={1}>{(x) => <>
    {!x.available && <Alert>That bed is no longer free.</Alert>}
    <Details items={[["Rent now", inr(x.currentRent)], ["New rent", inr(x.newRent)], ["Each month", change(x.monthlyDifference)], ["Rest of this month", change(x.thisMonthDifference)], ["Deposit held", inr(x.depositHeld)], ["Deposit to settle", x.depositDifference === 0 ? "Nothing" : `${inr(Math.abs(x.depositDifference))} to ${x.depositDifference > 0 ? "collect" : "return"}`]]} />
    <p className="quiet">The new rent applies from the next invoice. Invoices and payments already recorded do not change. Collect any extra deposit from Residents.</p>
  </>}</Remote></div>;
}

export function PlanTransfer({ residentId, name, close }: { residentId?: number; name?: string; close: () => void }) {
  const { changed } = useWorkspace();
  const toast = useToast();
  const [person, setPerson] = useState(residentId ?? 0);
  const [place, setPlace] = useState({ room: 0, bed: 0 });
  const [on, setOn] = useState(today());
  return <Dialog id="editor" title={name ? `Plan a move for ${name}` : "Plan a transfer"} onClose={close} wide>
    <Form submit={on > today() ? "Schedule move" : "Move now"} onCancel={close} onSubmit={async (v) => {
      const result = await send<{ status: string }>("POST", "transfers", { residentId: person, roomId: Number(v.roomId), bed: Number(v.bed), effectiveOn: v.effectiveOn, rent: v.rent ? Number(v.rent) : null, reason: v.reason });
      toast(result.status === "Scheduled" ? "Move scheduled. The new bed is held." : "Resident moved"); changed(); close();
    }}>
      {!residentId && <PersonPicker onChange={setPerson} />}
      <BedPicker onPick={(room, bed) => setPlace({ room, bed })} />
      <TextField label="Move on" name="effectiveOn" type="date" min={today()} value={on} onChange={(e) => setOn(e.target.value)} />
      <MoveCost residentId={person} roomId={place.room} bed={place.bed} on={on} />
      <TextAreaField label="Reason" name="reason" maxLength={500} />
    </Form>
  </Dialog>;
}

type Transfer = { id: number; status: string; residentId: number; resident: string; from: string; fromBed: number; to: string; toRoomId: number; toBed: number; reason: string; effectiveOn: string | null; oldRent: number | null; newRent: number | null; depositDifference: number | null };
export function TransfersPage() {
  const [planning, setPlanning] = useState(false);
  return <RecordsPage page="Transfers" header={<Button variant="primary" icon="plus" onClick={() => setPlanning(true)}>Plan a transfer</Button>} details={(row, close) => <TransferDialog row={row} close={close} />} extra={planning && <PlanTransfer close={() => setPlanning(false)} />} />;
}

function TransferDialog({ row, close }: { row: RecordRow; close: () => void }) {
  const { changed } = useWorkspace();
  const toast = useToast();
  const list = useResource<Paged<Transfer>>("transfers" + query({ residentId: row.residentId, page: 1, pageSize: 100 }));
  const events = useResource<Event[]>(`transfers/${row.id}/events`);
  const [on, setOn] = useState(today());
  const [ending, setEnding] = useState<"reject" | "cancel">();
  const [error, setError] = useState("");
  const act = async (path: string, body: unknown, message: string) => { await send("POST", `transfers/${row.id}/${path}`, body); toast(message); changed(); close(); };
  return <Dialog id="editor" title={row.resident ?? "Transfer"} eyebrow="Transfer request" onClose={close} wide><Remote resource={list}>{(page) => {
    const t = page.items.find((x) => x.id === row.id);
    if (!t) return <p>This transfer is no longer in the list.</p>;
    return <>
      <Details items={[["Status", <Badge key="s">{t.status}</Badge>], ["From", `${t.from}, bed ${t.fromBed}`], ["To", `${t.to}, bed ${t.toBed}`], ["Date", day(t.effectiveOn)], ["Reason", t.reason], ...(t.newRent !== null ? [["Rent", `${inr(t.oldRent)} to ${inr(t.newRent)}`], ["Deposit to settle", t.depositDifference ? inr(t.depositDifference) : "Nothing"]] as [string, string][] : [])]} />
      {error && <Alert>{error}</Alert>}
      {t.status === "Requested" && !ending && <Card title="Approve" level={3}><Form submit={on > today() ? "Approve and schedule" : "Approve and move now"} footer={<Button onClick={() => setEnding("reject")}>Reject</Button>} onSubmit={(v) => act("approve", { effectiveOn: v.effectiveOn, rent: v.rent ? Number(v.rent) : null }, on > today() ? "Approved. The new bed is held until the move." : "Approved. The resident has been moved.")}>
        <TextField label="Move on" name="effectiveOn" type="date" min={today()} value={on} onChange={(e) => setOn(e.target.value)} /><TextField label="New rent" name="rent" type="number" min={0} step="0.01" hint="Blank uses the bed's rate" optional /><MoveCost residentId={t.residentId} roomId={t.toRoomId} bed={t.toBed} on={on} />
      </Form></Card>}
      {t.status === "Scheduled" && !ending && <div className="actions"><Button variant="primary" onClick={() => void act("complete", {}, "Resident moved").catch((e) => setError(e.message))}>Move now</Button><Button onClick={() => setEnding("cancel")}>Cancel move</Button></div>}
      {ending && <Card title={ending === "reject" ? "Reject this request" : "Cancel this move"} level={3}><Form submit={ending === "reject" ? "Reject" : "Cancel move"} danger onCancel={() => setEnding(undefined)} cancel="Back" onSubmit={(v) => act(ending, { reason: v.reason }, ending === "reject" ? "Request rejected" : "Move cancelled. The bed is free again.")}><TextAreaField label="Reason" name="reason" maxLength={500} optional={ending === "cancel"} /></Form></Card>}
      <Card title="History" level={3}><Remote resource={events} rows={1}>{(e) => <Timeline events={e} />}</Remote></Card>
    </>;
  }}</Remote></Dialog>;
}

// ---- Notices ----

export function MoveOutDialog({ close, residentId, name }: { close: () => void; residentId?: number; name?: string }) {
  const { changed } = useWorkspace();
  const toast = useToast();
  return <Dialog id="editor" title={name ? `Record notice from ${name}` : "Record notice"} onClose={close}><Form submit="Save notice" onCancel={close} onSubmit={async (v) => { await send("POST", "move-outs", { residentId: residentId ?? Number(v.residentId), date: v.date, reason: v.reason }); toast("Notice recorded. Approve it to confirm the date."); changed(); close(); }}>
    {!residentId && <PersonPicker />}<TextField label="Checkout date" name="date" type="date" min={today()} /><TextAreaField label="Reason" name="reason" maxLength={500} />
  </Form></Dialog>;
}

type Detail = { id: number; status: string; resident: string; room: string; bed: number; givenOn: string; checkout: string; noticeDays: number; earliest: string; shortNotice: boolean; reason: string; events: Event[] };
export function MoveOutsPage() {
  return <RecordsPage page="Move-outs" details={(row, close) => <NoticeDialog id={row.id} residentId={row.residentId} close={close} />} />;
}

function NoticeDialog({ id, residentId, close }: { id: number; residentId: number | null; close: () => void }) {
  const { changed, management, go } = useWorkspace();
  const toast = useToast();
  const notice = useResource<Detail>(`move-outs/${id}`);
  const [step, setStep] = useState<"reject" | "extend" | "cancel">();
  const act = async (path: string, body: unknown, message: string) => { await send("POST", `move-outs/${id}/${path}`, body); setStep(undefined); toast(message); notice.reload(); changed(); };
  return <Dialog id="editor" title={notice.data?.resident ?? "Move-out notice"} eyebrow="Move-out notice" onClose={close} wide><Remote resource={notice}>{(n) => <>
    <Details items={[["Status", <Badge key="s">{n.status}</Badge>], ["Room", `${n.room}, bed ${n.bed}`], ["Notice given", day(n.givenOn)], ["Checkout", day(n.checkout)], ["Notice period", `${n.noticeDays} days`], ["Full notice ends", day(n.earliest)], ["Reason", n.reason]]} />
    {n.shortNotice && ["Requested", "Approved"].includes(n.status) && <Notice>This is shorter than the property's notice period. You can still approve it, or agree a later date.</Notice>}
    {management && !step && n.status === "Requested" && <Card title="Approve" level={3}><Form submit="Approve" footer={<><Button onClick={() => setStep("reject")}>Reject</Button><Button onClick={() => setStep("cancel")}>Cancel notice</Button></>} onSubmit={(v) => act("approve", { date: v.date, note: v.note }, "Approved. The bed is in the vacancy forecast.")}><TextField label="Agreed checkout date" name="date" type="date" min={today()} defaultValue={n.checkout} /><TextField label="Note" name="note" maxLength={400} optional /></Form></Card>}
    {management && !step && n.status === "Approved" && <div className="actions">{residentId && <Button variant="primary" onClick={() => go("Settlements", { add: true, id: residentId })}>Prepare final settlement</Button>}<Button onClick={() => setStep("extend")}>Change date</Button><Button onClick={() => setStep("cancel")}>Cancel notice</Button></div>}
    {step && <Card title={step === "extend" ? "Change the checkout date" : step === "reject" ? "Reject this notice" : "Cancel this notice"} level={3}><Form submit={step === "extend" ? "Save new date" : step === "reject" ? "Reject" : "Confirm cancellation"} danger={step !== "extend"} cancel="Back" onCancel={() => setStep(undefined)} onSubmit={(v) => act(step, { date: v.date || null, note: v.note }, step === "extend" ? "Checkout date changed" : step === "reject" ? "Notice rejected" : "Notice cancelled. The resident is staying.")}>
      {step === "extend" && <TextField label="New checkout date" name="date" type="date" min={today()} defaultValue={n.checkout} />}<TextAreaField label="Note" name="note" maxLength={400} optional={step !== "reject"} /></Form></Card>}
    <Card title="History" level={3}><Timeline events={n.events} /></Card>
  </>}</Remote></Dialog>;
}
