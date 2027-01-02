import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, get, send } from "../../lib/api";
import { day, moment } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Details, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";

export const CATEGORIES = ["Getting started", "Billing and plan", "Something is not working", "Data and import", "Account access", "Suggestion", "Other"];
export const PRIORITIES = ["Low", "Normal", "High", "Urgent"];
export const TICKET_STATUSES = ["Open", "Assigned", "In progress", "Waiting for customer", "Resolved", "Closed"];
type File = { id: number; fileName: string; sizeBytes: number };
export type Ticket = {
  id: number; subject: string; category: string; priority: string; status: string; createdAt: string; dueAt: string; firstReplyAt: string | null; resolvedAt: string | null; escalatedAt: string | null; rating: number | null; feedback: string; assigneeUserId: number | null;
  messages: { id: number; author: string; fromPlatform: boolean; isInternal: boolean; kind: string; body: string; createdAt: string; files: File[] }[];
};
export const ticketBadge = (status: string) => <Badge tone={status === "Resolved" || status === "Closed" ? "good" : status === "Waiting for customer" ? "danger" : "warn"}>{status}</Badge>;
const ACCEPT = "image/png,image/jpeg,application/pdf";

// The conversation, the same for the customer and the support team. Files are private and are fetched with the person's own sign-in.
export function Conversation({ ticket: t, path }: { ticket: Ticket; path: string }) {
  const [error, setError] = useState("");
  return <>{error && <Alert>{error}</Alert>}<ol className="thread">{t.messages.map((m) => <li key={m.id} className={m.kind !== "Message" ? "event" : m.isInternal ? "internal" : m.fromPlatform ? "platform" : undefined}>
    <div><strong>{m.author}</strong>{m.isInternal && <Badge tone="warn">Internal note</Badge>}<small>{moment(m.createdAt)}</small></div><p className="prose">{m.body}</p>
    {m.files.map((f) => <Button key={f.id} variant="link" icon="file" onClick={() => { setError(""); download(`${path}/files/${f.id}`, f.fileName).catch((e) => setError(e.message)); }}>{f.fileName}</Button>)}
  </li>)}</ol></>;
}

// Sends the message first and then its files, so a refused file never loses what was written.
export async function sendReply(path: string, body: object, form: FormData) {
  const { id } = await send<{ id: number }>("POST", `${path}/messages`, body);
  await attach(path, id, form);
}
async function attach(path: string, message: number, form: FormData) {
  for (const file of form.getAll("files")) {
    if (!(file instanceof Blob) || !file.size) continue;
    const upload = new FormData();
    upload.append("file", file);
    try { await send("POST", `${path}/messages/${message}/files`, upload); } catch (e) { throw new Error(`Your message was sent, but a file was not added. ${(e as Error).message}`); }
  }
}
export const FilesField = () => <TextField label="Files" name="files" type="file" multiple accept={ACCEPT} hint="JPG, PNG or PDF, up to 5 MB each" optional wide />;

export default function SupportPage() {
  const { entry } = useWorkspace();
  const [tab, setTab] = useState<"Tickets" | "News from NestStay">(entry.status === "News" ? "News from NestStay" : "Tickets");
  const [open, setOpen] = useState<number | undefined>(entry.id), [adding, setAdding] = useState(!!entry.add), [revision, setRevision] = useState(0);
  const toast = useToast();
  return <>
    <PageHeader title="Support" sub="Ask the NestStay team for help and follow the answer here."><Button variant="primary" icon="plus" onClick={() => setAdding(true)}>New ticket</Button></PageHeader>
    <Tabs label="Support" options={["Tickets", "News from NestStay"] as const} value={tab} onChange={setTab} />
    {tab === "Tickets" ? <DataTable path="support" label="Support tickets" icon="megaphone" search="Search tickets" revision={revision} filters={[{ key: "status", label: "Status", options: [{ value: "Unfinished", label: "Not finished" }, ...TICKET_STATUSES] }]}
      columns={[{ key: "subject", label: "Subject" }, { key: "category", label: "About" }, { key: "priority", label: "Priority" }, { key: "status", label: "Status", render: (r) => ticketBadge(r.status) }, { key: "lastActivityAt", label: "Last activity", render: (r) => moment(r.lastActivityAt) }]} empty={{ title: "No tickets yet", hint: "Open one when something is unclear or does not work." }}
      actions={(r) => <Button variant="link" aria-label={`Open ticket: ${r.subject}`} onClick={() => setOpen(r.id)}>Open</Button>} /> : <News />}
    {adding && <Dialog title="New ticket" onClose={() => setAdding(false)}><Form submit="Send" onCancel={() => setAdding(false)} onSubmit={async (v, form) => {
      const ticket = await send<{ id: number }>("POST", "support", { subject: v.subject, category: v.category, priority: v.priority, message: v.message });
      setRevision((r) => r + 1);
      if (form.getAll("files").some((f) => f instanceof Blob && f.size)) await attach(`support/${ticket.id}`, (await first(ticket.id)), form).catch((e) => toast((e as Error).message));
      setAdding(false); setOpen(ticket.id);
    }}>
      <TextField label="Subject" name="subject" maxLength={160} wide /><SelectField label="About" name="category" options={CATEGORIES} defaultValue="Something is not working" /><SelectField label="Priority" name="priority" options={PRIORITIES} defaultValue="Normal" hint="Urgent: you cannot work" />
      <TextAreaField label="What happened?" name="message" maxLength={4000} rows={5} hint="Do not include passwords or a resident's documents" wide /><FilesField />
    </Form></Dialog>}
    {open !== undefined && <TicketDialog id={open} onClose={() => setOpen(undefined)} changed={() => setRevision((r) => r + 1)} />}
  </>;
}
const first = async (id: number) => (await get<Ticket>(`support/${id}`)).messages[0].id;

function TicketDialog({ id, onClose, changed }: { id: number; onClose: () => void; changed: () => void }) {
  const ticket = useResource<Ticket>(`support/${id}`), path = `support/${id}`;
  const act = async (name: string) => { await send("POST", `${path}/${name}`); ticket.reload(); changed(); };
  return <Dialog title={ticket.data?.subject ?? "Ticket"} eyebrow={`Ticket ${id}`} onClose={onClose} drawer><Remote resource={ticket} rows={5}>{(t) => { const finished = t.status === "Resolved" || t.status === "Closed"; return <>
    <Details items={[["Status", ticketBadge(t.status)], ["Priority", t.priority], ["About", t.category], [finished ? "Opened" : "We aim to solve it by", finished ? day(t.createdAt) : moment(t.dueAt)]]} />
    <Conversation ticket={t} path={path} />
    {t.status !== "Closed" && <Form key={t.messages.length} submit="Send reply" onSubmit={async (v, form) => { try { await sendReply(path, { message: v.message }, form); } finally { ticket.reload(); changed(); } }}><TextAreaField label={t.status === "Resolved" ? "Not solved? Reply to open it again" : "Reply"} name="message" maxLength={4000} rows={3} wide /><FilesField /></Form>}
    <div className="tools">{t.status === "Closed" ? <Button onClick={() => void act("open")}>Open this ticket again</Button> : <Button onClick={() => void act("close")}>Close ticket</Button>}</div>
    {finished && (t.rating ? <p className="quiet">You rated this {t.rating} out of 5. Thank you.</p> : <Form submit="Send rating" plain onSubmit={async (v) => { await send("POST", `${path}/rating`, { rating: Number(v.rating), feedback: v.feedback }); ticket.reload(); }}><SelectField label="How did we do?" name="rating" options={[{ value: 5, label: "5, very good" }, { value: 4, label: "4, good" }, { value: 3, label: "3, acceptable" }, { value: 2, label: "2, poor" }, { value: 1, label: "1, very poor" }]} /><TextField label="Anything to add?" name="feedback" maxLength={1000} optional /></Form>)}
  </>; }}</Remote></Dialog>;
}

const KINDS: Record<string, string> = { Maintenance: "Planned work", Feature: "New feature", Security: "Security", Subscription: "Plans", Availability: "Service status" };
function News() {
  const news = useResource<{ id: number; kind: string; title: string; body: string; publishedAt: string }[]>("announcements");
  return <Remote resource={news} rows={3}>{(list) => list.length ? <>{list.map((n) => <Card key={n.id} title={n.title} action={<span><Badge tone={n.kind === "Security" || n.kind === "Maintenance" ? "warn" : "neutral"}>{KINDS[n.kind] ?? n.kind}</Badge><small>{day(n.publishedAt)}</small></span>}><p className="prose">{n.body}</p></Card>)}</> : <EmptyState icon="megaphone" title="No news at the moment" />}</Remote>;
}
