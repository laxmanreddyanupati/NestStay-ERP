import { useRef, useState, type ReactNode } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, month, moment, plural, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, Details, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Column } from "../../ui/DataTable";
import { StaffHome } from "../admin/AdminPages";
import { lines, personLabel, Priority, RulesButton, useAssets, useChoices, usePageProperty, usePeople, usePlace, useRooms, useVendors } from "./common";
import { TicketDialog } from "./MaintenancePage";
import RecordsPage from "./RecordsPage";
import TaskDialog, { AssignForm, kindName, PlanFields, STATUS } from "./TaskDialog";

type Work = { id: number; module: string; status: string; propertyId: number | null; property: string | null; resident: string | null; room: string | null; title: string; category: string; dueAt: string; late: boolean; assigneeUserId: number | null; assigneeName: string; priority: string; steps: number; stepsDone: number };
type Summary = { today: number; upcoming: number; overdue: number; approval: number; unassigned: number; mine: number; byModule: { module: string; count: number }[]; visitors: number | null; lowStock: number | null };

const KINDS = ["complaints", "servicing", "housekeeping", "laundry", "tasks"].map((value) => ({ value, label: kindName(value) }));
const columns: Column<Work>[] = [
  { key: "title", label: "Task", render: (r) => <><strong>{r.title}</strong>{r.steps > 0 && <small className="under">{r.stepsDone} of {r.steps} steps done</small>}</> }, { key: "module", label: "Kind", render: (r) => kindName(r.module) },
  { key: "property", label: "Where", render: (r) => [r.property, r.room].filter(Boolean).join(", ") || "All properties" }, { key: "priority", label: "Priority", sort: true, render: (r) => <Priority>{r.priority}</Priority> },
  { key: "dueAt", label: "Due", sort: true, render: (r) => <span className={r.late ? "late" : undefined}>{moment(r.dueAt)}{r.late && " · late"}</span> }, { key: "assigneeName", label: "Assigned to", render: (r) => r.assigneeName || "Nobody yet" }, { key: "status", label: "Status", render: (r) => <Badge>{STATUS[r.status] ?? r.status}</Badge> },
];
// A request from a resident opens as the ticket it is; everything else opens as a task.
const OneTask = ({ row, close }: { row: Pick<Work, "id" | "module">; close: () => void }) => row.module === "complaints" ? <TicketDialog id={row.id} close={close} /> : <TaskDialog id={row.id} close={close} />;

const VIEWS = ["Today", "Upcoming", "Overdue", "To approve", "All open", "Finished"] as const;
const VIEW: Record<(typeof VIEWS)[number], string> = { Today: "today", Upcoming: "upcoming", Overdue: "overdue", "To approve": "approval", "All open": "open", Finished: "done" };

export function WorkPage() {
  const { propertyId, entry, revision, changed, go, management } = useWorkspace();
  const [view, setView] = useState<(typeof VIEWS)[number]>(entry.status === "Overdue" ? "Overdue" : entry.status === "Approval" ? "To approve" : "Today");
  const [chosen, setChosen] = useState<Work[]>([]);
  const [open, setOpen] = useState<Pick<Work, "id" | "module">>();
  const [step, setStep] = useState<"new" | "assign">();
  const summary = useResource<Summary>("work/summary" + query({ propertyId }));
  useReloadOn(revision, summary.reload);
  const toast = useToast();
  const places = new Set(chosen.map((r) => r.propertyId)), kinds = new Set(chosen.map((r) => r.module));
  const show = (next: (typeof VIEWS)[number]) => { setView(next); setChosen([]); };
  return <>
    <PageHeader title="Work" sub="Repairs, servicing, cleaning, laundry and other tasks in one list.">{<Button variant="primary" icon="plus" onClick={() => setStep("new")}>New task</Button>}</PageHeader>
    <Remote resource={summary} rows={1}>{(s) => <><Stats label="Work at a glance">
      <Stat label="Overdue" value={s.overdue} tone={s.overdue ? "warn" : undefined} /><Stat label="Due today" value={s.today} /><Stat label="Assigned to nobody" value={s.unassigned} tone={s.unassigned ? "warn" : undefined} /><Stat label="Waiting for approval" value={s.approval} />
      {s.visitors !== null && <Stat label="Visitors to approve" value={s.visitors} />}{s.lowStock !== null && <Stat label="Supplies running low" value={s.lowStock} tone={s.lowStock ? "warn" : undefined} />}</Stats>
      <div className="actions">{!!s.visitors && <Button icon="users" onClick={() => go("Visitors", { status: "waiting" })}>Answer visitors</Button>}{!!s.lowStock && <Button icon="box" onClick={() => go("Inventory", { status: "Low" })}>See low supplies</Button>}{management && <Button icon="meal" onClick={() => go("Kitchen")}>Food to prepare</Button>}</div></>}</Remote>
    <Tabs label="Work shown" options={VIEWS} value={view} onChange={show} />
    {chosen.length > 0 && <div className="selection" role="status"><strong>{plural(chosen.length, "task")} selected</strong><Button onClick={() => setStep("assign")}>Assign selected</Button><Button variant="link" onClick={() => setChosen([])}>Clear selection</Button></div>}
    <DataTable<Work> key={view} path="work" label="Work" params={{ propertyId, view: VIEW[view] }} revision={revision} icon="check" search="Search work" empty={{ title: view === "Overdue" ? "Nothing is overdue" : "Nothing here" }}
      columns={[...(view === "Finished" || view === "To approve" ? [] : [{ key: "pick", label: "Select", render: (r: Work) => <input type="checkbox" aria-label={`Select ${r.title}`} checked={chosen.some((c) => c.id === r.id)} onChange={(e) => setChosen(e.target.checked ? [...chosen, r] : chosen.filter((c) => c.id !== r.id))} /> }]), ...columns]}
      filters={[{ key: "module", label: "Filter kind", options: KINDS, all: "All kinds" }, { key: "priority", label: "Filter priority", options: ["Emergency", "High", "Medium", "Low"], all: "All priorities" }, { key: "assignee", label: "Filter staff", options: [{ value: "none", label: "Nobody yet" }, { value: "me", label: "Me" }, ...people(usePeople(propertyId, "tasks"))], all: "All staff" },
        { key: "status", label: "Filter status", options: ["Open", "Assigned", "Scheduled", "In progress", "Awaiting approval", "Reopened", "Requested", "Accepted", { value: "Collected", label: "Picked up" }, "Washing", "Ready", "Completed"] }]}
      actions={(r) => <Button variant="link" onClick={() => setOpen(r)}>Open</Button>} />
    {open && <OneTask row={open} close={() => setOpen(undefined)} />}
    {step === "new" && <NewTask close={() => setStep(undefined)} done={(id) => { setStep(undefined); changed(); toast("Task added"); setOpen({ id, module: "tasks" }); }} />}
    {step === "assign" && <Dialog id="editor" title={`Assign ${plural(chosen.length, "task")}`} onClose={() => setStep(undefined)}><p>Only people who work at the property and do this kind of work can take a task.</p>
      <AssignForm ids={chosen.map((r) => r.id)} propertyId={places.size === 1 ? chosen[0].propertyId : undefined} module={kinds.size === 1 ? chosen[0].module : "tasks"} close={() => setStep(undefined)} done={(message) => { setStep(undefined); setChosen([]); changed(); toast(message); }} /></Dialog>}
  </>;
}
const people = (all: { id: number; name: string }[]) => all.map((p) => ({ value: p.id, label: p.name }));

function NewTask({ close, done }: { close: () => void; done: (id: number) => void }) {
  const [place, field] = usePlace();
  const staff = usePeople(place, "tasks", place > 0);
  // Kept when a later step fails, so that trying again continues this task and does not add a second one.
  const begun = useRef<number>(undefined);
  return <Dialog id="editor" title="New task" onClose={close}><Form submit="Save" onCancel={close} onSubmit={async (v) => {
    const made = await send<{ id: number }>(begun.current ? "PUT" : "POST", `records/tasks${begun.current ? `/${begun.current}` : ""}`, { propertyId: place, data: { subject: v.subject, priority: v.priority, date: v.dueOn, ...(v.details ? { details: v.details } : {}) } });
    begun.current = made.id;
    await send("PUT", `work/${made.id}/plan`, { priority: v.priority, dueOn: v.dueOn, dueHour: Number(v.dueHour), checklist: lines(v.checklist), requiresPhoto: !!v.photo, requiresApproval: !!v.approval, estimatedCost: Number(v.estimatedCost || 0) });
    if (v.userId) await send("POST", "work/assign", { ids: [made.id], userId: Number(v.userId) });
    done(made.id);
  }}><TextField label="What has to be done" name="subject" maxLength={150} wide />{field}<SelectField label="Assign to" name="userId" optional placeholder="Nobody yet" options={staff.map((p) => ({ value: p.id, label: personLabel(p) }))} />
    <TextAreaField label="Details" name="details" maxLength={1000} optional /><PlanFields dueOn={today()} /></Form></Dialog>;
}

// ---- The signed-in person's own work ----

type Me = { linked: boolean; name: string; designation: string; shift: { name: string; startsAt: string; endsAt: string } | null; daysOff: string; attendance: { status: string; inAt: string | null; outAt: string | null } | null; leaves: { id: number; fromOn: string; toOn: string; reason: string; status: string; answer: string }[] };
const MINE = ["To do", "For my team", "Finished"] as const;

export function MyWorkPage() {
  const { revision } = useWorkspace();
  const [view, setView] = useState<(typeof MINE)[number]>("To do");
  const [open, setOpen] = useState<Pick<Work, "id" | "module">>();
  return <StaffHome>
    <Card title="Tasks" action={<Tabs label="Tasks shown" options={MINE} value={view} onChange={setView} />}>
      <DataTable<Work> key={view} path="work" label="Tasks" icon="check" revision={revision} search="Search tasks" initialSort={view === "To do" ? { key: "priority", dir: "asc" } : undefined} params={{ view: view === "Finished" ? "done" : "open", assignee: view === "For my team" ? undefined : "me" }} empty={{ title: view === "To do" ? "Nothing is assigned to you" : "Nothing here" }}
        columns={view === "For my team" ? columns : columns.filter((c) => c.key !== "assigneeName")} filters={[{ key: "priority", label: "Filter priority", options: ["Emergency", "High", "Medium", "Low"], all: "All priorities" }]} actions={(r) => <Button variant="link" onClick={() => setOpen(r)}>Open</Button>} /></Card>
    <MyDay />
    {open && <OneTask row={open} close={() => setOpen(undefined)} />}
  </StaffHome>;
}

function MyDay() {
  const me = useResource<Me>("my-work");
  const [asking, setAsking] = useState(false);
  const toast = useToast();
  const act = async (path: string, message: string) => { await send("POST", `my-work/${path}`); me.reload(); toast(message); };
  return <Card title="My attendance and leave"><Remote resource={me} rows={2}>{(m) => !m.linked ? <p className="quiet">Your manager has not linked this account to a staff profile yet. Attendance and leave appear here after that.</p> : <>
    <Details items={[["Shift", m.shift && `${m.shift.name}, ${m.shift.startsAt} to ${m.shift.endsAt}`], ["Weekly off", m.daysOff.replaceAll(",", ", ")], ["Today", m.attendance?.status ?? "Not marked"], ["Arrived", m.attendance?.inAt && moment(m.attendance.inAt)], ["Left", m.attendance?.outAt && moment(m.attendance.outAt)]]} />
    <div className="actions">{!m.attendance?.inAt && <Form className="bare" submit="Check in" onSubmit={() => act("check-in", "Checked in")} />}{m.attendance?.inAt && !m.attendance.outAt && <Form className="bare" submit="Check out" onSubmit={() => act("check-out", "Checked out")} />}{!asking && <Button icon="calendar" onClick={() => setAsking(true)}>Ask for leave</Button>}</div>
    {asking && <Form submit="Send request" onCancel={() => setAsking(false)} onSubmit={async (v) => { await send("POST", "my-work/leave", { fromOn: v.fromOn, toOn: v.toOn, reason: v.reason }); setAsking(false); me.reload(); toast("Leave requested"); }}><TextField label="First day" name="fromOn" type="date" min={today()} /><TextField label="Last day" name="toOn" type="date" min={today()} /><TextAreaField label="Reason" name="reason" maxLength={300} /></Form>}
    {m.leaves.length > 0 && <ul className="queue">{m.leaves.map((l) => <li key={l.id}><div><strong>{day(l.fromOn)}{l.toOn !== l.fromOn && ` to ${day(l.toOn)}`}</strong><small>{l.reason}{l.answer && ` · ${l.answer}`}</small></div><Badge>{l.status}</Badge>{l.status === "Requested" && <Button variant="link" onClick={() => void act(`leave/${l.id}/cancel`, "Request cancelled").catch((e: Error) => toast(e.message))}>Cancel request</Button>}</li>)}</ul>}
  </>}</Remote></Card>;
}

// ---- Recurring work ----

type Schedule = { id: number; propertyId: number; property: string; module: string; title: string; category: string; area: string; assetId: number | null; asset: string | null; roomId: number | null; room: string | null; everyRoom: boolean; frequency: string; interval: number; nextOn: string; lastOn: string | null; endsOn: string | null; leadDays: number; dueHour: number; priority: string; assigneeUserId: number | null; assignee: string | null; vendorId: number | null; checklist: string[]; estimatedCost: number; requiresPhoto: boolean; requiresApproval: boolean; professionalOnly: boolean; isActive: boolean };
const FREQUENCIES = ["Daily", "Weekly", "Monthly", "Quarterly", "Half-yearly", "Yearly"];
const often = (s: Pick<Schedule, "frequency" | "interval">) => (s.interval === 1 ? s.frequency : `${s.frequency}, every ${s.interval}`);

function Schedules({ module }: { module: string }) {
  const { propertyId, revision, changed, management } = useWorkspace();
  const [edit, setEdit] = useState<Schedule | "new" | "plan">();
  const toast = useToast();
  const done = (message: string) => { setEdit(undefined); changed(); toast(message); };
  const due = async () => { const r = await send<{ created: number }>("POST", "schedules/generate", { propertyId: propertyId ?? 0 }); done(r.created ? `${plural(r.created, "task")} created` : "Nothing is due now"); };
  return <>
    <div className="actions"><Button variant="primary" icon="plus" onClick={() => setEdit("new")}>New schedule</Button>{module === "housekeeping" && management && <Button icon="broom" onClick={() => setEdit("plan")}>Suggest a cleaning plan</Button>}<Form className="bare" submit="Create due tasks now" plain onSubmit={due} /></div>
    <p className="quiet">Tasks are created on their own when they are due.</p>
    <DataTable<Schedule> path="schedules" label="Schedules" params={{ module, propertyId }} revision={revision} icon="calendar" search="Search schedules" filters={[{ key: "status", label: "Filter status", options: ["Active", "Paused"], all: "Active and paused" }]} empty={{ title: "No schedules yet", hint: "Add one, and its tasks appear by themselves." }}
      columns={[{ key: "title", label: "Schedule", render: (s) => <><strong>{s.title}</strong><small className="under">{[s.asset, s.everyRoom ? "every room" : s.room && `room ${s.room}`, s.area, s.category].filter(Boolean).join(" · ")}</small></> }, { key: "property", label: "Property" }, { key: "frequency", label: "How often", render: often }, { key: "nextOn", label: "Next", render: (s) => day(s.nextOn) }, { key: "lastOn", label: "Last", render: (s) => day(s.lastOn) }, { key: "assignee", label: "Assigned to", render: (s) => s.assignee || "Whoever is free" }, { key: "isActive", label: "Status", render: (s) => <Badge tone={s.isActive ? "good" : "neutral"}>{s.isActive ? "Active" : "Paused"}</Badge> }]}
      actions={(s) => <><Button variant="link" onClick={() => setEdit(s)}>Edit</Button><Button variant="link" onClick={() => void send("POST", `schedules/${s.id}/active`, { on: !s.isActive }).then(() => done(s.isActive ? "Schedule paused" : "Schedule active again"), (e: Error) => toast(e.message))}>{s.isActive ? "Pause" : "Resume"}</Button></>} />
    {(edit === "new" || typeof edit === "object") && <ScheduleDialog module={module} s={typeof edit === "object" ? edit : undefined} close={() => setEdit(undefined)} done={done} />}
    {edit === "plan" && <CleaningPlan close={() => setEdit(undefined)} done={done} />}
  </>;
}

function CleaningPlan({ close, done }: { close: () => void; done: (message: string) => void }) {
  const [place, field] = usePlace();
  return <Dialog id="editor" title="Suggest a cleaning plan" onClose={close}><p>Adds daily and weekly schedules for the rooms, bathrooms, corridors and shared areas of this property. You can change or pause each one.</p><Form submit="Add schedules" onCancel={close} onSubmit={async () => { const r = await send<{ added: number }>("POST", "schedules/cleaning-plan", { propertyId: place }); done(r.added ? `${plural(r.added, "schedule")} added` : "This property already has these schedules"); }}>{field}</Form></Dialog>;
}

function ScheduleDialog({ module, s, close, done }: { module: string; s?: Schedule; close: () => void; done: (message: string) => void }) {
  const { management } = useWorkspace();
  const [place, field] = usePlace(s?.propertyId);
  const service = module === "servicing", cleaning = module === "housekeeping";
  const choices = useChoices(), staff = usePeople(place, module, place > 0), rooms = useRooms(place, cleaning), assets = useAssets(place, service), vendors = useVendors(place, service && management && place > 0);
  const [category, setCategory] = useState(s?.category ?? "");
  const [everyRoom, setEveryRoom] = useState(s?.everyRoom ?? false);
  const number = (v?: string) => (v ? Number(v) : null);
  return <Dialog id="editor" wide title={s ? `Edit ${s.title}` : service ? "New service schedule" : cleaning ? "New cleaning schedule" : "New schedule"} onClose={close}><Form submit="Save" onCancel={close} onSubmit={async (v) => {
    await send(s ? "PUT" : "POST", "schedules" + (s ? `/${s.id}` : ""), { module, propertyId: place, title: v.title, nextOn: v.dueOn, frequency: v.frequency, interval: Number(v.interval), category: v.category || null, area: v.area || null, assetId: number(v.assetId), roomId: number(v.roomId), everyRoom, endsOn: v.endsOn || null, leadDays: Number(v.leadDays || 0), dueHour: Number(v.dueHour), priority: v.priority, assigneeUserId: number(v.assigneeUserId), vendorId: number(v.vendorId), checklist: lines(v.checklist), estimatedCost: Number(v.estimatedCost || 0), requiresPhoto: !!v.photo, requiresApproval: !!v.approval, professionalOnly: !!v.professional });
    done("Schedule saved");
  }}>
    <TextField label="Title" name="title" maxLength={150} defaultValue={s?.title} wide placeholder={service ? "Clean the filters" : cleaning ? "Clean the corridor" : undefined} />{field}
    {service && <><SelectField label="Equipment" name="category" placeholder="Select…" value={category} onChange={(e) => setCategory(e.target.value)} options={choices?.assets ?? (category ? [category] : [])} /><SelectField key={`a${assets.length}`} label="Asset" name="assetId" optional placeholder="Not one asset" defaultValue={s?.assetId ?? ""} options={assets.map((a) => ({ value: a.id, label: `${a.code} ${a.name}` }))} /></>}
    {cleaning && <><SelectField label="Area" name="area" defaultValue={s?.area || "Room"} options={["Room", "Bathroom", "Corridor", "Common area"]} />{!everyRoom && <SelectField key={`r${rooms.length}`} label="Room" name="roomId" optional placeholder="Not one room" defaultValue={s?.roomId ?? ""} options={rooms.map((r) => ({ value: r.id, label: r.number }))} />}<div className="wide"><CheckField label="A separate task for every room" checked={everyRoom} onChange={(e) => setEveryRoom(e.target.checked)} /></div></>}
    <SelectField label="How often" name="frequency" options={FREQUENCIES} defaultValue={s?.frequency ?? (service ? "Quarterly" : "Daily")} /><TextField label="Repeat every" name="interval" type="number" min={1} max={12} defaultValue={s?.interval ?? 1} hint="2 with Weekly means every second week." />
    <SelectField key={`p${staff.length}`} label="Assign to" name="assigneeUserId" optional placeholder="Whoever is free" defaultValue={s?.assigneeUserId ?? ""} options={staff.map((p) => ({ value: p.id, label: personLabel(p) }))} />
    {service && management && <SelectField key={`v${vendors.length}`} label="Vendor" name="vendorId" optional placeholder="Our own staff" defaultValue={s?.vendorId ?? ""} options={vendors.map((v) => ({ value: v.id, label: v.name }))} />}
    <TextField label="Create the task this many days before" name="leadDays" type="number" min={0} max={60} defaultValue={s?.leadDays ?? 0} /><TextField label="Stop after" name="endsOn" type="date" defaultValue={s?.endsOn ?? ""} optional />
    <PlanFields priority={s?.priority} dueOn={s?.nextOn ?? today()} dueHour={s?.dueHour} checklist={s?.checklist} photo={s?.requiresPhoto} approval={s?.requiresApproval} cost={s?.estimatedCost} />
    {service && <div className="wide"><CheckField label="Only a licensed professional may do this" name="professional" value="yes" defaultChecked={s?.professionalOnly} hint="Use it for lifts, fire safety and electrical inspections. NestStay reminds you, but does not replace the inspection." /></div>}
  </Form></Dialog>;
}

// ---- Month view ----

type Day = { date: string; tasks: { id: number; status: string; title: string; room: string | null; assignee: string | null; late: boolean }[]; planned: string[] };
const shift = (value: string, by: number) => { const [y, m] = value.split("-").map(Number), d = new Date(Date.UTC(y, m - 1 + by, 1)); return d.toISOString().slice(0, 7); };
function WorkCalendar({ module }: { module: string }) {
  const { revision } = useWorkspace();
  const [place, pick] = usePageProperty();
  const [shown, setShown] = useState(today().slice(0, 7));
  const [chosen, setChosen] = useState<Day>();
  const [open, setOpen] = useState<number>();
  const days = new Date(Date.UTC(Number(shown.slice(0, 4)), Number(shown.slice(5)), 0)).getUTCDate(), before = (new Date(shown + "-01T12:00:00Z").getUTCDay() + 6) % 7;
  const plan = useResource<Day[]>(place ? "work/calendar" + query({ module, propertyId: place, from: `${shown}-01`, to: `${shown}-${days}` }) : null);
  useReloadOn(revision, plan.reload);
  const done = (d: Day) => d.tasks.filter((t) => t.status === "Completed").length;
  return <><div className="tools">{pick}<Button onClick={() => setShown(shift(shown, -1))} aria-label="Previous month">Previous</Button><strong aria-live="polite">{month(shown)}</strong><Button onClick={() => setShown(shift(shown, 1))} aria-label="Next month">Next</Button></div>
    {!place ? <EmptyState icon="building" title="No property yet" /> : <Remote resource={plan}>{(all) => <div className="calendar">{["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"].map((d) => <div className="weekday" key={d}>{d}</div>)}{Array.from({ length: before }, (_, i) => <div className="outside" key={"b" + i} />)}
      {all.map((d) => { const late = d.tasks.filter((t) => t.late).length; return <div key={d.date} className={d.tasks.length || d.planned.length ? undefined : "free"} aria-current={d.date === today() ? "date" : undefined}><time dateTime={d.date}>{Number(d.date.slice(8))}</time>
        {d.tasks.length > 0 && <button type="button" className={late ? "missed" : done(d) === d.tasks.length ? undefined : "expected"} onClick={() => setChosen(d)} aria-label={`${day(d.date)}, ${done(d)} of ${d.tasks.length} done${late ? `, ${late} late` : ""}`}>{done(d)} of {d.tasks.length} done</button>}
        {d.planned.length > 0 && <button type="button" className="planned" onClick={() => setChosen(d)} aria-label={`${day(d.date)}, ${d.planned.length} planned`}>{d.planned.length} planned</button>}</div>; })}
      {Array.from({ length: (7 - ((before + all.length) % 7)) % 7 }, (_, i) => <div className="outside" key={"a" + i} />)}</div>}</Remote>}
    {chosen && !open && <Dialog title={day(chosen.date)} onClose={() => setChosen(undefined)}><ul className="queue">{chosen.tasks.map((t) => <li key={t.id}><div><strong>{t.title}{t.room && `, room ${t.room}`}</strong><small>{t.assignee || "Nobody yet"}</small></div><Badge tone={t.late ? "danger" : undefined}>{t.late ? "Late" : t.status}</Badge><Button variant="link" aria-label={`Open ${t.title}`} onClick={() => setOpen(t.id)}>Open</Button></li>)}{chosen.planned.map((p, n) => <li key={"p" + n}><div><strong>{p}</strong><small>Created when it is due</small></div></li>)}</ul></Dialog>}
    {open && <TaskDialog id={open} close={() => { setOpen(undefined); setChosen(undefined); }} />}</>;
}

// ---- Pages for one kind of work ----

const PARTS = ["Tasks", "Calendar", "Schedules"] as const;
function Recurring({ module, title, sub, children }: { module: string; title: string; sub: string; children: (tabs: ReactNode) => ReactNode }) {
  const { user } = useWorkspace();
  const [part, setPart] = useState<(typeof PARTS)[number]>("Tasks");
  const planner = ["Owner", "Manager", "Warden"].includes(user.role);
  const tabs = <Tabs label="View" options={planner ? PARTS : PARTS.slice(0, 2)} value={part} onChange={setPart} />;
  return part === "Tasks" ? children(tabs) : <><PageHeader title={title} sub={sub}>{tabs}</PageHeader>{part === "Calendar" ? <WorkCalendar module={module} /> : <Schedules module={module} />}</>;
}
export const HousekeepingPage = () => <Recurring module="housekeeping" title="Housekeeping schedules" sub="Plan cleaning and confirm completion.">{(tabs) => <RecordsPage page="Housekeeping" header={tabs} details={(row, close) => <TaskDialog id={row.id} close={close} />} />}</Recurring>;
export const LaundryPage = () => <RecordsPage page="Laundry" header={<RulesButton part="laundry" />} details={(row, close) => <TaskDialog id={row.id} close={close} />} />;

export function ServicingPage() {
  const { propertyId, revision, entry } = useWorkspace();
  const [view, setView] = useState<"Open" | "Overdue" | "Finished">(entry.status === "Overdue" ? "Overdue" : "Open");
  const [open, setOpen] = useState<number>();
  return <Recurring module="servicing" title="Servicing" sub="Regular care for equipment, before it breaks.">{(tabs) => <><PageHeader title="Servicing" sub="Regular care for equipment, before it breaks.">{tabs}</PageHeader>
    <Tabs label="Services shown" options={["Open", "Overdue", "Finished"] as const} value={view} onChange={setView} />
    <DataTable<Work> key={view} path="work" label="Servicing" icon="calendar" revision={revision} search="Search servicing" params={{ propertyId, module: "servicing", view: view === "Finished" ? "done" : view.toLowerCase() }} empty={{ title: view === "Open" ? "No service is due" : "Nothing here", hint: view === "Open" ? "A service appears here when its schedule is due." : undefined }}
      columns={columns.filter((c) => c.key !== "module")} actions={(r) => <Button variant="link" onClick={() => setOpen(r.id)}>Open</Button>} />
    {open && <TaskDialog id={open} close={() => setOpen(undefined)} />}</>}</Recurring>;
}
