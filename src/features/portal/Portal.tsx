import { useState, type ReactNode } from "react";
import Shell, { Bell } from "../../app/Shell";
import { useBrand } from "../account/state";
import type { Page } from "../../app/workspace";
import { send, type SessionUser } from "../../lib/api";
import { reducePhoto } from "../../lib/image";
import { day, inr, rentLabel, title, today } from "../../lib/format";
import { usePrivateImage, useRefreshOnReturn, useResource } from "../../lib/hooks";
import { Badge, Button, Card, Details, EmptyState, Form, Icon, Notice, PageHeader, Remote, SelectField, Stat, Stats, TextAreaField, TextField, useToast, type IconName } from "../../ui";
import Security from "../auth/Security";
import { Photos } from "../operations/MaintenancePage";
import Documents from "../residents/Documents";
import ResidentAgreements from "../agreements/ResidentAgreements";
import { LaundryFields, MealWeek, RequestActions, sendLaundry, useOffered, type Extra } from "./ServicePages";
import { DepositCard, MeterCharges, MoneyPage, useDownload } from "./MoneyPages";

type Entry = Extra & { id: number; status: string; recordDate: string; dataJson: string; photos?: { id: number; fileName: string; stage?: string }[]; hasEmbeddedAttachment?: boolean };
type Payment = { id: number; amount: number; paidOn: string; method: string; reference: string };
type Invoice = { id: number; month: string; dueDate: string; amount: number; balance: number; paid: number; payments: Payment[] };
type Snapshot = {
  profile: { id: number; name: string; email: string | null; phone: string; organization: string; emergencyContact: string; joinedOn: string; status: string };
  room: { id: number; number: string; property: string; location: string; propertyId: number; capacity: number; isAc: boolean; bed: number; rent: number; rentPlan: string; facilities: string[]; occupiedBeds: number[] };
  invoices: Invoice[]; deposit: { collected: number; deductions: number; rentApplied: number; refund: number; ledger: { kind: string; amount: number; createdAt: string }[] };
  electricity: Entry[]; laundry: Entry[]; complaints: Entry[]; housekeeping: Entry[]; visitors: Entry[]; parcels: Entry[]; vacating: Entry[]; transfers: Entry[]; amenities: Entry[]; announcements: Entry[]; menu: Entry[];
};
type Props = { data: Snapshot; refresh: () => void; go: (page: string) => void };
const read = (e: Entry): Record<string, string> => { try { return JSON.parse(e.dataJson) ?? {}; } catch { return {}; } };

const PAGES: [string, IconName, string, string?][] = [
  ["Home", "grid", "My stay"], ["Services", "star", "My stay"], ["My Room & Bed", "bed", "My stay", "Your room and facilities"], ["My Profile", "users", "My stay"], ["My Documents", "file", "My stay", "Identity, agreement and other files"], ["Announcements", "megaphone", "My stay"],
  ["Rent & Payments", "card", "Money", "Balance, invoices and receipts"], ["Security Deposit", "shield", "Money"], ["Electricity Charges", "bolt", "Money", "Meter readings and charges"],
  ["Weekly Food Menu", "meal", "Daily life", "Confirm, skip and rate meals"], ["Laundry Requests", "shirt", "Daily life", "Pickup and delivery"], ["Housekeeping", "broom", "Daily life", "Room cleaning"], ["Visitor Requests", "users", "Daily life", "Visitor passes and parcels"], ["Amenities", "star", "Daily life", "Shared facilities"],
  ["Complaints", "wrench", "Requests", "Report and follow a problem"], ["Room Transfer Requests", "move", "Requests", "Ask for another bed"], ["Vacating Requests", "exit", "Requests", "Give notice"], ["Security", "shield", "Account"],
];
const pages: Page[] = PAGES.map(([name, icon, group]) => ({ name, icon, group, roles: "all" }));

export default function Portal({ user, onSignOut }: { user: SessionUser; onSignOut: () => void }) {
  const [page, setPage] = useState("Home");
  const snapshot = useResource<Snapshot>("resident/dashboard"), brand = useBrand(true, user.brand);
  useRefreshOnReturn(snapshot.reload);
  const go = (next: string) => { setPage(next); window.scrollTo(0, 0); };
  return (
    <Shell brand={brand.own && { name: brand.own.name, logo: brand.logo }} {...{ pages, page, open: go, name: user.name, email: user.email ?? user.phone ?? "", role: user.role, onSignOut }}
      tools={<><Bell revision={snapshot.data} go={(next) => go(PAGES.some(([p]) => p === next) ? next : "Home")} /><select className="page-picker" aria-label="Resident navigation" value={page} onChange={(e) => go(e.target.value)}>{PAGES.map(([p]) => <option key={p}>{p}</option>)}</select></>}>
      {page === "Security" ? <Security mfa={false} /> : <Remote resource={snapshot} rows={6}>{(data) => <Content page={page} data={data} refresh={snapshot.reload} go={go} />}</Remote>}
    </Shell>
  );
}

function Content({ page, ...p }: Props & { page: string }) {
  switch (page) {
    case "Home": return <Home {...p} />;
    case "Services": return <><PageHeader title="Services" sub="Everything you can do here." /><Services go={p.go} names={PAGES.filter((x) => x[3]).map((x) => x[0])} /></>;
    case "My Room & Bed": return <Room {...p} />;
    case "My Profile": return <><PageHeader title="My Profile" sub="Ask your property to correct any of this." /><Card><Details items={[["Name", p.data.profile.name], ["Email", p.data.profile.email], ["Phone", p.data.profile.phone], ["Organization", p.data.profile.organization], ["Emergency contact", p.data.profile.emergencyContact], ["Joined", day(p.data.profile.joinedOn)], ["Status", <Badge key="s">{p.data.profile.status}</Badge>]]} /></Card><ChangePhone refresh={p.refresh} /></>;
    case "My Documents": return <MyDocuments residentId={p.data.profile.id} />;
    case "Announcements": return <><PageHeader title="Announcements" />{p.data.announcements.length ? p.data.announcements.map((a) => { const d = read(a); return <Card key={a.id} title={d.subject} action={<small>{day(a.recordDate)}</small>}><p className="prose">{d.details}</p>{d.category && <Badge tone="neutral">{d.category}</Badge>}</Card>; }) : <EmptyState icon="megaphone" title="No announcements" />}</>;
    case "Rent & Payments": return <MoneyPage />;
    case "Security Deposit": return <><PageHeader title="Security Deposit" sub="Money your property holds for you and returns when you leave." /><DepositCard /></>;
    case "Electricity Charges": return <Electricity {...p} />;
    case "Weekly Food Menu": return <Menu {...p} />;
    case "Amenities": return <><PageHeader title="Amenities" />{p.data.amenities.length ? <div className="grid three">{p.data.amenities.map((a) => { const d = read(a); return <Card key={a.id} title={d.name} action={<Badge>{a.status}</Badge>}><Picture kind="Amenity" target={a.id} alt={d.name} /><p>{d.location}</p><p className="quiet">{d.details}</p></Card>; })}</div> : <EmptyState icon="star" title="No amenities listed for your property" />}</>;
    case "Room Transfer Requests": return <Transfers {...p} />;
    default: return <Requests key={page} page={page} {...p} />;
  }
}

function MyDocuments({ residentId }: { residentId: number }) {
  const [revision, setRevision] = useState(0);
  const changed = () => setRevision((r) => r + 1);
  return <><PageHeader title="My Documents" sub="Your agreement, your identity check and your files." /><ResidentAgreements key={"a" + revision} refresh={() => {}} /><Card title="My files"><Documents residentId={residentId} staff={false} onChanged={changed} /></Card></>;
}

// The number changes only after a code sent to the new one is entered.
function ChangePhone({ refresh }: { refresh: () => void }) {
  const [sent, setSent] = useState<{ message: string; developmentCode: string | null }>();
  const toast = useToast();
  return <Card title="Change mobile number"><p className="quiet">You can sign in with this number, so we send a code to the new one first.</p>{sent ? <>
    <Notice>{sent.message}</Notice>{sent.developmentCode && <p className="dev-code">Development code: <strong>{sent.developmentCode}</strong></p>}
    <Form className="inline" submit="Confirm number" onCancel={() => setSent(undefined)} onSubmit={async (v) => { await send("POST", "resident/phone/verify", { code: v.code }); toast("Mobile number changed"); setSent(undefined); refresh(); }}><TextField label="6 digit code" name="code" inputMode="numeric" autoComplete="one-time-code" maxLength={6} /></Form>
  </> : <Form className="inline" submit="Send code" onSubmit={async (v) => { setSent(await send("POST", "resident/phone", { phone: v.phone })); }}><TextField label="New mobile number" name="phone" type="tel" autoComplete="tel" maxLength={30} /></Form>}</Card>;
}

function Services({ names, go }: { names: string[]; go: (page: string) => void }) {
  return <div className="services">{PAGES.filter(([n]) => names.includes(n)).map(([n, icon, , sub]) => <button type="button" key={n} onClick={() => go(n)}><span><Icon name={icon} size={22} /></span><strong>{n}</strong><small>{sub}</small></button>)}</div>;
}

function Home({ data, go }: Props) {
  const due = data.invoices.reduce((s, i) => s + i.balance, 0), late = data.invoices.filter((i) => i.balance > 0 && i.dueDate < today()).length;
  const open = [...data.complaints, ...data.laundry, ...data.housekeeping].filter((e) => !["Closed", "Resolved", "Delivered", "Completed", "Cancelled", "Archived"].includes(e.status)).length;
  const waiting = [...data.complaints.filter((e) => e.status === "Resolved").map((e) => ({ e, page: "Complaints", text: "Marked as resolved. Is it fixed?" })), ...data.visitors.filter((e) => e.status === "Requested" && e.visit?.askHost).map((e) => ({ e, page: "Visitor Requests", text: "At the gate and asks for you" }))];
  return (
    <>
      <PageHeader title={`Hello, ${data.profile.name.split(" ")[0]}`} sub={`${data.room.property} · Room ${data.room.number} · Bed ${data.room.bed}`} />
      <Stats label="My stay at a glance">
        <Stat label="Outstanding rent" value={inr(due)} note={due ? (late ? `${late} overdue` : "not yet overdue") : "All paid"} tone={late ? "warn" : undefined} /><Stat label="Security deposit" value={inr(data.deposit.collected)} note="held by your property" /><Stat label="Open requests" value={open} />
      </Stats>
      {waiting.length > 0 && <Card title="Waiting for your answer"><ul className="queue">{waiting.map(({ e, page, text }) => <li key={e.id}><div><strong>{read(e).subject || read(e).name}</strong><small>{text}</small></div><Button onClick={() => go(page)} aria-label={`Answer ${read(e).subject || read(e).name}`}>Answer</Button></li>)}</ul></Card>}
      {data.announcements[0] && <Card title={read(data.announcements[0]).subject} action={<Button variant="link" onClick={() => go("Announcements")}>All announcements</Button>}><p className="prose">{read(data.announcements[0]).details}</p></Card>}
      <h2>How can we help?</h2>
      <Services go={go} names={["Rent & Payments", "Complaints", "Weekly Food Menu", "Laundry Requests", "Visitor Requests", "My Documents"]} />
      <Button variant="link" onClick={() => go("Services")}>View all services</Button>
    </>
  );
}

type PhotoRow = { id: number; kind: string; targetId: number | null; caption: string };
function Picture({ kind, target, alt }: { kind: string; target?: number; alt: string }) {
  const list = useResource<PhotoRow[]>("property-photos");
  const photo = list.data?.find((p) => p.kind === kind && (target === undefined || p.targetId === target));
  const url = usePrivateImage(photo ? `property-photos/${photo.id}` : null);
  return url ? <img className="picture" src={url} alt={photo?.caption || alt} /> : null;
}

function Room({ data: { room } }: Props) {
  return <><PageHeader title="My Room & Bed" /><div className="grid two"><Card title={`Room ${room.number}, bed ${room.bed}`}><Picture kind="Room" target={room.id} alt="Your room" /><Details items={[["Property", room.property], ["Address", room.location], [rentLabel(room.rentPlan), inr(room.rent)], ["Sharing", room.capacity === 1 ? "Single" : `${room.capacity} beds, ${room.occupiedBeds.length} occupied`], ["Cooling", room.isAc ? "AC" : "Non-AC"]]} /></Card>
    <Card title="Facilities">{room.facilities.length ? <ul className="tags">{room.facilities.map((f) => <li key={f}>{f}</li>)}</ul> : <EmptyState icon="bed" title="No facilities are listed for this room" />}<Picture kind="Property" alt="Your building" /></Card></div></>;
}

function Electricity({ data }: Props) {
  const rows = data.electricity.map((e) => { const d = read(e), units = Number(d.current) - Number(d.previous); return { e, d, units, charge: units * Number(d.rate), on: d.date || e.recordDate }; }).sort((a, b) => b.on.localeCompare(a.on));
  const max = Math.max(1, ...rows.map((r) => r.units));
  return <><PageHeader title="Electricity Charges" /><MeterCharges legacy={rows.length > 0 && <Card title="Meter readings"><ul className="bars">{rows.map((r) => <li key={r.e.id}><div><strong>{day(r.on)}</strong><Badge>{r.e.status}</Badge></div><progress value={r.units} max={max} aria-label={`${r.units} kilowatt hours`} /><small>{r.units} kWh used · {r.d.previous} kWh to {r.d.current} kWh · {inr(r.charge)} at {inr(r.d.rate)} per kWh</small></li>)}</ul></Card>} /></>;
}

function Menu({ data, refresh }: Props) {
  const toast = useToast();
  const week = new Date().toLocaleDateString("en-US", { weekday: "long", timeZone: "Asia/Kolkata" });
  return <><PageHeader title="Weekly Food Menu" /><MealWeek /><h2>Full menu</h2>{data.menu.length ? <div className="grid two">{data.menu.map((item) => { const d = read(item); return (
    <Card key={item.id} title={d.date ? day(d.date) : d.day || day(item.recordDate)} action={d.day === week ? <Badge tone="good">Today</Badge> : undefined}><Picture kind="Menu" target={item.id} alt="Menu" />
      <ul className="queue">{["breakfast", "lunch", "snacks", "dinner"].filter((meal) => d[meal] || d[meal + "NonVeg"]).map((meal) => <li key={meal}><div><strong>{title(meal)}{d[meal + "Time"] ? ` · ${d[meal + "Time"]}` : ""}</strong><small>{[d[meal], d[meal + "NonVeg"] && `non-veg: ${d[meal + "NonVeg"]}`].filter(Boolean).join("; ")}</small></div></li>)}</ul>
      <Form className="inline" submit="Submit rating" onSubmit={async (v) => { await send("POST", "resident/ratings", { menuId: item.id, meal: v.meal, stars: Number(v.stars), comment: v.comment || null }); toast("Thank you. Your rating was recorded."); refresh(); }}>
        <SelectField label="Meal" name="meal" options={["breakfast", "lunch", "snacks", "dinner"].filter((m) => d[m]).map((m) => ({ value: m, label: title(m) }))} /><SelectField label="Stars" name="stars" options={["5", "4", "3", "2", "1"]} /><TextField label="Comment" name="comment" maxLength={300} optional />
      </Form></Card>); })}</div> : <EmptyState icon="meal" title="No menu has been published yet" />}</>;
}

function Transfers({ data, refresh }: Props) {
  const rooms = useResource<{ id: number; property: string; number: string; rent: number; available: number }[]>("resident/transfer-rooms");
  const [room, setRoom] = useState("");
  const beds = useResource<number[]>(room ? `resident/transfer-rooms/${room}/free-beds` : null);
  const toast = useToast();
  const waiting = data.transfers.some((t) => t.status === "Requested");
  return <><PageHeader title="Room Transfer Requests" sub="Your property reviews each request. Rent changes to the new room's rate." />
    <Card title="Ask to move">{waiting ? <Notice>Your request is waiting for review.</Notice> : <Remote resource={rooms} rows={2}>{(list) => { const free = list.filter((r) => r.available > 0); return free.length ? (
      <Form submit="Request transfer" onSubmit={async (v) => { await send("POST", "resident/transfer-requests", { roomId: Number(v.roomId), bed: Number(v.bed), reason: v.reason }); setRoom(""); toast("Request submitted"); refresh(); }}>
        <SelectField label="Room" name="roomId" placeholder="Select…" value={room} onChange={(e) => setRoom(e.target.value)} options={free.map((r) => ({ value: r.id, label: `${r.property} · ${r.number} · ${inr(r.rent)}` }))} />
        <SelectField key={room} label="Bed" name="bed" placeholder={room ? "Select…" : "Choose a room first"} disabled={!room} defaultValue="" options={(beds.data ?? []).map((b) => ({ value: b, label: String(b) }))} hint={beds.error || undefined} />
        <TextAreaField label="Reason" name="reason" maxLength={500} />
      </Form>) : <EmptyState icon="bed" title="No free beds right now" />; }}</Remote>}</Card>
    <History rows={data.transfers} module="transfers" /></>;
}

const steps: Record<string, string[]> = { laundry: ["Requested", "Accepted", "Collected", "Washing", "Ready", "Delivered"], housekeeping: ["Scheduled", "In progress", "Completed"], complaints: ["Open", "Assigned", "In progress", "Resolved", "Closed"], visitors: ["Requested", "Approved", "Checked in", "Checked out"], parcels: ["Received", "Collected"], vacating: ["Requested", "Approved"], transfers: ["Requested", "Scheduled", "Completed"] };
function History({ rows, module, refresh, heading = "Your requests" }: { rows: Entry[]; module: string; refresh?: () => void; heading?: string }) {
  const shown = (status: string) => (module === "laundry" && status === "Collected" ? "Picked up" : status);
  const [save, error] = useDownload();
  return (
    <Card title={heading}>
      {error}
      {rows.length ? <ul className="requests">{rows.map((row) => {
        const d = read(row), at = steps[module].indexOf(module === "transfers" && row.status === "Approved" ? "Completed" : row.status);
        return (
          <li key={row.id}>
            <div className="card-head"><strong>{d.subject || d.name || d.courier || d.reason || (module === "vacating" ? "Checkout notice" : "Request")}</strong><Badge>{shown(row.status)}</Badge></div>
            <small>{[day(d.date || row.recordDate), d.category, d.subcategory, d.priority && `${d.priority} priority`, row.ticket?.assigneeName ? `with ${row.ticket.assigneeName}` : d.assignee && d.assignee !== "Unassigned" && `with ${d.assignee}`, row.laundry?.pieces && `${row.laundry.pieces} pieces`, row.laundry?.charge && inr(row.laundry.charge), row.visit?.purpose, d.receivedBy && `received by ${d.receivedBy}`].filter(Boolean).join(" · ")}</small>
            {d.details && <p className="prose">{d.details}</p>}
            {at >= 0 && <ol className="steps" aria-label="Progress">{steps[module].map((s, i) => <li key={s} data-done={i <= at} aria-current={i === at ? "step" : undefined}>{shown(s)}</li>)}</ol>}
            {module === "complaints" && <Photos base={`resident/complaints/${row.id}/photos`} photos={(row.photos ?? []).map((p) => ({ ...p, contentType: p.fileName.endsWith(".pdf") ? "application/pdf" : "image/jpeg" }))} upload={!["Resolved", "Closed", "Archived"].includes(row.status)} done={refresh ?? (() => {})} />}
            {refresh && ["complaints", "laundry", "housekeeping", "visitors"].includes(module) && <RequestActions id={row.id} module={module} status={row.status} name={d.subject || d.name || "this request"} extra={row} done={refresh} />}
            {row.hasEmbeddedAttachment && <Button icon="file" onClick={() => save(`resident/complaints/${row.id}/attachment`, "attachment")}>Download attachment</Button>}
          </li>
        );
      })}</ul> : <EmptyState title="Nothing here yet" />}
    </Card>
  );
}

const forms: Record<string, { module: "laundry" | "housekeeping" | "complaints" | "visitors" | "vacating"; heading: string; sub: string; date?: string; subject?: string }> = {
  "Laundry Requests": { module: "laundry", heading: "Schedule a pickup", sub: "Track each load from pickup to delivery.", date: "Pickup date" }, Housekeeping: { module: "housekeeping", heading: "Schedule cleaning", sub: "Ask for your room to be cleaned.", date: "Service date", subject: "What needs cleaning" },
  Complaints: { module: "complaints", heading: "Report a problem", sub: "Add a photo so the right person comes prepared.", subject: "Issue" }, "Visitor Requests": { module: "visitors", heading: "Register a visitor", sub: "Send the pass to your visitor. The gate checks it.", date: "Visit date" }, "Vacating Requests": { module: "vacating", heading: "Give notice", sub: "Your deposit is settled on the day you leave.", date: "Checkout date" },
};
function Requests({ page, data, refresh }: Props & { page: string }) {
  const f = forms[page];
  const [category, setCategory] = useState("Electrical");
  const offered = useOffered().data;
  const toast = useToast();
  const rows = data[f.module], noticeGiven = f.module === "vacating" && rows.some((r) => ["Requested", "Approved"].includes(r.status));
  async function submit(v: Record<string, string>, form: FormData) {
    const { file: _, ...rest } = v, fields = Object.fromEntries(Object.entries(rest).filter(([, x]) => x !== ""));
    const created = f.module === "laundry" ? await sendLaundry(v, offered!.laundry) : await send<{ id: number }>("POST", `resident/requests/${f.module}`, { data: f.module === "complaints" ? { ...fields, category } : fields });
    const photo = form.get("file");
    let message = "Request submitted";
    if (photo instanceof File && photo.size) {
      const upload = new FormData();
      upload.append("file", photo);
      await reducePhoto(upload);
      // The request itself is already saved, so a photo problem must not look like the whole thing failed.
      await send("POST", `resident/complaints/${created.id}/photos`, upload).catch((e) => { message = `Request submitted, but the photo was not added: ${e.message}`; });
    }
    toast(message);
    refresh();
  }
  let extra: ReactNode = null;
  if (f.module === "visitors") extra = <History rows={data.parcels} module="parcels" heading="Parcel deliveries" />;
  if (f.module === "vacating") extra = <DepositCard />;
  return (
    <>
      <PageHeader title={page} sub={f.sub} />
      <Card title={f.heading}>
        {noticeGiven ? <><Notice>You have given notice. {rows.some((r) => r.status === "Requested") ? "You can withdraw it until your property approves it." : "Contact your property to change it."}</Notice>{rows.some((r) => r.status === "Requested") && <Form submit="Withdraw notice" onSubmit={async () => { await send("POST", "resident/notice/withdraw"); toast("Notice withdrawn"); refresh(); }} />}</> : (
          <Form className="rs-form" submit="Submit request" disabled={f.module === "laundry" && !offered} onSubmit={submit}>
            {f.module === "complaints" && <div className="field wide"><span className="label" id="category">Category</span><div className="chips" role="group" aria-labelledby="category">{Object.keys(offered?.complaints ?? {}).map((c) => <button type="button" className="chip" key={c} aria-pressed={c === category} onClick={() => setCategory(c)}>{c}</button>)}</div></div>}
            {f.module === "complaints" && <SelectField key={category} label="Kind of problem" name="subcategory" placeholder="Not sure" defaultValue="" options={offered?.complaints[category] ?? []} optional />}
            {f.module === "laundry" && offered && <LaundryFields offered={offered.laundry} />}
            {f.subject && <TextField label={f.subject} name="subject" maxLength={180} />}
            {f.module === "visitors" && <><TextField label="Visitor name" name="name" maxLength={180} /><TextField label="Visitor phone" name="phone" type="tel" maxLength={30} /><TextField label="Purpose" name="purpose" maxLength={200} optional />{offered && <p className="quiet wide">Visitors may come from {offered.visits.opensAt} to {offered.visits.closesAt}.{offered.visits.managerApproval && " Your property approves each visit first."}</p>}</>}
            {f.module === "complaints" && <><SelectField label="Priority" name="priority" options={[{ value: "Low", label: "Low" }, { value: "Medium", label: "Medium" }, { value: "High", label: "High" }, { value: "Emergency", label: "Emergency, somebody could be hurt" }]} defaultValue="Medium" />{!!offered?.assets.length && <SelectField label="About" name="assetId" placeholder="Something else" defaultValue="" options={offered.assets.map((a) => ({ value: a.id, label: `${a.name} (${a.code})` }))} optional />}</>}
            {f.date && <TextField label={f.date} name="date" type="date" min={today()} />}
            {f.module !== "visitors" && <TextAreaField label={f.module === "vacating" ? "Reason" : "Details"} name="details" maxLength={f.module === "laundry" ? 300 : 500} optional={f.module === "laundry"} />}
            {f.module === "complaints" && <TextField label="Photo" name="file" type="file" accept="image/jpeg,image/png" hint="JPG or PNG. Large photos are made smaller first" optional wide />}
          </Form>
        )}
      </Card>
      <History rows={rows} module={f.module} refresh={refresh} />
      {extra}
    </>
  );
}
