import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send, type Paged } from "../../lib/api";
import { inr, plural } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, CheckField, Confirm, Dialog, EmptyState, Form, Icon, Notice, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast, type Values } from "../../ui";
import { CopyLink } from "../stays/common";

type Faq = { question: string; answer: string };
type Setup = {
  id: number; name: string; gender: string; slug: string | null; suggestedSlug: string; isPublished: boolean; description: string; phone: string; email: string; whatsApp: string; address: string; city: string; state: string; pincode: string; mapUrl: string; amenities: string; checkInTime: string; checkOutTime: string; noticeDays: number;
  depositPolicy: string; depositMonths: number; rentDueDay: number | null; prorateFirstMonth: boolean; visitorPolicy: string; houseRules: string; food: string; faqs: Faq[]; managerUserId: number | null; manager: string | null; rooms: number; steps: { name: string; done: boolean }[]; progress: number;
};
const STEPS = ["Basics", "Contact", "Policies", "Amenities", "Rooms", "Photos", "Public page"];
export const siteUrl = (slug: string) => `${location.origin}${location.pathname}#/stay/${slug}`;

// The guided setup. Each step saves by itself, so it can be left and picked up again at any point.
export function SetupWizard({ id, start, close }: { id: number; start?: string; close: () => void }) {
  const { owner, changed, reloadProperties, go } = useWorkspace();
  const setup = useResource<Setup>(`properties/${id}`);
  const [chosen, setStep] = useState(start);
  const toast = useToast();
  return <Dialog id="setup" title={`Set up ${setup.data?.name ?? "property"}`} onClose={close} wide><Remote resource={setup} rows={5}>{(p) => {
    const step = chosen ?? p.steps.find((s) => !s.done)?.name ?? "Basics";
    const next = () => setStep(STEPS[Math.min(STEPS.indexOf(step) + 1, STEPS.length - 1)]);
    const save = async (values: Record<string, unknown>, stay = false) => { await send("PUT", `properties/${id}/profile`, values); toast("Saved"); setup.reload(); changed(); reloadProperties(); if (!stay) next(); };
    const last = step === STEPS.at(-1);
    return <>
      <div><progress value={p.progress} max={100} aria-label={`${p.progress}% set up`} /><p className="quiet">{p.progress === 100 ? "Everything is set up." : `${p.steps.filter((s) => s.done).length} of ${p.steps.length} steps done. You can leave and continue later.`}</p></div>
      <div className="wizard-steps" role="group" aria-label="Setup steps">{p.steps.map((s) => <button type="button" key={s.name} aria-current={s.name === step ? "step" : undefined} onClick={() => setStep(s.name)}>{s.done && <Icon name="check" size={14} />}{s.name}{s.done && <span className="sr-only">, done</span>}</button>)}</div>
      {step === "Basics" && <Form key="b" submit="Save and continue" onSubmit={(v) => save({ description: v.description })}><TextAreaField label="Describe your property" name="description" maxLength={3000} rows={6} defaultValue={p.description} hint="What makes it a good place to live? This opens your public page." /></Form>}
      {step === "Contact" && <Contact p={p} owner={owner} save={save} />}
      {step === "Policies" && <Form key="p" submit="Save and continue" onSubmit={(v) => save({ checkInTime: v.checkInTime, checkOutTime: v.checkOutTime, noticeDays: Number(v.noticeDays), depositMonths: Number(v.depositMonths), depositPolicy: v.depositPolicy, rentDueDay: Number(v.rentDueDay), prorateFirstMonth: v.prorateFirstMonth === "on", visitorPolicy: v.visitorPolicy, houseRules: v.houseRules })}>
        <TextField label="Check-in from" name="checkInTime" type="time" defaultValue={p.checkInTime || "10:00"} /><TextField label="Check-out by" name="checkOutTime" type="time" defaultValue={p.checkOutTime || "11:00"} /><TextField label="Notice period (days)" name="noticeDays" type="number" min={0} max={180} defaultValue={p.noticeDays} />
        <TextField label="Deposit (months of rent)" name="depositMonths" type="number" min={0} max={12} defaultValue={p.depositMonths} hint="Used when a room has no deposit of its own" /><SelectField label="Rent due on" name="rentDueDay" defaultValue={p.rentDueDay ?? 0} options={[{ value: 0, label: "The workspace's usual day" }, ...Array.from({ length: 28 }, (_, i) => ({ value: i + 1, label: `Day ${i + 1}` }))]} hint="For scheduled invoices" />
        <CheckField label="Charge part of the first month" name="prorateFirstMonth" defaultChecked={p.prorateFirstMonth} hint="From the joining day to the end of that month" />
        <TextAreaField label="Deposit policy" name="depositPolicy" maxLength={1000} defaultValue={p.depositPolicy} /><TextAreaField label="Visitor policy" name="visitorPolicy" maxLength={1000} defaultValue={p.visitorPolicy} optional /><TextAreaField label="House rules" name="houseRules" maxLength={3000} defaultValue={p.houseRules} optional />
      </Form>}
      {step === "Amenities" && <Form key="a" submit="Save and continue" onSubmit={(v) => save({ amenities: v.amenities, food: v.food })}><TextAreaField label="Amenities" name="amenities" maxLength={1000} defaultValue={p.amenities} placeholder="Wi-Fi, Power backup, Lift, Laundry" hint="Separate with commas" /><SelectField label="Food" name="food" placeholder="Select…" defaultValue={p.food} options={["Not available", "Breakfast only", "Breakfast and dinner", "All meals"]} /></Form>}
      {step === "Rooms" && <>{p.rooms > 0 && <Notice>{plural(p.rooms, "room")} added. You can add more here, or edit them under Rooms.</Notice>}{owner ? <BulkForm propertyId={id} only="rooms" done={() => { setup.reload(); changed(); next(); }} /> : <p>Your owner can add rooms.</p>}<Button variant="link" onClick={next}>Skip for now</Button></>}
      {step === "Photos" && <><p>{p.steps.find((s) => s.name === "Photos")?.done ? "Photos have been added." : "Add photos of the building, rooms and shared spaces."} Turn on “Public page” for each photo you want visitors to see.</p><div className="actions"><Button variant="primary" onClick={() => go("Photo library")} disabled={!owner}>Open photo library</Button><Button onClick={next}>Continue</Button></div></>}
      {step === "Public page" && <PublicPage p={p} owner={owner} save={(v) => save(v, true)} />}
      {!last && <p className="quiet">Your progress is kept when you close this.</p>}
    </>;
  }}</Remote></Dialog>;
}

function Contact({ p, owner, save }: { p: Setup; owner: boolean; save: (v: Record<string, unknown>) => Promise<void> }) {
  const managers = useResource<Paged<{ id: number; name: string }>>(owner ? "staff-access?status=Manager&page=1&pageSize=100" : null);
  return <Form submit="Save and continue" onSubmit={({ managerUserId, ...v }) => save({ ...v, ...(owner ? { managerUserId: Number(managerUserId || 0) } : {}) })}>
    <TextField label="Phone" name="phone" type="tel" maxLength={30} defaultValue={p.phone} /><TextField label="WhatsApp" name="whatsApp" type="tel" maxLength={30} defaultValue={p.whatsApp} hint="Blank uses the phone number" optional /><TextField label="Email" name="email" type="email" defaultValue={p.email} optional />
    <TextField label="Address" name="address" maxLength={300} defaultValue={p.address} wide /><TextField label="City" name="city" maxLength={80} defaultValue={p.city} /><TextField label="State" name="state" maxLength={80} defaultValue={p.state} optional /><TextField label="PIN code" name="pincode" maxLength={12} defaultValue={p.pincode} optional />
    <TextField label="Map link" name="mapUrl" type="url" pattern="https://.+" maxLength={500} defaultValue={p.mapUrl} placeholder="https://" optional />
    {owner && <SelectField key={managers.data?.total ?? "loading"} label="Property manager" name="managerUserId" placeholder="Nobody yet" defaultValue={p.managerUserId ?? ""} options={(managers.data?.items ?? []).map((m) => ({ value: m.id, label: m.name }))} hint={managers.error || "Managers are added under Staff access"} optional />}
  </Form>;
}

function PublicPage({ p, owner, save }: { p: Setup; owner: boolean; save: (v: Record<string, unknown>) => Promise<void> }) {
  const [faqs, setFaqs] = useState<Faq[]>(p.faqs);
  if (!owner) return <p>{p.isPublished ? "The public page is on." : "Your owner can publish this property."}</p>;
  const url = siteUrl(p.slug ?? p.suggestedSlug);
  return <>
    {p.isPublished && p.slug && <div className="public-link"><div><strong>Your public page is on</strong><a href={url} target="_blank" rel="noreferrer">{url}</a></div><CopyLink url={url} /></div>}
    <p>Visitors see your description, photos you approved, room types, rent and how many beds are free. They never see residents, room numbers or payments.</p>
    <Form submit={p.isPublished ? "Save" : "Publish"} footer={p.isPublished && <Button variant="danger" onClick={() => void save({ isPublished: false })}>Take offline</Button>} onSubmit={(v: Values) => save({ slug: v.slug, isPublished: true, faqs: faqs.map((_, i) => ({ question: v[`q${i}`], answer: v[`a${i}`] })) })}>
      <TextField label="Web address" name="slug" maxLength={60} minLength={3} pattern="[a-z0-9]+(-[a-z0-9]+)*" defaultValue={p.slug ?? p.suggestedSlug} hint="Lower-case letters, numbers and hyphens" wide />
      {faqs.map((f, i) => <div className="wide fields" key={i}><TextField label={`Question ${i + 1}`} name={`q${i}`} maxLength={160} defaultValue={f.question} /><TextField label={`Answer ${i + 1}`} name={`a${i}`} maxLength={400} defaultValue={f.answer} /></div>)}
      <div className="wide actions"><Button icon="plus" disabled={faqs.length >= 12} onClick={() => setFaqs([...faqs, { question: "", answer: "" }])}>Add a question</Button>{faqs.length > 0 && <Button onClick={() => setFaqs(faqs.slice(0, -1))}>Remove the last one</Button>}</div>
    </Form>
  </>;
}

// ---- Figures and floors ----

type Summary = { rooms: number; beds: number; occupied: number; reserved: number; blocked: number; available: number; underNotice: number; occupancy: number; monthlyRent: number; depositsHeld: number; collectedThisMonth: number; outstanding: number; overdue: number };
type FloorRow = { level: number; name: string; status: string; rooms: number; beds: number; occupied: number; available: number; percent: number };
export function PropertyDialog({ id, name, close }: { id: number; name: string; close: () => void }) {
  const [view, setView] = useState<"Summary" | "Floors">("Summary");
  const summary = useResource<Summary>(`properties/${id}/summary`);
  return <Dialog id="property" title={name} onClose={close} wide><Tabs label="View" options={["Summary", "Floors"] as const} value={view} onChange={setView} />
    {view === "Floors" ? <Floors id={id} /> : <Remote resource={summary}>{(s) => <><Stats label="Occupancy"><Stat label="Occupancy" value={`${s.occupancy}%`} note={`${s.occupied} of ${plural(s.beds, "bed")}`} /><Stat label="Available" value={s.available} /><Stat label="Reserved" value={s.reserved} /><Stat label="Blocked" value={s.blocked} /><Stat label="Under notice" value={s.underNotice} /></Stats>
      <Stats label="Money"><Stat label="Monthly rent" value={inr(s.monthlyRent)} note="from current residents" /><Stat label="Collected this month" value={inr(s.collectedThisMonth)} /><Stat label="Outstanding" value={inr(s.outstanding)} note={`${s.overdue} overdue`} tone={s.overdue ? "warn" : undefined} /><Stat label="Deposits held" value={inr(s.depositsHeld)} /></Stats></>}</Remote>}</Dialog>;
}

function Floors({ id }: { id: number }) {
  const { owner, revision, changed } = useWorkspace();
  const floors = useResource<FloorRow[]>(`properties/${id}/floors?archived=true`);
  useReloadOn(revision, floors.reload);
  const [removing, setRemoving] = useState<FloorRow>();
  const toast = useToast();
  return <Remote resource={floors}>{(list) => <>
    {list.length ? <ul className="bars">{list.map((f) => <li key={f.level + f.name + f.status}><div><strong>{f.name} {f.status === "Archived" && <Badge tone="neutral">Archived</Badge>}</strong><span>{f.percent}%</span></div><progress value={f.occupied} max={f.beds || 1} aria-label={`${f.name}: ${f.occupied} of ${f.beds} beds occupied`} /><small>{plural(f.rooms, "room")} · {f.occupied} of {plural(f.beds, "bed")} occupied · {f.available} available</small>
      {owner && <Form className="inline" submit={f.status === "Archived" ? "Restore" : "Rename"} footer={f.status === "Active" && !f.rooms && <Button onClick={() => setRemoving(f)}>Archive</Button>} onSubmit={async (v) => { await send("PUT", `properties/${id}/floors/${f.level}`, { name: v.name }); toast("Floor saved"); changed(); }}><TextField label={`Name of level ${f.level}`} name="name" maxLength={60} defaultValue={f.name} /></Form>}</li>)}</ul> : <EmptyState icon="building" title="No floors yet">Add one here, or add rooms and their floors appear.</EmptyState>}
    {owner && <BulkForm propertyId={id} only="floors" done={changed} />}
    {removing && <Confirm title={`Archive ${removing.name}?`} submit="Confirm archive" onClose={() => setRemoving(undefined)} onConfirm={async () => { await send("DELETE", `properties/${id}/floors/${removing.level}`); setRemoving(undefined); toast("Floor archived"); changed(); }}>It has no rooms. You can restore it at any time.</Confirm>}
  </>}</Remote>;
}

// ---- Bulk changes ----

type Plan = { fingerprint: string; changes: number; problems: number; items: { target: string; now: string; next: string; change: boolean; problem: string | null }[] };
const ACTIONS: Record<string, string> = { rooms: "Create rooms and beds", floors: "Create or name floors", price: "Change rent", beds: "Change beds per room", amenities: "Change amenities", condition: "Set room condition", block: "Block free beds for maintenance", unblock: "Return blocked beds to use" };
const number = (v?: string) => (v === undefined || v === "" ? undefined : Number(v));

export function BulkForm({ propertyId, only, done }: { propertyId: number; only?: "rooms" | "floors"; done: () => void }) {
  const [action, setAction] = useState<string>(only ?? "rooms");
  const [mode, setMode] = useState("percent");
  const [plan, setPlan] = useState<{ plan: Plan; body: Record<string, unknown> }>();
  const toast = useToast();
  const existing = !["rooms", "floors"].includes(action);
  if (plan) return <>
    <p>{plan.plan.changes ? `${plural(plan.plan.changes, "change")} will be made.` : "Nothing would change."} {plan.plan.problems > 0 && <strong className="late">{plural(plan.plan.problems, "problem")} to fix first.</strong>}</p>
    <div className="table-scroll preview-list" role="region" aria-label="Preview" tabIndex={0}><table><caption className="sr-only">Preview of changes</caption><thead><tr><th scope="col">What</th><th scope="col">Now</th><th scope="col">After</th></tr></thead><tbody>{plan.plan.items.map((i) => <tr key={i.target}><td data-label="What">{i.target}</td><td data-label="Now">{i.now || "—"}</td><td data-label="After">{i.problem ? <span className="late">{i.problem}</span> : i.change ? i.next : "No change"}</td></tr>)}</tbody></table></div>
    <Form submit="Confirm changes" cancel="Back" disabled={!plan.plan.changes || plan.plan.problems > 0} onCancel={() => setPlan(undefined)} onSubmit={async () => { const r = await send<Plan>("POST", `properties/${propertyId}/bulk`, { ...plan.body, fingerprint: plan.plan.fingerprint }); setPlan(undefined); toast(`${plural(r.changes, "change")} made`); done(); }} />
  </>;
  return <Form submit="Preview" onSubmit={async (v) => {
    const body = { action, mode: v.mode, fromFloor: number(v.fromFloor), toFloor: number(v.toFloor), namePattern: v.namePattern || undefined, roomsPerFloor: number(v.roomsPerFloor), startNumber: number(v.startNumber), prefix: v.prefix || undefined, capacity: number(v.capacity), rent: number(v.rent), deposit: number(v.deposit), isAc: v.isAc === "on", amenities: v.amenities, value: number(v.value), condition: v.condition, note: v.note, floor: number(v.floor), sharing: number(v.sharing), ac: v.ac ? v.ac === "AC" : undefined };
    setPlan({ body, plan: await send<Plan>("POST", `properties/${propertyId}/bulk/preview`, body) });
  }}>
    {!only && <SelectField label="What to do" name="action" value={action} onChange={(e) => { setAction(e.target.value); setMode(e.target.value === "price" ? "percent" : "add"); }} options={Object.entries(ACTIONS).map(([value, label]) => ({ value, label }))} wide />}
    {!existing && <><TextField label="From floor" name="fromFloor" type="number" min={0} max={100} defaultValue={1} hint="0 is the ground floor" /><TextField label="To floor" name="toFloor" type="number" min={0} max={100} defaultValue={1} /></>}
    {action === "floors" && <TextField label="Floor name" name="namePattern" maxLength={50} placeholder="Level {n}" hint="{n} becomes the number. Blank uses the usual names." optional />}
    {action === "rooms" && <><TextField label="Rooms on each floor" name="roomsPerFloor" type="number" min={1} max={60} defaultValue={4} hint="Floor 1 becomes 101, 102, 103…" /><TextField label="Beds in each room" name="capacity" type="number" min={1} max={10} defaultValue={2} /><TextField label="Monthly rent (₹)" name="rent" type="number" min={0} step="0.01" /><TextField label="Deposit (₹)" name="deposit" type="number" min={0} step="0.01" optional /><TextField label="First room number" name="startNumber" type="number" min={1} max={900} defaultValue={1} /><TextField label="Prefix" name="prefix" maxLength={10} placeholder="A-" optional /><TextField label="Amenities" name="amenities" maxLength={500} placeholder="Wi-Fi, Desk" optional wide /><CheckField label="Air conditioning" name="isAc" /></>}
    {existing && <><TextField label="Only floor" name="floor" type="number" min={0} max={100} placeholder="All floors" optional /><SelectField label="Only sharing" name="sharing" placeholder="Any" optional options={[1, 2, 3, 4, 5, 6].map((n) => ({ value: n, label: n === 1 ? "Single" : `${n} sharing` }))} /><SelectField label="Only cooling" name="ac" placeholder="Any" optional options={["AC", "Non-AC"]} /></>}
    {action === "price" && <><SelectField label="How" name="mode" value={mode} onChange={(e) => setMode(e.target.value)} options={[{ value: "percent", label: "By a percentage" }, { value: "add", label: "By an amount" }, { value: "set", label: "To an amount" }]} /><TextField label={mode === "percent" ? "Percentage" : "Amount (₹)"} name="value" type="number" step="0.01" hint={mode === "set" ? undefined : "Use a minus sign to lower the rent"} /><p className="quiet wide">Current residents keep the rent they agreed. New admissions use the new rate.</p></>}
    {action === "beds" && <TextField label="Beds in each room" name="capacity" type="number" min={1} max={10} />}
    {action === "amenities" && <><SelectField label="How" name="mode" value={mode} onChange={(e) => setMode(e.target.value)} options={[{ value: "add", label: "Add these" }, { value: "remove", label: "Remove these" }, { value: "replace", label: "Replace all with these" }]} /><TextField label="Amenities" name="amenities" maxLength={500} placeholder="Wi-Fi, Desk" /></>}
    {action === "condition" && <SelectField label="Condition" name="condition" options={["Good", "Needs attention", "Under repair"]} />}
    {(action === "block" || action === "unblock") && <TextField label="Reason" name="note" maxLength={200} optional={action === "unblock"} hint={action === "block" ? "Occupied and reserved beds are left alone" : undefined} />}
  </Form>;
}

export function BulkDialog({ close }: { close: () => void }) {
  const { properties, propertyId, changed } = useWorkspace();
  const [id, setId] = useState(String(propertyId ?? properties[0]?.id ?? ""));
  return <Dialog id="bulk" title="Bulk changes" onClose={close} wide><p>You see every change before it is made. Either all of it happens, or none.</p>
    {properties.length > 1 && <SelectField label="Property" value={id} onChange={(e) => setId(e.target.value)} options={properties.map((p) => ({ value: p.id, label: p.name }))} />}
    {id ? <BulkForm key={id} propertyId={Number(id)} done={() => { changed(); close(); }} /> : <Alert>Add a property first.</Alert>}</Dialog>;
}
