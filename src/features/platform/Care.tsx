import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { moment, plural } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, CheckField, Confirm, Details, Dialog, Form, PageHeader, Remote, SelectField, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import { Conversation, FilesField, PRIORITIES, sendReply, TICKET_STATUSES, ticketBadge, type Ticket } from "../account/SupportPage";
import type { Plan } from "../account/plans";

const late = (r: Row) => ["Open", "Assigned", "In progress"].includes(r.status) && Date.parse(r.dueAt) < Date.now();

export function TicketsPage() {
  const { entry } = useWorkspace();
  const [open, setOpen] = useState<{ business: number; id: number }>(), [mine, setMine] = useState(false), [revision, setRevision] = useState(0);
  return <><PageHeader title="Tickets" sub="Questions and problems from customers. They see every reply, and never an internal note." />
    <CheckField label="Only tickets assigned to me" checked={mine} onChange={(e) => setMine(e.target.checked)} />
    <DataTable path="super-admin/tickets" label="Customer tickets" icon="megaphone" search="Search tickets" params={{ mine: mine || undefined }} revision={revision} exportName="Tickets" initial={{ status: entry.status ?? "Unfinished" }} filters={[{ key: "status", label: "Status", options: [{ value: "Unfinished", label: "Not finished" }, { value: "Overdue", label: "Late" }, "Escalated", ...TICKET_STATUSES] }, { key: "priority", label: "Priority", all: "All priorities", options: PRIORITIES }]}
      columns={[{ key: "subject", label: "Ticket", render: (r) => <>{r.subject}<small>{r.business} · {r.category}</small></> }, { key: "priority", label: "Priority", render: (r) => <>{r.priority === "Urgent" ? <Badge tone="danger">Urgent</Badge> : r.priority}{r.escalatedAt && <Badge tone="danger">Escalated</Badge>}</> }, { key: "status", label: "Status", render: (r) => ticketBadge(r.status) }, { key: "assignee", label: "Assigned to" }, { key: "dueAt", label: "Target", render: (r) => late(r) ? <span className="late">{moment(r.dueAt)}, late</span> : moment(r.dueAt) }]}
      empty={{ title: "No tickets" }} actions={(r) => <Button variant="link" aria-label={`Open ticket: ${r.subject}`} onClick={() => setOpen({ business: r.businessId, id: r.id })}>Open</Button>} />
    {open && <TicketDialog {...open} onClose={() => setOpen(undefined)} changed={() => setRevision((n) => n + 1)} />}</>;
}

function TicketDialog({ business, id, onClose, changed }: { business: number; id: number; onClose: () => void; changed: () => void }) {
  const path = `super-admin/tickets/${business}/${id}`, ticket = useResource<{ business: { id: number; name: string }; ticket: Ticket }>(path), people = useResource<{ id: number; name: string }[]>("super-admin/tickets/people");
  const toast = useToast(), after = () => { ticket.reload(); changed(); };
  return <Dialog title={ticket.data?.ticket.subject ?? "Ticket"} eyebrow={ticket.data ? `${ticket.data.business.name} · ticket ${id}` : undefined} onClose={onClose} drawer wide><Remote resource={ticket} rows={6}>{({ ticket: t }) => <>
    <Details items={[["Status", ticketBadge(t.status)], ["About", t.category], ["Opened", moment(t.createdAt)], ["Target", moment(t.dueAt)], ["First reply", t.firstReplyAt ? moment(t.firstReplyAt) : "Not yet"], ...(t.rating ? [["Customer's rating", `${t.rating} of 5${t.feedback ? `: ${t.feedback}` : ""}`] as [string, string]] : [])]} />
    <Form key={`${t.status}${t.priority}${t.assigneeUserId}`} submit="Save" plain onSubmit={async (v) => { await send("PUT", path, { status: v.status === t.status ? null : v.status, priority: v.priority === t.priority ? null : v.priority, assigneeUserId: Number(v.assignee) || null, escalate: !!v.escalate }); toast("Ticket saved"); after(); }}>
      <SelectField label="Assigned to" name="assignee" defaultValue={t.assigneeUserId ?? ""} placeholder="Nobody" optional options={(people.data ?? []).map((p) => ({ value: p.id, label: p.name }))} /><SelectField label="Status" name="status" defaultValue={t.status} options={TICKET_STATUSES} /><SelectField label="Priority" name="priority" defaultValue={t.priority} options={PRIORITIES} />{t.escalatedAt ? <p className="quiet">Escalated {moment(t.escalatedAt)}</p> : <CheckField label="Escalate" name="escalate" value="yes" hint="Marks it for every administrator" />}
    </Form>
    <Conversation ticket={t} path={path} />
    {t.status !== "Closed" && <Form key={t.messages.length} submit="Send" onSubmit={async (v, form) => { try { await sendReply(path, { message: v.message, internal: v.kind === "internal", waiting: v.kind === "waiting" }, form); } finally { after(); } }}><TextAreaField label="Message" name="message" maxLength={4000} rows={4} wide /><SelectField label="Send as" name="kind" options={[{ value: "reply", label: "Reply to the customer" }, { value: "waiting", label: "Reply, and wait for their answer" }, { value: "internal", label: "Internal note, hidden from the customer" }]} /><FilesField /></Form>}
  </>}</Remote></Dialog>;
}

// ---- Messages to customers ----
const KINDS = [{ value: "Maintenance", label: "Planned work" }, { value: "Feature", label: "New feature" }, { value: "Security", label: "Security update" }, { value: "Subscription", label: "Plans and billing" }, { value: "Availability", label: "Service status" }];
// The form shows and takes India time, like the rest of the app.
const local = (value?: string | null) => (value ? new Date(Date.parse(value) + 330 * 60_000).toISOString().slice(0, 16) : ""), instant = (value: string) => (value ? `${value}:00+05:30` : null);
export function PlatformNewsPage() {
  const [editing, setEditing] = useState<Row | "new">(), [withdrawing, setWithdrawing] = useState<Row>(), [revision, setRevision] = useState(0), [audience, setAudience] = useState("All");
  const plans = useResource<{ plans: Plan[] }>("public/plans"), toast = useToast(), a = editing === "new" ? undefined : editing;
  const start = (row: Row | "new") => { setAudience(row === "new" ? "All" : row.audience); setEditing(row); }, done = (message: string) => { setEditing(undefined); setWithdrawing(undefined); setRevision((n) => n + 1); toast(message); };
  return <><PageHeader title="Announcements" sub="News for the owners of the businesses you choose. It appears in their notifications and on their Support page."><Button variant="primary" icon="plus" onClick={() => start("new")}>New announcement</Button></PageHeader>
    <DataTable path="super-admin/announcements" label="Announcements" icon="megaphone" search="Search announcements" revision={revision} filters={[{ key: "status", label: "Status", options: ["Scheduled", "Published", "Withdrawn"] }]} columns={[{ key: "title", label: "Title", render: (r) => <>{r.title}<small>{KINDS.find((k) => k.value === r.kind)?.label}</small></> }, { key: "audience", label: "For", render: (r) => r.audience === "All" ? "Everyone" : r.audience === "Plans" ? `Plans: ${r.targets}` : plural(String(r.targets).split(",").length, "business", "businesses") }, { key: "publishAt", label: "Publish", render: (r) => moment(r.publishAt) }, { key: "expiresAt", label: "Until", render: (r) => moment(r.expiresAt) }, { key: "reached", label: "Reached", numeric: true }, { key: "status", label: "Status", render: (r) => <Badge>{r.status}</Badge> }]}
      empty={{ title: "No announcements yet" }} actions={(r) => <>{r.status === "Scheduled" && <Button variant="link" aria-label={`Change ${r.title}`} onClick={() => start(r)}>Change</Button>}{r.status !== "Withdrawn" && <Button variant="link" aria-label={`Withdraw ${r.title}`} onClick={() => setWithdrawing(r)}>Withdraw</Button>}</>} />
    {editing && <Dialog title={a ? "Change announcement" : "New announcement"} onClose={() => setEditing(undefined)}><Form submit={a ? "Save" : "Publish or schedule"} onCancel={() => setEditing(undefined)} onSubmit={async (v, form) => { await send(a ? "PUT" : "POST", a ? `super-admin/announcements/${a.id}` : "super-admin/announcements", { kind: v.kind, title: v.title, body: v.body, audience, targets: audience === "All" ? [] : audience === "Plans" ? form.getAll("plans") : v.targets.split(/[\s,]+/).filter(Boolean), email: !!v.email, publishAt: instant(v.publishAt), expiresAt: instant(v.expiresAt) }); done("Announcement saved. It goes out with the next background pass."); }}>
      <SelectField label="Kind" name="kind" options={KINDS} defaultValue={a?.kind ?? "Feature"} /><SelectField label="For" name="audience" value={audience} onChange={(e) => setAudience(e.target.value)} options={[{ value: "All", label: "Every business" }, { value: "Plans", label: "Businesses on some plans" }, { value: "Tenants", label: "Some businesses" }]} />
      {audience === "Plans" && <fieldset className="checks wide"><legend>Plans</legend>{[...new Map([...(plans.data?.plans ?? []).map((p) => [p.key, p.name] as const), ...(a?.audience === "Plans" ? String(a.targets).split(",").map((k) => [k, plans.data?.plans.find((p) => p.key === k)?.name ?? k] as const) : [])])].map(([key, name]) => <CheckField key={key} label={name} name="plans" value={key} defaultChecked={a?.audience === "Plans" && String(a.targets).split(",").includes(key)} />)}</fieldset>}
      {audience === "Tenants" && <TextField label="Customer numbers" name="targets" defaultValue={a?.audience === "Tenants" ? a.targets : ""} placeholder="NS-…" hint="From the Businesses page, separated by commas" wide />}
      <TextField label="Title" name="title" maxLength={120} defaultValue={a?.title} wide /><TextAreaField label="Message" name="body" maxLength={600} rows={4} defaultValue={a?.body} wide /><TextField label="Publish at" name="publishAt" type="datetime-local" defaultValue={local(a?.publishAt)} hint="Empty for now. India time." optional /><TextField label="Show until" name="expiresAt" type="datetime-local" defaultValue={local(a?.expiresAt)} optional /><CheckField label="Also send by email" name="email" value="yes" defaultChecked={a?.email} />
    </Form></Dialog>}
    {withdrawing && <Confirm title={`Withdraw “${withdrawing.title}”?`} submit="Withdraw" onClose={() => setWithdrawing(undefined)} onConfirm={async () => { await send("POST", `super-admin/announcements/${withdrawing.id}/withdraw`); done("Announcement withdrawn"); }}>It disappears from the Support page. Messages that were already sent cannot be taken back.</Confirm>}</>;
}

// ---- From the website ----
export function EnquiriesPage() {
  const { entry } = useWorkspace();
  const [open, setOpen] = useState<Row>(), [revision, setRevision] = useState(0), toast = useToast();
  return <><PageHeader title="Enquiries" sub="People who asked for a demo or wrote to us from the website." />
    <DataTable path="super-admin/leads" label="Enquiries" icon="users" search="Search enquiries" revision={revision} exportName="Enquiries" initial={entry.status ? { status: entry.status } : {}} filters={[{ key: "status", label: "Status", options: ["New", "Contacted", "Closed"] }]} columns={[{ key: "name", label: "Name", render: (r) => <>{r.name}<small>{r.business}</small></> }, { key: "kind", label: "Wants", render: (r) => r.kind === "Demo" ? "A demo" : "An answer" }, { key: "beds", label: "Beds", numeric: true }, { key: "createdAt", label: "Received", render: (r) => moment(r.createdAt) }, { key: "status", label: "Status", render: (r) => <Badge>{r.status}</Badge> }]} empty={{ title: "No enquiries yet" }} actions={(r) => <Button variant="link" aria-label={`Open the enquiry from ${r.name}`} onClick={() => setOpen(r)}>Open</Button>} />
    {open && <Dialog title={open.name} eyebrow={open.kind === "Demo" ? "Asked for a demo" : "Wrote to us"} onClose={() => setOpen(undefined)}><Details items={[["Email", <a href={`mailto:${open.email}`}>{open.email}</a>], ["Phone", open.phone && <a href={`tel:${open.phone}`}>{open.phone}</a>], ["Business", open.business], ["Beds", open.beds]]} /><p className="prose">{open.message}</p><Form submit="Save" onSubmit={async (v) => { await send("PUT", `super-admin/leads/${open.id}`, { status: v.status, note: v.note }); setOpen(undefined); setRevision((n) => n + 1); toast("Enquiry saved"); }}><SelectField label="Status" name="status" options={["New", "Contacted", "Closed"]} defaultValue={open.status} /><TextField label="Note" name="note" maxLength={500} defaultValue={open.note} optional /></Form></Dialog>}</>;
}
