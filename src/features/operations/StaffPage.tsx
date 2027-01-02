import { useEffect, useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, inr, month, moment, paise, roleName, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Confirm, Details, Dialog, EmptyState, Form, Notice, PageHeader, Remote, SelectField, Tabs, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";
import { METHODS } from "../finance/common";
import { DAYS, useChoices, usePlace } from "./common";

type Person = { id: number; status: string; propertyId: number; property: string; name: string; designation: string; phone: string; salary: number; userId: number | null; shiftId: number | null; shift: string | null; daysOff: string; skills: string; email: string; emergencyContact: string; joinedOn: string | null; leftOn: string | null; open: number | null; away: string | null };
type Shift = { id: number; name: string; startsAt: string; endsAt: string; people: number };
const PARTS = ["People", "Attendance", "Leave", "Shifts", "Salaries"] as const;

export default function StaffPage() {
  const { entry, propertyId, revision, changed, go, owner } = useWorkspace();
  const [part, setPart] = useState<(typeof PARTS)[number]>(entry.status === "Leave" ? "Leave" : "People");
  const [edit, setEdit] = useState<Person | "new" | undefined>(entry.add ? "new" : undefined), [open, setOpen] = useState<Person>(), [gone, setGone] = useState<Person>();
  const toast = useToast();
  return <><PageHeader title="Staff" sub="Who works for you, when they are in, and what they are paid."><Button icon="chart" onClick={() => go("Operations reports", { status: "staff-tasks" })}>Performance</Button>{owner && <Button icon="settings" onClick={() => go("Staff access")}>Logins</Button>}<Button variant="primary" icon="plus" onClick={() => setEdit("new")}>Add new</Button></PageHeader>
    <Tabs label="View" options={PARTS} value={part} onChange={setPart} />
    {part === "People" && <DataTable<Person> path="team" label="Staff" icon="users" params={{ propertyId }} revision={revision} search="Search staff" filters={[{ key: "status", label: "Filter status", options: ["Active", "Inactive", "Archived"], all: "All current" }]} empty={{ title: "No staff yet" }}
      columns={[{ key: "name", label: "Name", render: (p) => <><strong>{p.name}</strong><small className="under">{p.designation}</small></> }, { key: "property", label: "Property" }, { key: "phone", label: "Phone" }, { key: "shift", label: "Shift" }, { key: "open", label: "Open tasks", numeric: true, render: (p) => p.open ?? "No login" }, { key: "away", label: "Today", render: (p) => p.away ? <Badge tone="warn">{p.away}</Badge> : "Working" }, { key: "salary", label: "Salary", numeric: true, render: (p) => inr(p.salary) }, { key: "status", label: "Status", render: (p) => <Badge>{p.status}</Badge> }]}
      actions={(p) => <><Button variant="link" onClick={() => setOpen(p)}>Details</Button>{p.status !== "Archived" && <><Button variant="link" onClick={() => setEdit(p)}>Edit</Button><Button variant="link" onClick={() => setGone(p)}>Archive</Button></>}</>} />}
    {part === "Attendance" && <Attendance />}{part === "Leave" && <Leave />}{part === "Shifts" && <Shifts />}{part === "Salaries" && <Salaries />}
    {edit && <PersonForm p={edit === "new" ? undefined : edit} close={() => setEdit(undefined)} done={() => { setEdit(undefined); changed(); toast("Saved successfully"); }} />}{open && <PersonDialog p={open} close={() => setOpen(undefined)} />}
    {gone && <Confirm id="editor" title={`Archive ${gone.name}?`} submit="Confirm archive" onClose={() => setGone(undefined)} onConfirm={async () => { await send("DELETE", `admin/records/staff/${gone.id}`); setGone(undefined); changed(); toast("Archived successfully"); }}>Attendance and salary history are kept.</Confirm>}</>;
}

function PersonForm({ p, close, done }: { p?: Person; close: () => void; done: () => void }) {
  const [place, field] = usePlace(p?.propertyId);
  const choices = useChoices(), accounts = useResource<{ id: number; name: string; role: string; linked: boolean }[]>(place ? `team/accounts?propertyId=${place}` : null).data ?? [], shifts = useResource<Shift[]>("team/shifts").data ?? [];
  const skills = [...new Set([...Object.keys(choices?.complaints ?? {}), ...(p?.skills ? p.skills.split(",") : [])])], off = p?.daysOff.split(",") ?? [], can = p?.skills.split(",") ?? [];
  return <Dialog id="editor" wide title={p ? `Edit ${p.name}` : "New staff member"} onClose={close}><Form submit="Save" onCancel={close} onSubmit={async (v) => { await send(p ? "PUT" : "POST", "team" + (p ? `/${p.id}` : ""), { propertyId: place, name: v.name, designation: v.designation, phone: v.phone, salary: Number(v.salary || 0), userId: v.userId ? Number(v.userId) : null, email: v.email || null, emergencyContact: v.emergencyContact || null, joinedOn: v.joinedOn || null, leftOn: v.leftOn || null, shiftId: v.shiftId ? Number(v.shiftId) : null, daysOff: DAYS.filter((d) => v[`off:${d}`]), skills: skills.filter((s) => v[`skill:${s}`]), isActive: p ? !!v.active : true }); done(); }}>
    <TextField label="Staff name" name="name" maxLength={150} defaultValue={p?.name} /><TextField label="Designation" name="designation" maxLength={100} defaultValue={p?.designation} />{field}<TextField label="Phone" name="phone" type="tel" maxLength={30} defaultValue={p?.phone} /><TextField label="Monthly salary" name="salary" type="number" min={0} step="0.01" defaultValue={p?.salary ?? ""} /><TextField label="Email" name="email" type="email" maxLength={256} defaultValue={p?.email} optional /><TextField label="Emergency contact" name="emergencyContact" maxLength={150} defaultValue={p?.emergencyContact} optional /><TextField label="Joined on" name="joinedOn" type="date" defaultValue={p?.joinedOn ?? ""} optional />
    <SelectField key={`u${accounts.length}`} label="Login" name="userId" optional placeholder="No login" defaultValue={p?.userId ?? ""} options={accounts.filter((a) => !a.linked || a.id === p?.userId).map((a) => ({ value: a.id, label: `${a.name}, ${roleName(a.role)}` }))} hint="Link it so that tasks, attendance and leave belong to this person." /><SelectField key={`s${shifts.length}`} label="Shift" name="shiftId" optional placeholder="No fixed shift" defaultValue={p?.shiftId ?? ""} options={shifts.map((s) => ({ value: s.id, label: `${s.name}, ${s.startsAt} to ${s.endsAt}` }))} />
    <fieldset className="checks across wide"><legend>Weekly off</legend>{DAYS.map((d) => <CheckField key={d} label={d} name={`off:${d}`} value="yes" defaultChecked={off.includes(d)} />)}</fieldset><fieldset className="checks across wide" key={`k${skills.length}`}><legend>Repairs this person can do</legend>{skills.map((s) => <CheckField key={s} label={s} name={`skill:${s}`} value="yes" defaultChecked={can.includes(s)} />)}<p className="quiet">New requests go to somebody who can do them and has the least open work.</p></fieldset>
    {p && <><TextField label="Left on" name="leftOn" type="date" defaultValue={p.leftOn ?? ""} optional /><div className="wide"><CheckField label="Works here now" name="active" value="yes" defaultChecked={p.status === "Active"} /></div></>}</Form></Dialog>;
}

function PersonDialog({ p, close }: { p: Person; close: () => void }) {
  const history = useResource<{ id: number; month: string; salary: number; additions: number; deductions: number; net: number; note: string; paidOn: string; status: string }[]>(`team/${p.id}/salaries`);
  return <Dialog id="editor" wide title={p.name} eyebrow={p.designation} onClose={close}><Details items={[["Status", <Badge key="s">{p.status}</Badge>], ["Property", p.property], ["Phone", p.phone], ["Email", p.email], ["Emergency contact", p.emergencyContact], ["Shift", p.shift], ["Weekly off", p.daysOff.replaceAll(",", ", ")], ["Can repair", p.skills.replaceAll(",", ", ")], ["Joined", day(p.joinedOn)], ["Salary", inr(p.salary)], ["Open tasks", p.open ?? "No login linked"]]} />
    <Card title="Salary payments" level={3}><Remote resource={history} rows={2}>{(all) => all.length ? <ul className="queue">{all.map((s) => <li key={s.id}><div><strong>{month(s.month)}, {inr(s.net)}</strong><small>{[`Paid ${day(s.paidOn)}`, s.additions && `${inr(s.additions)} added`, s.deductions && `${inr(s.deductions)} deducted`, s.note].filter(Boolean).join(" · ")}</small></div><Badge>{s.status === "Recorded" ? "Paid" : s.status}</Badge></li>)}</ul> : <p className="quiet">No salary has been recorded.</p>}</Remote></Card></Dialog>;
}

type Mark = { id: number; name: string; designation: string; shift: string | null; expected: string; status: string; inAt: string | null; outAt: string | null; note: string };
function Attendance() {
  const { propertyId } = useWorkspace();
  const [date, setDate] = useState(today());
  const sheet = useResource<Mark[]>("team/attendance" + query({ propertyId, date }));
  const [marks, setMarks] = useState<Record<number, string>>({});
  useEffect(() => setMarks({}), [date, propertyId]);
  const toast = useToast();
  return <><div className="tools"><label className="range">Day <input type="date" value={date} max={today()} onChange={(e) => e.target.value && setDate(e.target.value)} /></label></div><Remote resource={sheet}>{(all) => { if (!all.length) return <EmptyState icon="users" title="No staff here" />;
    const value = (m: Mark) => marks[m.id] ?? m.status, people = all.filter((m) => value(m)).map((m) => ({ staffId: m.id, status: value(m), note: m.note || null }));
    return <Form submit="Save attendance" disabled={!people.length} onSubmit={async () => { await send("PUT", "team/attendance", { date, people }); setMarks({}); sheet.reload(); toast("Attendance saved"); }} footer={<Button onClick={() => setMarks({ ...Object.fromEntries(all.filter((m) => !m.status && m.expected !== "Day off").map((m) => [m.id, m.expected === "On leave" ? "Leave" : "Present"])), ...marks })}>Fill in the rest</Button>}>
      <div className="table-scroll wide"><table><caption className="sr-only">Attendance</caption><thead><tr><th scope="col">Name</th><th scope="col">Expected</th><th scope="col">Arrived</th><th scope="col">Left</th><th scope="col">Attendance</th></tr></thead><tbody>{all.map((m) => <tr key={m.id}><td data-label="Name"><strong>{m.name}</strong><small className="under">{[m.designation, m.shift].filter(Boolean).join(", ")}</small></td><td data-label="Expected">{m.expected}</td><td data-label="Arrived">{m.inAt ? moment(m.inAt) : "—"}</td><td data-label="Left">{m.outAt ? moment(m.outAt) : "—"}</td><td data-label="Attendance"><select aria-label={`Attendance of ${m.name}`} value={value(m)} onChange={(e) => setMarks({ ...marks, [m.id]: e.target.value })}><option value="" disabled>Not marked</option>{["Present", "Half day", "Absent", "Leave"].map((s) => <option key={s}>{s}</option>)}</select></td></tr>)}</tbody></table></div></Form>; }}</Remote></>;
}

type Request = { id: number; staffId: number; name: string; fromOn: string; toOn: string; days: number; reason: string; status: string; answer: string; openTasks: number };
function Leave() {
  const { propertyId, revision, changed } = useWorkspace();
  const [chosen, setChosen] = useState<Request>();
  const toast = useToast();
  const decide = async (approve: boolean, note: string) => { await send("POST", `team/leave/${chosen!.id}/decision`, { approve, note: note || null }); setChosen(undefined); changed(); toast(approve ? "Leave approved" : "Leave rejected"); };
  const [answer, setAnswer] = useState("");
  return <><DataTable<Request> path="team/leave" label="Leave" icon="calendar" search={false} params={{ propertyId }} revision={revision} filters={[{ key: "status", label: "Filter status", options: ["Requested", "Approved", "Rejected", "Cancelled"], all: "All requests" }]} empty={{ title: "No leave requests" }}
    columns={[{ key: "name", label: "Name" }, { key: "fromOn", label: "From", render: (l) => day(l.fromOn) }, { key: "toOn", label: "To", render: (l) => day(l.toOn) }, { key: "days", label: "Days", numeric: true }, { key: "reason", label: "Reason" }, { key: "status", label: "Status", render: (l) => <Badge>{l.status}</Badge> }]} actions={(l) => l.status === "Requested" && <Button variant="link" onClick={() => { setAnswer(""); setChosen(l); }}>Answer</Button>} />
    {chosen && <Dialog id="editor" title={`Leave for ${chosen.name}`} onClose={() => setChosen(undefined)}><p>{day(chosen.fromOn)} to {day(chosen.toOn)}. {chosen.reason}</p>{chosen.openTasks > 0 && <Notice>{chosen.name} has {chosen.openTasks} open tasks. Give them to somebody else under Work.</Notice>}<TextField label="Note" value={answer} onChange={(e) => setAnswer(e.target.value)} maxLength={300} optional /><div className="actions"><Form className="bare" submit="Approve" onSubmit={() => decide(true, answer)} /><Form className="bare" submit="Reject" plain onSubmit={() => decide(false, answer)} /></div></Dialog>}</>;
}

function Shifts() {
  const shifts = useResource<Shift[]>("team/shifts");
  const [edit, setEdit] = useState<Shift | "new">();
  const toast = useToast(), s = edit === "new" ? undefined : edit;
  return <><div className="actions"><Button icon="plus" onClick={() => setEdit("new")}>New shift</Button></div><Remote resource={shifts}>{(all) => all.length ? <div className="grid three">{all.map((x) => <Card key={x.id} title={x.name} level={3} action={<Button variant="link" aria-label={`Edit ${x.name}`} onClick={() => setEdit(x)}>Edit</Button>}><p>{x.startsAt} to {x.endsAt}</p><p className="quiet">{x.people} {x.people === 1 ? "person" : "people"}</p></Card>)}</div> : <EmptyState icon="calendar" title="No shifts yet">Add one, then choose it for each person.</EmptyState>}</Remote>
    {edit && <Dialog id="editor" title={s ? `Edit ${s.name}` : "New shift"} onClose={() => setEdit(undefined)}><Form submit="Save" onCancel={() => setEdit(undefined)} onSubmit={async (v) => { await send(s ? "PUT" : "POST", "team/shifts" + (s ? `/${s.id}` : ""), { name: v.name, startsAt: v.startsAt, endsAt: v.endsAt }); setEdit(undefined); shifts.reload(); toast("Shift saved"); }}><TextField label="Name" name="name" maxLength={60} defaultValue={s?.name} /><TextField label="Starts" name="startsAt" type="time" defaultValue={s?.startsAt} /><TextField label="Ends" name="endsAt" type="time" defaultValue={s?.endsAt} hint="A night shift may end the next morning." /></Form></Dialog>}</>;
}

type Pay = { id: number; name: string; designation: string; salary: number; present: number; halfDays: number; absent: number; leave: number; paid: number | null; paidOn: string | null; additions: number; deductions: number; note: string | null; status: string };
function Salaries() {
  const { propertyId, revision, changed } = useWorkspace();
  const [shown, setShown] = useState(today().slice(0, 7)), [pay, setPay] = useState<Pay>();
  const list = useResource<Pay[]>("team/salaries" + query({ month: shown, propertyId }));
  useReloadOn(revision, list.reload);
  const toast = useToast();
  return <><div className="tools"><label className="range">Month <input type="month" value={shown} max={today().slice(0, 7)} onChange={(e) => e.target.value && setShown(e.target.value)} /></label></div><p className="quiet">You decide the additions and deductions. Attendance is shown to help, and nothing is deducted automatically.</p>
    <Remote resource={list}>{(all) => all.length ? <div className="table-scroll" role="region" aria-label="Salaries" tabIndex={0}><table><caption className="sr-only">Salaries for {month(shown)}</caption><thead><tr><th scope="col">Name</th><th scope="col">Attendance</th><th scope="col" className="numeric">Salary</th><th scope="col" className="numeric">Paid</th><th scope="col">Status</th><th scope="col">Actions</th></tr></thead><tbody>{all.map((p) => <tr key={p.id}><td data-label="Name"><strong>{p.name}</strong><small className="under">{p.designation}</small></td><td data-label="Attendance">{p.present} present, {p.halfDays} half, {p.absent} absent, {p.leave} leave</td><td data-label="Salary" className="numeric">{inr(p.salary)}</td><td data-label="Paid" className="numeric">{p.paid === null ? "—" : inr(p.paid)}</td><td data-label="Status"><Badge tone={p.status === "Not paid" ? "neutral" : undefined}>{p.status}</Badge></td><td data-label="Actions"><div className="row-actions">{p.status === "Not paid" && p.salary > 0 && <Button variant="link" aria-label={`Record salary for ${p.name}`} onClick={() => setPay(p)}>Record salary</Button>}</div></td></tr>)}</tbody></table></div> : <EmptyState icon="users" title="No staff here" />}</Remote>
    {pay && <PayDialog p={pay} month={shown} close={() => setPay(undefined)} done={(status) => { setPay(undefined); changed(); toast(status === "Awaiting approval" ? "Sent to the owner for approval" : "Salary recorded as an expense"); }} />}</>;
}
function PayDialog({ p, month: shown, close, done }: { p: Pay; month: string; close: () => void; done: (status?: string) => void }) {
  const [more, setMore] = useState(""), [less, setLess] = useState("");
  const net = (paise(p.salary) + paise(more || 0) - paise(less || 0)) / 100;
  return <Dialog id="editor" title={`Salary for ${p.name}`} eyebrow={month(shown)} onClose={close}><p>Record it after you have paid. It becomes one expense, and a month can be paid once.</p>{net <= 0 && <Alert>The amount to pay must be more than zero.</Alert>}<Form submit="Save" disabled={net <= 0} onCancel={close} onSubmit={async (v, _, key) => { const r = await send<{ status?: string }>("POST", `team/${p.id}/salaries`, { month: shown, method: v.method, additions: Number(more || 0), deductions: Number(less || 0), paidOn: v.paidOn, reference: v.reference || null, note: v.note || null }, key); done(r?.status); }}>
    <TextField label="Additions (₹)" type="number" min={0} step="0.01" value={more} onChange={(e) => setMore(e.target.value)} optional /><TextField label="Deductions (₹)" type="number" min={0} step="0.01" value={less} onChange={(e) => setLess(e.target.value)} optional /><SelectField label="Method" name="method" options={METHODS} placeholder="Select…" defaultValue="" /><TextField label="Paid on" name="paidOn" type="date" max={today()} defaultValue={today()} /><TextField label="Reference" name="reference" maxLength={200} optional /><TextField label="Note" name="note" maxLength={300} optional /><p className="total wide" aria-live="polite">{inr(p.salary)} salary. <strong>{inr(net)}</strong> to pay.</p></Form></Dialog>;
}
