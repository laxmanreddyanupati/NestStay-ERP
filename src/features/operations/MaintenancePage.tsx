import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, query, send, type Paged } from "../../lib/api";
import { reducePhoto } from "../../lib/image";
import { day, moment } from "../../lib/format";
import { useReloadOn, usePrivateImage, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Details, Dialog, EmptyState, Form, Remote, SelectField, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import { Priority, WorkCosts } from "./common";
import { OrderForm } from "./VendorsPage";
import RecordsPage, { useWritable, type RecordRow, type Task } from "./RecordsPage";

export type Photo = { id: number; fileName: string; contentType: string; stage?: string };
type Ticket = {
  recordId: number; status: string; subject: string; priority: string; details: string; category?: string; assignee?: string; assigneeUserId?: number; assignedAt?: string; dueAt?: string; escalatedAt?: string; resolvedAt?: string;
  subcategory?: string; propertyId?: number; resident?: string; room?: string; bed?: number; asset?: { id: number; code: string; name: string }; closedAt?: string; rating?: number; feedback?: string;
  allowedStatuses: string[]; resolutionNote?: string; reopenedCount: number; createdAt: string; hasEmbeddedAttachment: boolean; photos: Photo[]; events: { id: number; kind: string; note: string; isInternal: boolean; createdAt: string; author: string }[];
};
const views = ["List", "Board"] as const;

export default function MaintenancePage() {
  const [view, setView] = useState<(typeof views)[number]>("List");
  return <RecordsPage page="Maintenance" statuses={["Unresolved", "Escalated"]} header={<Tabs label="View" options={views} value={view} onChange={setView} />} body={view === "Board" ? (open) => <Board open={open} /> : undefined}
    details={(row, close) => <TicketDialog id={row.id} close={close} />} />;
}

// Cards can be dragged to a later step. The same steps are behind "Update status" for keyboards and phones.
function Board({ open }: { open: (task: Task) => void }) {
  const { changed } = useWorkspace();
  const toast = useToast();
  const [moving, setMoving] = useState<RecordRow>();
  const drop = (status: string) => { const row = moving; setMoving(undefined); if (row?.allowedStatuses.includes(status)) void send("PATCH", `records/complaints/${row.id}`, { status }).then(() => { toast("Status updated"); changed(); }, (e: Error) => toast(e.message)); };
  return <div className="board" role="region" aria-label="Maintenance board" tabIndex={0}>{["Open", "Reopened", "Assigned", "In progress", "Resolved", "Closed"].map((status) => <Lane key={status} status={status} open={open} moving={moving} setMoving={setMoving} drop={drop} />)}</div>;
}
function Lane({ status, open, moving, setMoving, drop }: { status: string; open: (task: Task) => void; moving?: RecordRow; setMoving: (row?: RecordRow) => void; drop: (status: string) => void }) {
  const { propertyId, revision } = useWorkspace();
  const target = !!moving?.allowedStatuses.includes(status);
  const list = useResource<Paged<RecordRow>>("records/complaints" + query({ status, propertyId, page: 1, pageSize: 20 }));
  useReloadOn(revision, list.reload);
  return (
    <section className={"lane" + (target ? " target" : "")} aria-label={status} onDragOver={(e) => { if (target) e.preventDefault(); }} onDrop={(e) => { e.preventDefault(); drop(status); }}>
      <h2>{status}<span>{list.data?.total ?? ""}</span></h2>
      <Remote resource={list} rows={2}>{(data) => <>
        {data.items.map((r) => (
          <article key={r.id} draggable={r.allowedStatuses.length > 0} onDragStart={(e) => { e.dataTransfer.setData("text/plain", String(r.id)); setMoving(r); }} onDragEnd={() => setMoving(undefined)}>
            <button type="button" className="lane-title" onClick={() => open({ kind: "details", row: r })}>{r.data.subject}</button>
            <Priority>{r.data.priority}</Priority>
            <small>{[r.property, r.data.category, r.data.assignee || "Nobody yet", day(r.createdAt)].filter(Boolean).join(" · ")}</small>
            {r.allowedStatuses.length > 0 && <Button variant="link" onClick={() => open({ kind: "status", row: r })}>Update status</Button>}
          </article>
        ))}
        {!data.total && <p className="quiet">None</p>}
        {data.total > data.items.length && <p className="quiet">{data.total - data.items.length} more in the list view</p>}
      </>}</Remote>
    </section>
  );
}

export function TicketDialog({ id, close }: { id: number; close: () => void }) {
  const ticket = useResource<Ticket>(`maintenance/${id}`);
  const { changed, management } = useWorkspace();
  const writable = useWritable("complaints");
  const update = () => { ticket.reload(); changed(); };
  const [ordering, setOrdering] = useState(false);
  return (
    <Dialog id="editor" title={ticket.data?.subject ?? "Maintenance request"} eyebrow={`Request #${id}`} onClose={close} wide>
      <Remote resource={ticket}>{(t) => {
        const late = !t.resolvedAt && t.dueAt && new Date(t.dueAt) < new Date();
        return <>
          <Details items={[["Status", <Badge key="s">{t.status}</Badge>], ["Priority", <Priority key="p">{t.priority}</Priority>], ["Category", [t.category, t.subcategory].filter(Boolean).join(", ")], ["Resident", t.resident], ["Room", t.room && `${t.room}${t.bed ? `, bed ${t.bed}` : ""}`], ["Asset", t.asset && `${t.asset.code} ${t.asset.name}`], ["Assigned to", t.assignee], ["Raised", moment(t.createdAt)],
            [t.resolvedAt ? "Resolved" : "Target time", <span key="d" className={late ? "late" : undefined}>{moment(t.resolvedAt ?? t.dueAt)}{late ? " · late" : ""}</span>], ["Escalated", t.escalatedAt && moment(t.escalatedAt)], ["Times reopened", t.reopenedCount || undefined]]} />
          <p className="prose">{t.details}</p>
          {t.resolutionNote && <p className="prose"><strong>Resolution:</strong> {t.resolutionNote}</p>}
          {t.rating && <p className="prose"><strong>Resident's rating:</strong> {t.rating} of 5{t.feedback && `. ${t.feedback}`}</p>}
          {writable && !["Resolved", "Closed", "Archived"].includes(t.status) && <Assign id={id} current={t.assigneeUserId} done={update} />}
          {writable && t.allowedStatuses.length > 0 && <Next key={t.status} id={id} steps={t.allowedStatuses} done={update} />}
          <h3>Photos</h3>
          <Photos base={`maintenance/${id}/photos`} photos={t.photos} upload={writable && t.status !== "Archived"} stages done={update} />
          {t.hasEmbeddedAttachment && <Button icon="file" onClick={() => download(`maintenance/${id}/attachment`, "attachment")}>Download original attachment</Button>}
          {writable && <WorkCosts id={id} propertyId={t.propertyId} open={t.status !== "Archived"} />}
          {management && t.propertyId && !["Closed", "Archived"].includes(t.status) && (ordering ? <Card title="Order a vendor" level={3}><OrderForm start={{ propertyId: t.propertyId, title: t.subject, recordId: id, assetId: t.asset?.id, details: t.details }} close={() => setOrdering(false)} done={() => { setOrdering(false); update(); }} /></Card> : <Button icon="building" onClick={() => setOrdering(true)}>Send a vendor</Button>)}
          <h3>History</h3>
          {t.events.length ? <ol className="timeline">{t.events.map((e) => <li key={e.id}><strong>{e.kind}{e.isInternal && " (staff only)"}</strong>{e.note && <span>{e.note}</span>}<small>{moment(e.createdAt)} · {e.author}</small></li>)}</ol> : <p className="quiet">No history was recorded for this older request.</p>}
          {writable && t.status !== "Archived" && <Form submit="Add note" plain onSubmit={async (v) => { await send("POST", `maintenance/${id}/notes`, { text: v.text, showResident: !!v.show }); update(); }}><TextAreaField label="Note" name="text" maxLength={500} /><CheckField label="Show this note to the resident" name="show" value="yes" /></Form>}
        </>;
      }}</Remote>
    </Dialog>
  );
}

// The next step, for a person who works from the ticket and not from the list.
function Next({ id, steps, done }: { id: number; steps: string[]; done: () => void }) {
  const [status, setStatus] = useState("");
  const toast = useToast();
  return <Form className="inline" submit="Update status" plain onSubmit={async (v) => { await send("PATCH", `records/complaints/${id}`, { status: v.status, note: v.stepNote || undefined }); toast("Status updated"); done(); }}><SelectField label="Next step" name="status" placeholder="Select…" options={steps} value={status} onChange={(e) => setStatus(e.target.value)} /><TextField label={status === "Resolved" ? "What was done" : "Message to the resident"} name="stepNote" maxLength={500} optional /></Form>;
}

function Assign({ id, current, done }: { id: number; current?: number; done: () => void }) {
  const staff = useResource<{ id: number; name: string; role: string }[]>(`maintenance/${id}/assignees`);
  const toast = useToast();
  if (staff.error) return <Alert onRetry={staff.reload}>{staff.error}</Alert>;
  if (!staff.data?.length) return staff.data ? <p className="quiet">No maintenance staff, wardens or managers are assigned to this property. Add them under Staff access, or type a name with Edit.</p> : null;
  return (
    <Form key={current} className="inline" submit={current ? "Reassign" : "Assign"} onSubmit={async (v) => { await send("POST", `maintenance/${id}/assign`, { userId: Number(v.userId) }); toast("Request assigned"); done(); }}>
      <SelectField label="Assign to" name="userId" placeholder="Select…" defaultValue={current ?? ""} options={staff.data.map((s) => ({ value: s.id, label: s.name }))} />
    </Form>
  );
}

// Shared by staff and the resident portal, which use different addresses for the same photos.
export function Photos({ base, photos, upload, stages, done }: { base: string; photos: Photo[]; upload: boolean; stages?: boolean; done: () => void }) {
  const full = (stage: string) => photos.filter((p) => (p.stage ?? "") === stage).length >= 5;
  return <>
    {photos.length ? <ul className="photos">{photos.map((p) => <li key={p.id}><PhotoTile path={`${base}/${p.id}`} photo={p} />{p.stage && <small>{p.stage}</small>}</li>)}</ul> : !upload && <EmptyState icon="image" title="No photos" />}
    {upload && (stages ? !full("Before") || !full("After") : photos.length < 5) && (
      <Form className="inline" submit="Add photo" plain={stages} onSubmit={async (v, form) => { form.delete("stage"); await reducePhoto(form); await send("POST", base + (v.stage ? `?stage=${v.stage}` : ""), form); done(); }}>
        {stages && <SelectField label="Taken" name="stage" defaultValue="After" options={[{ value: "Before", label: "Before the work" }, { value: "After", label: "After the work" }].filter((s) => !full(s.value))} />}
        <TextField label="Photo" name="file" type="file" accept="image/jpeg,image/png" hint="JPG or PNG. Large photos are made smaller first" />
      </Form>
    )}
  </>;
}
function PhotoTile({ path, photo }: { path: string; photo: Photo }) {
  const image = photo.contentType !== "application/pdf";
  const url = usePrivateImage(image ? path : null);
  return <button type="button" onClick={() => download(path, photo.fileName)} aria-label={`Download ${photo.fileName}`}>{url ? <img src={url} alt={photo.fileName} /> : <span>{photo.fileName}</span>}</button>;
}
