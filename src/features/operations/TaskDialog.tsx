import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, moment, title } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, Details, Dialog, Form, Notice, Remote, SelectField, TextAreaField, TextField, useToast } from "../../ui";
import { hours, lines, personLabel, Priority, usePeople, WorkCosts } from "./common";
import { LaundryBox } from "./LaundryBox";
import { Photos, type Photo } from "./MaintenancePage";

type Task = {
  id: number; module: string; status: string; propertyId: number | null; property: string | null; resident: string | null; room: string | null; data: Record<string, string>; recordDate: string; dueAt: string; priority: string; assigneeUserId: number | null; assigneeName: string;
  area: string; checklist: { text: string; done: boolean }[]; requiresPhoto: boolean; requiresApproval: boolean; estimatedCost: number; startedAt: string | null; completedAt: string | null; approvedAt: string | null; rating: number | null; feedback: string;
  asset: { id: number; code: string; name: string } | null; schedule: { id: number; title: string; frequency: string; nextOn: string; professionalOnly: boolean } | null; vendor: string | null; events: { id: number; kind: string; fromStatus: string; toStatus: string; note: string; createdAt: string; author: string }[];
  files: Photo[]; allowedStatuses: string[]; manager: boolean; supervisor: boolean;
};
export const STATUS: Record<string, string> = { Collected: "Picked up" };
const STEP: Record<string, string> = { "In progress": "Start", Completed: "Finish", Accepted: "Accept", Collected: "Mark as picked up", Washing: "Mark as washing", Ready: "Mark as ready", Delivered: "Mark as delivered", Cancelled: "Cancel" };
const openStatus = (s: string) => !["Completed", "Cancelled", "Archived", "Delivered"].includes(s);
const local = (iso: string) => new Date(iso).toLocaleString("sv-SE", { timeZone: "Asia/Kolkata" });

// One piece of work: who does it, the steps, the proof, and what happened to it.
export default function TaskDialog({ id, close }: { id: number; close: () => void }) {
  const task = useResource<Task>(`work/${id}`);
  const { changed } = useWorkspace();
  const toast = useToast();
  const [step, setStep] = useState<"plan" | "assign" | "status">();
  const update = (message?: string) => { setStep(undefined); task.reload(); changed(); if (message) toast(message); };
  return <Dialog id="editor" wide title={task.data?.data.subject ?? "Task"} eyebrow={task.data && [task.data.property, task.data.room && `room ${task.data.room}`].filter(Boolean).join(", ")} onClose={close}><Remote resource={task}>{(t) => {
    const open = openStatus(t.status), late = open && t.status !== "Awaiting approval" && new Date(t.dueAt) < new Date(), left = t.checklist.filter((c) => !c.done).length;
    const move = async (status: string, note?: string) => { const r = await send<{ status: string }>("PATCH", `records/${t.module}/${id}`, { status, note: note || undefined }); update(r?.status === "Awaiting approval" ? "Finished. A manager will approve it." : "Task updated"); };
    return <>
      {t.schedule?.professionalOnly && <Notice>This is a reminder for an inspection by a licensed professional. Finish it only when they have done it, and keep their certificate with the photos.</Notice>}
      <Details items={[["Status", <Badge key="s">{STATUS[t.status] ?? t.status}</Badge>], ["Priority", <Priority key="p">{t.priority}</Priority>], [t.completedAt ? "Finished" : "Due", <span key="d" className={late ? "late" : undefined}>{moment(t.completedAt ?? t.dueAt)}{late ? " · late" : ""}</span>], ["Assigned to", t.assigneeName || "Nobody yet"], ["Resident", t.resident], ["Asset", t.asset && `${t.asset.code} ${t.asset.name}`], ["Vendor", t.vendor], ["Repeats", t.schedule && `${t.schedule.frequency}, next ${day(t.schedule.nextOn)}`]]} />
      {t.data.details && <p className="prose">{t.data.details}</p>}
      {t.rating && <p className="prose"><strong>Resident's rating:</strong> {t.rating} of 5{t.feedback && `. ${t.feedback}`}</p>}
      {open && !step && <div className="actions">{t.allowedStatuses.filter((s) => s !== "Cancelled").map((s, i) => <Act key={s} first={i === 0} onClick={() => move(s)}>{t.status === "Awaiting approval" ? (s === "Completed" ? "Approve" : "Send back") : STEP[s] ?? s}</Act>)}
        {t.supervisor && t.status !== "Awaiting approval" && <><Button onClick={() => setStep("assign")}>{t.assigneeName ? "Reassign" : "Assign"}</Button>{t.module !== "laundry" && <Button onClick={() => setStep("plan")}>Change plan</Button>}</>}{t.allowedStatuses.includes("Cancelled") && <Button onClick={() => setStep("status")}>Cancel task</Button>}</div>}
      {step === "assign" && <AssignForm ids={[id]} propertyId={t.propertyId} module={t.module} current={t.assigneeUserId} close={() => setStep(undefined)} done={update} />}
      {step === "plan" && <Plan t={t} close={() => setStep(undefined)} done={() => update("Plan saved")} />}
      {step === "status" && <Form submit="Cancel task" danger cancel="Back" onCancel={() => setStep(undefined)} onSubmit={(v) => move("Cancelled", v.note)}><TextAreaField label="Why it is not needed" name="note" maxLength={500} /></Form>}
      {t.checklist.length > 0 && <Card title={`Checklist, ${t.checklist.length - left} of ${t.checklist.length} done`} level={3}><div className="checks">{t.checklist.map((c, n) => <Tick key={n + String(c.done)} text={c.text} done={c.done} disabled={!open || t.status === "Awaiting approval"} save={(done) => send("POST", `work/${id}/check`, { index: n, done }).then(task.reload)} />)}</div></Card>}
      {t.module === "laundry" ? <LaundryBox key={t.status} id={id} done={update} /> : <>
        <h3>Photos{t.requiresPhoto && <span className="optional"> (one of the finished work is needed)</span>}</h3><Photos base={`work/${id}/photos`} photos={t.files} upload={open} stages done={task.reload} />
        <WorkCosts id={id} propertyId={t.propertyId} open={t.status !== "Cancelled"} /></>}
      <h3>History</h3><ol className="timeline">{t.events.map((e) => <li key={e.id}><strong>{e.kind === "Status" ? `${STATUS[e.toStatus] ?? e.toStatus}` : e.kind}</strong>{e.note && <span>{e.note}</span>}<small>{moment(e.createdAt)} · {e.author}</small></li>)}</ol>
    </>;
  }}</Remote></Dialog>;
}

// The tick shows at once, and goes back if it could not be saved.
function Tick({ text, done, disabled, save }: { text: string; done: boolean; disabled: boolean; save: (done: boolean) => Promise<unknown> }) {
  const [on, setOn] = useState(done);
  const toast = useToast();
  return <CheckField label={text} checked={on} disabled={disabled} onChange={(e) => { const next = e.target.checked; setOn(next); save(next).catch((x: Error) => { setOn(!next); toast(x.message); }); }} />;
}

// A single step. It shows what the server answered when the step is not possible yet.
function Act({ children, first, onClick }: { children: string; first: boolean; onClick: () => Promise<unknown> }) {
  return <Form className="bare" submit={children} plain={!first} onSubmit={onClick} />;
}

export function AssignForm({ ids, propertyId, module, current, close, done }: { ids: number[]; propertyId?: number | null; module: string; current?: number | null; close: () => void; done: (message: string) => void }) {
  const people = usePeople(propertyId, module);
  return <Form submit="Assign" cancel="Back" onCancel={close} onSubmit={async (v) => { await send("POST", "work/assign", { ids, userId: v.userId ? Number(v.userId) : null }); done(v.userId ? "Assigned" : "Given back"); }}>
    <SelectField label="Assign to" name="userId" placeholder="Nobody" optional defaultValue={current ?? ""} key={people.length} options={people.map((p) => ({ value: p.id, label: personLabel(p) }))} hint={people.length ? undefined : "No staff at this property do this work."} wide /></Form>;
}

function Plan({ t, close, done }: { t: Task; close: () => void; done: () => void }) {
  const at = local(t.dueAt);
  return <Form submit="Save plan" cancel="Back" onCancel={close} onSubmit={async (v) => { await send("PUT", `work/${t.id}/plan`, { priority: v.priority, dueOn: v.dueOn, dueHour: Number(v.dueHour), checklist: lines(v.checklist), requiresPhoto: !!v.photo, requiresApproval: !!v.approval, estimatedCost: Number(v.estimatedCost || 0) }); done(); }}><PlanFields priority={t.priority} dueOn={at.slice(0, 10)} dueHour={Number(at.slice(11, 13))} checklist={t.checklist.map((c) => c.text)} photo={t.requiresPhoto} approval={t.requiresApproval} cost={t.estimatedCost} /></Form>;
}
export function PlanFields({ priority = "Medium", dueOn, dueHour = 18, checklist = [], photo, approval, cost }: { priority?: string; dueOn: string; dueHour?: number; checklist?: string[]; photo?: boolean; approval?: boolean; cost?: number }) {
  return <><SelectField label="Priority" name="priority" options={["Emergency", "High", "Medium", "Low"]} defaultValue={priority} /><TextField label="Due on" name="dueOn" type="date" defaultValue={dueOn} /><SelectField label="Due by" name="dueHour" options={hours} defaultValue={dueHour} /><TextField label="Expected cost (₹)" name="estimatedCost" type="number" min={0} step="0.01" defaultValue={cost || ""} optional />
    <TextAreaField label="Checklist" name="checklist" defaultValue={checklist.join("\n")} hint="One step on each line." optional /><div className="wide stack"><CheckField label="Needs a photo of the finished work" name="photo" value="yes" defaultChecked={photo} /><CheckField label="A manager approves it when it is finished" name="approval" value="yes" defaultChecked={approval} /></div></>;
}
export const kindName = (module: string) => ({ complaints: "Maintenance", servicing: "Servicing", housekeeping: "Housekeeping", laundry: "Laundry", tasks: "Task" })[module] ?? title(module);
