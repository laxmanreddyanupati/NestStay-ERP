import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { ApiError, query, send } from "../../lib/api";
import { day, inr, moment, plural, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Confirm, Details, Dialog, EmptyState, Form, Notice, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import { Invite } from "../onboarding/Invite";
import { DepositMethod, indiaInstant, indiaNow, loginNews, PortalFields, Timeline, type Admitted, type Event } from "../stays/common";

export type Lead = Row & {
  name: string; phone: string; email: string | null; preference: string; sharing: string; date: string | null; message: string | null; propertyId: number | null; property: string | null; cooling: string; budget: number | null; source: string; assigneeUserId: number | null; assignee: string | null;
  followUpOn: string | null; visitAt: string | null; closeReason: string; residentId: number | null; advance: number; status: string; createdAt: string; next: string[]; hold: { roomId: number; room: string; bed: number; expiresAt: string | null } | null; duplicates: number[];
};
type Advance = { id: number; amount: number; method: string; paidOn: string; reference: string; status: string };
type Full = { lead: Lead; events: Event[]; advances: Advance[] };
type FreeRoom = { id: number; property: string; number: string; capacity: number; rent: number; deposit: number; isAc: boolean; beds: { bed: number; label: string; rent: number }[] };
type Task = { kind: "add" | "edit" | "status" | "details"; row?: Lead };

const SHARING = ["Single", "Double", "Triple", "Four-sharing"], SOURCES = ["Walk-in", "Phone", "WhatsApp", "Website", "Referral", "Listing site", "Social media", "Other"];
const STAGES = ["New", "Contacted", "Visit scheduled", "Visited", "Reserved", "Confirmed", "Checked in", "Waitlisted", "Cancelled", "Lost"];
const REASONS = ["Chose another property", "Rent too high", "Location", "Plans changed", "Could not be reached", "Room type not available", "Other"];
const reference = (id: number) => "ENQ-" + String(id).padStart(6, "0");
const views = ["List", "Board", "Waiting list", "Report"] as const;

export default function BookingsPage() {
  const { propertyId, entry, revision, changed } = useWorkspace();
  const [view, setView] = useState<(typeof views)[number]>("List");
  const [task, setTask] = useState<Task | undefined>(entry.add ? { kind: "add" } : undefined);
  const toast = useToast();
  const close = () => setTask(undefined);
  const done = (message: string) => { close(); toast(message); changed(); };
  const open = (kind: Task["kind"], row: Lead) => setTask({ kind, row });
  return (
    <>
      <PageHeader title="Booking enquiries" sub="Follow every lead from first contact to move-in.">
        <Tabs label="View" options={views} value={view} onChange={setView} />
        <Button variant="primary" icon="plus" onClick={() => setTask({ kind: "add" })}>Add new</Button>
      </PageHeader>
      {view === "List" && <DataTable<Lead> path="bookings" label="Booking enquiries" icon="calendar" exportName="Bookings" search="Search bookings" params={{ propertyId }} revision={revision} dates initial={entry.status ? { status: entry.status } : {}}
        filters={[{ key: "status", label: "Filter status", all: "All current", options: ["Open", "Follow-up due", ...STAGES, "Archived"] }, { key: "source", label: "Filter source", all: "All sources", options: SOURCES }]} empty={{ title: "No bookings recorded yet", hint: "Add an enquiry, or publish a property page to receive them online." }}
        columns={[{ key: "name", label: "Name", render: (r) => <><strong>{r.name}</strong>{r.duplicates.length > 0 && <> <Badge tone="warn">Repeat</Badge></>}</> }, { key: "phone", label: "Phone", render: (r) => <span className="nowrap">{r.phone}</span> }, { key: "property", label: "Property", sort: true, render: (r) => r.property ?? (r.preference || "—") }, { key: "sharing", label: "Room type", render: (r) => [r.sharing, r.cooling].filter(Boolean).join(", ") || "—" },
          { key: "date", label: "Joining", sort: true, render: (r) => <span className="nowrap">{day(r.date)}</span> }, { key: "followUpOn", label: "Follow up", sort: true, render: (r) => <span className={r.followUpOn && r.followUpOn < today() && r.next.length > 1 ? "late nowrap" : "nowrap"}>{day(r.followUpOn)}</span> }, { key: "assignee", label: "Assigned to" }, { key: "status", label: "Stage", sort: true, render: (r) => <Badge>{r.status}</Badge> }]}
        actions={(r) => <><Button variant="link" onClick={() => open("details", r)}>Details</Button>{r.next.length > 1 && <Button variant="link" onClick={() => open("edit", r)}>Edit</Button>}{r.next.length > 0 && <Button variant="link" onClick={() => open("status", r)}>Status</Button>}</>} />}
      {view === "Board" && <Board open={open} />}
      {view === "Waiting list" && <WaitingList open={(id) => setTask({ kind: "details", row: { id } as Lead })} />}
      {view === "Report" && <Report />}
      {(task?.kind === "add" || task?.kind === "edit") && <Editor row={task.row} close={close} done={done} />}
      {task?.kind === "status" && task.row && <StageDialog lead={task.row} close={close} done={done} />}
      {task?.kind === "details" && task.row && <LeadDialog id={task.row.id} close={close} edit={(row) => open("edit", row)} />}
    </>
  );
}

function Board({ open }: { open: (kind: Task["kind"], row: Lead) => void }) {
  const { propertyId, revision } = useWorkspace();
  const board = useResource<{ stage: string; count: number; items: Lead[] }[]>("bookings/board" + query({ propertyId }));
  useReloadOn(revision, board.reload);
  return <Remote resource={board}>{(lanes) => (
    <div className="board" role="region" aria-label="Booking board" tabIndex={0}>{lanes.map((lane) => (
      <section className="lane" key={lane.stage} aria-label={lane.stage}>
        <h2>{lane.stage === "New" ? "New enquiry" : lane.stage}<span>{lane.count}</span></h2>
        {lane.items.map((r) => (
          <article key={r.id}>
            <button type="button" className="lane-title" onClick={() => open("details", r)}>{r.name}</button>
            <small>{[r.property, r.sharing, r.cooling].filter(Boolean).join(" · ") || "No preference"}</small>
            {r.budget !== null && <span className="money">{inr(r.budget)}</span>}
            {r.hold && <small>Room {r.hold.room}, bed {r.hold.bed}{r.hold.expiresAt ? ` until ${moment(r.hold.expiresAt)}` : ""}</small>}
            {r.visitAt && r.status === "Visit scheduled" && <small>Visit {moment(r.visitAt)}</small>}
            {r.followUpOn && r.followUpOn <= today() && <Badge tone="danger">Follow up</Badge>}
            {r.next.length > 0 && <Button variant="link" aria-label={`Move ${r.name}`} onClick={() => open("status", r)}>Move</Button>}
          </article>
        ))}
        {!lane.count && <p className="quiet">None</p>}
        {lane.count > lane.items.length && <p className="quiet">{lane.count - lane.items.length} more in the list view</p>}
      </section>
    ))}</div>
  )}</Remote>;
}

function Editor({ row, close, done }: { row?: Lead; close: () => void; done: (message: string) => void }) {
  const { owner, properties, propertyId } = useWorkspace();
  const [property, setProperty] = useState(String(row?.propertyId ?? propertyId ?? (!owner && properties.length === 1 ? properties[0].id : "")));
  const [repeat, setRepeat] = useState(false);
  const staff = useResource<{ id: number; name: string }[]>("bookings/assignees" + query({ propertyId: property }));
  return (
    <Dialog id="editor" title={row ? `Edit ${row.name}` : "New enquiry"} eyebrow="Booking enquiries" onClose={close} wide>
      <Form submit="Save" onCancel={close} onSubmit={async (v) => {
        try {
          await send(row ? "PUT" : "POST", `bookings${row ? "/" + row.id : ""}`, { name: v.name, phone: v.phone, email: v.email || null, propertyId: v.propertyId ? Number(v.propertyId) : null, property: v.property, sharing: v.sharing, date: v.date || null, cooling: v.cooling, budget: v.budget ? Number(v.budget) : null, source: v.source, assigneeUserId: v.assigneeUserId ? Number(v.assigneeUserId) : null, followUpOn: v.followUpOn || null, notes: v.notes ?? "", allowDuplicate: v.allowDuplicate === "on" });
        } catch (e) { if (e instanceof ApiError && e.status === 409) setRepeat(true); throw e; }
        done("Saved successfully");
      }}>
        <TextField label="Name" name="name" maxLength={150} defaultValue={row?.name} />
        <TextField label="Phone" name="phone" type="tel" maxLength={30} defaultValue={row?.phone} />
        <TextField label="Email" name="email" type="email" defaultValue={row?.email ?? ""} optional />
        <SelectField label="Property" name="propertyId" optional={owner} placeholder={owner ? "Not decided" : "Select…"} value={property} onChange={(e) => setProperty(e.target.value)} options={properties.map((p) => ({ value: p.id, label: p.name }))} />
        <TextField label="Preferred area or property" name="property" maxLength={150} defaultValue={row?.preference} suggestions={properties.map((p) => p.name)} optional />
        <SelectField label="Sharing" name="sharing" options={SHARING} placeholder="No preference" defaultValue={row?.sharing ?? ""} optional />
        <SelectField label="Cooling" name="cooling" options={["AC", "Non-AC"]} placeholder="No preference" defaultValue={row?.cooling ?? ""} optional />
        <TextField label="Budget (₹ a month)" name="budget" type="number" min={0} step="1" defaultValue={row?.budget ?? ""} optional />
        <TextField label="Expected joining date" name="date" type="date" defaultValue={row?.date ?? ""} optional />
        <SelectField label="Source" name="source" options={SOURCES} placeholder="Not recorded" defaultValue={row?.source ?? ""} optional />
        <SelectField key={property + (staff.data?.length ?? 0)} label="Assigned to" name="assigneeUserId" placeholder="Nobody yet" defaultValue={row?.assigneeUserId ?? ""} options={(staff.data ?? []).map((s) => ({ value: s.id, label: s.name }))} hint={staff.error || undefined} optional />
        <TextField label="Follow up on" name="followUpOn" type="date" defaultValue={row?.followUpOn ?? (row ? "" : today())} optional />
        {!row && <TextAreaField label="Notes" name="notes" maxLength={500} optional />}
        {repeat && !row && <CheckField label="Save as a separate enquiry" name="allowDuplicate" hint="Only when this really is a different request from the same person." />}
      </Form>
    </Dialog>
  );
}

// Reserving and checking in need a bed, so they have their own steps in the details.
function StageDialog({ lead, close, done }: { lead: Lead; close: () => void; done: (message: string) => void }) {
  const [next, setNext] = useState("");
  const options = [...(lead.status === "Visit scheduled" ? ["Visit scheduled"] : []), ...lead.next.filter((s) => s !== "Reserved" && s !== "Checked in")];
  return (
    <Dialog id="editor" title={`Update ${lead.name}`} eyebrow="Booking enquiries" onClose={close}>
      <p>Currently <Badge>{lead.status}</Badge></p>
      <Form submit="Save" onCancel={close} onSubmit={async (v) => { await send("POST", `bookings/${lead.id}/stage`, { status: v.status, note: v.note, reason: v.reason || null, visitAt: v.visitAt ? indiaInstant(v.visitAt) : null }); done("Status updated"); }}>
        <SelectField label="Stage" name="status" placeholder="Select…" options={options} value={next} onChange={(e) => setNext(e.target.value)} hint="To reserve a bed or check someone in, open their details." wide />
        {next === "Visit scheduled" && <TextField label="Visit date and time" name="visitAt" type="datetime-local" min={indiaNow()} hint="India time" />}
        {(next === "Lost" || next === "Cancelled") && <SelectField label="Reason" name="reason" options={REASONS} placeholder="Select…" defaultValue="" />}
        <TextAreaField label="Note" name="note" maxLength={300} optional />
      </Form>
    </Dialog>
  );
}

type Step = "note" | "reserve" | "advance" | "checkin" | "invite" | "archive" | { refund: Advance };
function LeadDialog({ id, close, edit }: { id: number; close: () => void; edit: (row: Lead) => void }) {
  const { management, changed } = useWorkspace();
  const full = useResource<Full>(`bookings/${id}`);
  const [step, setStep] = useState<Step>();
  const toast = useToast();
  const saved = (message: string) => { setStep(undefined); toast(message); full.reload(); changed(); };
  return (
    <Dialog id="editor" title={full.data?.lead.name ?? "Booking"} eyebrow={reference(id)} onClose={close} wide>
      <Remote resource={full}>{({ lead, events, advances }) => {
        const open = lead.next.length > 1;
        return <>
          {lead.duplicates.length > 0 && <Notice>The same phone number has {plural(lead.duplicates.length, "other open enquiry", "other open enquiries")}: {lead.duplicates.map(reference).join(", ")}.</Notice>}
          <Details items={[["Stage", <Badge key="s">{lead.status}</Badge>], ["Phone", <a key="p" href={`tel:${lead.phone}`}>{lead.phone}</a>], ["Email", lead.email], ["Property", lead.property ?? lead.preference], ["Room type", [lead.sharing, lead.cooling].filter(Boolean).join(", ")], ["Budget", lead.budget !== null && inr(lead.budget)], ["Joining", day(lead.date)], ["Source", lead.source], ["Assigned to", lead.assignee], ["Follow up", day(lead.followUpOn)],
            ...(lead.visitAt ? [["Visit", moment(lead.visitAt)] as [string, string]] : []), ...(lead.hold ? [["Bed held", `Room ${lead.hold.room}, bed ${lead.hold.bed}${lead.hold.expiresAt ? `, until ${moment(lead.hold.expiresAt)}` : ""}`] as [string, string]] : []), ...(lead.closeReason ? [["Reason", lead.closeReason] as [string, string]] : [])]} />
          {lead.message && <p className="prose">“{lead.message}”</p>}
          {open && !step && <div className="actions">
            <Button variant="primary" onClick={() => setStep("note")}>Log contact</Button>
            {(lead.next.includes("Reserved") || lead.hold || lead.status === "Confirmed") && <Button onClick={() => setStep("reserve")}>{lead.hold ? "Change bed" : "Reserve a bed"}</Button>}
            <Button onClick={() => setStep("advance")}>Take advance</Button>
            {management && <Button onClick={() => setStep("invite")}>Send registration link</Button>}
            {management && <Button onClick={() => setStep("checkin")}>Check in</Button>}
            <Button onClick={() => edit(lead)}>Edit</Button>
          </div>}
          {step === "note" && <Card title="Log contact" level={3}><Form submit="Save" onCancel={() => setStep(undefined)} onSubmit={async (v) => { await send("POST", `bookings/${id}/notes`, { kind: v.kind, note: v.note, followUpOn: v.followUpOn || null }); saved("Contact recorded"); }}><SelectField label="How" name="kind" options={["Call", "WhatsApp", "Email", "Meeting", "Note"]} /><TextField label="Next follow-up" name="followUpOn" type="date" min={today()} optional /><TextAreaField label="What was said" name="note" maxLength={500} /></Form></Card>}
          {step === "reserve" && <Reserve lead={lead} cancel={() => setStep(undefined)} saved={saved} />}
          {step === "advance" && <Card title="Take an advance" level={3}><Form submit="Record advance" onCancel={() => setStep(undefined)} onSubmit={async (v, _, key) => { await send("POST", `bookings/${id}/advances`, { amount: Number(v.amount), method: v.method, paidOn: v.paidOn, reference: v.reference }, key); saved("Advance recorded"); }}><TextField label="Amount (₹)" name="amount" type="number" min={0.01} step="0.01" /><SelectField label="Method" name="method" options={["UPI", "Cash", "Bank transfer", "Card"]} /><TextField label="Paid on" name="paidOn" type="date" max={today()} defaultValue={today()} /><TextField label="Reference" name="reference" maxLength={200} optional /></Form></Card>}
          {step === "checkin" && <CheckIn lead={lead} cancel={() => setStep(undefined)} saved={saved} />}
          {step === "invite" && <Invite from={{ bookingId: id, propertyId: lead.propertyId, name: lead.name, phone: lead.phone, email: lead.email, joiningOn: lead.date }} close={() => { setStep(undefined); full.reload(); }} />}
          {step === "archive" && <Confirm title={`Archive ${lead.name}?`} submit="Confirm archive" onClose={() => setStep(undefined)} onConfirm={async () => { await send("DELETE", `admin/records/bookings/${id}`); toast("Archived successfully"); changed(); close(); }}>It will leave the current list. Any held bed is released.</Confirm>}
          {typeof step === "object" && <Confirm title={`Refund ${inr(step.refund.amount)}?`} submit="Record refund" onClose={() => setStep(undefined)} onConfirm={async () => { await send("POST", `bookings/${id}/advances/${step.refund.id}/refund`); saved("Refund recorded"); }}>Record this after you have returned the money. It cannot be undone.</Confirm>}
          {advances.length > 0 && <Card title="Advances" level={3}><ul className="queue">{advances.map((a) => <li key={a.id}><div><strong>{inr(a.amount)}</strong><small>{day(a.paidOn)} · {a.method}{a.reference && ` · ${a.reference}`}</small></div>{a.status === "Held" ? <Button onClick={() => setStep({ refund: a })}>Refund</Button> : <Badge tone="neutral">{a.status}</Badge>}</li>)}</ul></Card>}
          <Card title="History" level={3}><Timeline events={events} /></Card>
          {management && lead.status !== "Checked in" && lead.status !== "Archived" && !step && <Button variant="link" onClick={() => setStep("archive")}>Archive this enquiry</Button>}
        </>;
      }}</Remote>
    </Dialog>
  );
}

function useFreeBeds(propertyId: number | null) {
  const rooms = useResource<FreeRoom[]>("bookings/free-beds" + query({ propertyId }));
  const [choice, setChoice] = useState("");
  const all = (rooms.data ?? []).flatMap((r) => r.beds.map((b) => ({ value: `${r.id}/${b.bed}`, label: `${r.property} · Room ${r.number} · ${b.label} · ${inr(b.rent)}`, room: r, bed: b })));
  return { rooms, options: all, chosen: all.find((o) => o.value === choice), choice, setChoice };
}

function Reserve({ lead, cancel, saved }: { lead: Lead; cancel: () => void; saved: (message: string) => void }) {
  const beds = useFreeBeds(lead.propertyId);
  return <Card title={lead.hold ? "Change the held bed" : "Reserve a bed"} level={3}><Remote resource={beds.rooms} rows={1}>{() => beds.options.length ? (
    <Form submit="Hold this bed" onCancel={cancel} onSubmit={async (v) => { const [roomId, bed] = v.bed.split("/").map(Number); await send("POST", `bookings/${lead.id}/reserve`, { roomId, bed, hours: Number(v.hours ?? 48) }); saved("Bed held"); }}>
      <SelectField label="Free bed" name="bed" placeholder="Select…" value={beds.choice} onChange={(e) => beds.setChoice(e.target.value)} options={beds.options} wide />
      {lead.status === "Confirmed" ? <p className="quiet wide">This booking is confirmed, so the bed is held until check-in.</p> : <SelectField label="Hold for" name="hours" defaultValue="48" options={[{ value: 6, label: "6 hours" }, { value: 24, label: "1 day" }, { value: 48, label: "2 days" }, { value: 72, label: "3 days" }, { value: 168, label: "1 week" }, { value: 720, label: "30 days" }]} hint="The bed is freed by itself unless you confirm the booking" />}
    </Form>) : <EmptyState icon="bed" title="No free beds here">Move this person to the waiting list and you are told when one suits them.</EmptyState>}</Remote></Card>;
}

function CheckIn({ lead, cancel, saved }: { lead: Lead; cancel: () => void; saved: (message: string) => void }) {
  const { owner } = useWorkspace();
  const beds = useFreeBeds(lead.propertyId);
  const [portal, setPortal] = useState(false);
  return <Card title="Check in" level={3}><Remote resource={beds.rooms} rows={1}>{() => (
    <Form submit="Confirm check-in" onCancel={cancel} onSubmit={async (v) => {
      const [roomId, bed] = v.bed ? v.bed.split("/").map(Number) : [null, null];
      const result = await send<Admitted>("POST", `bookings/${lead.id}/check-in`, { roomId, bed, joinedOn: v.joinedOn, rent: v.rent ? Number(v.rent) : null, deposit: Number(v.deposit), portalEnabled: portal, portalMethod: v.portalMethod || null, depositMethod: v.depositMethod || null });
      saved(`Checked in. ${loginNews(result) || "The first invoice has been created."}`);
    }}>
      <SelectField label="Bed" name="bed" optional={!!lead.hold} placeholder={lead.hold ? `Held: room ${lead.hold.room}, bed ${lead.hold.bed}` : "Select…"} value={beds.choice} onChange={(e) => beds.setChoice(e.target.value)} options={beds.options} wide />
      <TextField label="Joining date" name="joinedOn" type="date" max={today()} defaultValue={today()} />
      <TextField key={beds.choice} label="Monthly rent" name="rent" type="number" min={0} step="0.01" defaultValue={beds.chosen?.bed.rent ?? ""} optional hint="Blank uses the bed's rate" />
      <TextField label="Deposit (₹)" name="deposit" type="number" min={lead.advance} step="0.01" defaultValue={Math.max(lead.advance, beds.chosen?.room.deposit ?? 0)} hint={lead.advance ? `Includes the ${inr(lead.advance)} advance already paid` : undefined} />
      <DepositMethod />
      {owner && <PortalFields on={portal} onChange={setPortal} />}
    </Form>
  )}</Remote></Card>;
}

type Waiting = { id: number; name: string; phone: string; property: string | null; sharing: string; cooling: string; budget: number | null; since: string; matches: { roomId: number; property: string; room: string; free: number; rent: number }[] };
function WaitingList({ open }: { open: (id: number) => void }) {
  const { propertyId, revision } = useWorkspace();
  const list = useResource<Waiting[]>("bookings/waitlist" + query({ propertyId }));
  useReloadOn(revision, list.reload);
  return <Card title="Waiting list"><p className="quiet">First come, first served. A match is a free bed with the sharing, cooling and budget the person asked for.</p>
    <Remote resource={list}>{(people) => people.length ? <ul className="queue">{people.map((w) => (
      <li key={w.id}><div><strong>{w.name}</strong><small>{[w.property ?? "Any property", w.sharing, w.cooling, w.budget !== null && `up to ${inr(w.budget)}`, `waiting since ${day(w.since)}`].filter(Boolean).join(" · ")}</small>
        <span>{w.matches.length ? <><Badge tone="good">Bed available</Badge> {w.matches.map((m) => `${m.property} ${m.room} (${inr(m.rent)})`).join(", ")}</> : <Badge tone="neutral">No match yet</Badge>}</span></div><Button aria-label={`Open ${w.name}`} onClick={() => open(w.id)}>Open</Button></li>
    ))}</ul> : <EmptyState icon="users" title="Nobody is waiting" />}</Remote></Card>;
}

type ReportData = { from: string; to: string; leads: number; open: number; checkedIn: number; lost: number; conversion: number; averageDays: number | null; funnel: { stage: string; count: number }[]; sources: { name: string; leads: number; checkedIn: number; conversion: number }[]; reasons: { name: string; count: number }[] };
function Report() {
  const { propertyId, revision } = useWorkspace();
  const [range, setRange] = useState({ from: "", to: today() });
  const report = useResource<ReportData>(range.from && range.from > range.to ? null : "bookings/report" + query({ propertyId, ...range }));
  useReloadOn(revision, report.reload);
  return <>
    <div className="filters" role="group" aria-label="Reporting period"><span className="range"><label htmlFor="rf">Enquiries from</label><input id="rf" type="date" value={range.from || report.data?.from || ""} max={range.to} onChange={(e) => setRange({ ...range, from: e.target.value })} /><label htmlFor="rt">To</label><input id="rt" type="date" value={range.to} max={today()} onChange={(e) => setRange({ ...range, to: e.target.value || today() })} /></span></div>
    {range.from > range.to && <Alert>Choose a start date on or before the end date.</Alert>}
    <Remote resource={report}>{(r) => <>
      <Stats label="Conversion"><Stat label="Enquiries" value={r.leads} note={`${r.open} still open`} /><Stat label="Moved in" value={r.checkedIn} /><Stat label="Conversion" value={`${r.conversion}%`} /><Stat label="Did not convert" value={r.lost} /><Stat label="Average time to move in" value={r.averageDays === null ? "—" : plural(r.averageDays, "day")} /></Stats>
      <div className="grid two">
        <Card title="How far enquiries got">{r.leads ? <ul className="bars">{r.funnel.map((f) => <li key={f.stage}><div><strong>{f.stage === "New" ? "New enquiry" : f.stage}</strong><span>{f.count}</span></div><progress value={f.count} max={r.leads} aria-label={`${f.stage}: ${f.count} of ${r.leads}`} /></li>)}</ul> : <EmptyState icon="chart" title="No enquiries in this period" />}</Card>
        <Card title="Where they came from">{r.sources.length ? <div className="table-scroll"><table><caption className="sr-only">Enquiries by source</caption><thead><tr><th scope="col">Source</th><th scope="col" className="numeric">Enquiries</th><th scope="col" className="numeric">Moved in</th><th scope="col" className="numeric">Conversion</th></tr></thead><tbody>{r.sources.map((s) => <tr key={s.name}><td data-label="Source">{s.name}</td><td data-label="Enquiries" className="numeric">{s.leads}</td><td data-label="Moved in" className="numeric">{s.checkedIn}</td><td data-label="Conversion" className="numeric">{s.conversion}%</td></tr>)}</tbody></table></div> : <EmptyState icon="chart" title="Nothing to show yet" />}
          {r.reasons.length > 0 && <><h3>Why others did not join</h3><ul className="queue">{r.reasons.map((x) => <li key={x.name}><span>{x.name}</span><small>{x.count}</small></li>)}</ul></>}</Card>
      </div>
    </>}</Remote>
  </>;
}
