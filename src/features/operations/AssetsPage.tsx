import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { get, query, send, type Paged } from "../../lib/api";
import { day, inr, moment, today } from "../../lib/format";
import { useDebounced, usePrivateImage, useReloadOn, useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, Details, Dialog, EmptyState, Form, Icon, IconButton, PageHeader, Remote, SelectField, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import { METHODS } from "../finance/common";
import { CodeEntry, Condition, Label, useAssets, useChoices, usePlace, useRooms, useVendors } from "./common";
import { Photos, TicketDialog, type Photo } from "./MaintenancePage";
import type { RecordRow } from "./RecordsPage";

type Asset = { id: number; code: string; name: string; category: string; propertyId: number; property: string; roomId: number | null; room: string | null; condition: string; status: string; serialNumber: string; supplier: string; purchasedOn: string | null; cost: number; warrantyUntil: string | null; amcUntil: string | null; amcVendorId: number | null; notes: string; openRequests: number; nextService: string | null; photoId: number | null };
type Detail = { asset: Asset; events: { id: number; kind: string; note: string; cost: number; createdAt: string; by: string | null }[]; requests: { id: number; status: string; subject: string; createdAt: string; resolvedAt: string | null }[]; files: Photo[]; schedules: { id: number; title: string; frequency: string; nextOn: string; lastOn: string | null; isActive: boolean; professionalOnly: boolean }[]; spent: number };
const PARTS = ["Assets", "Room inspections"] as const;
const FILTERS = ["Needs attention", "Ending", "Warranty ending", "AMC ending", "In use", "Under repair", "Retired"];

export default function AssetsPage() {
  const { entry } = useWorkspace();
  const [part, setPart] = useState<(typeof PARTS)[number]>(entry.status === "Inspections" ? "Room inspections" : "Assets");
  const tabs = <Tabs label="View" options={PARTS} value={part} onChange={setPart} />;
  return part === "Assets" ? <Assets tabs={tabs} start={entry.status === "Ending" ? "Ending" : ""} /> : <Inspections tabs={tabs} start={entry.status === "Inspections" ? "To approve" : ""} />;
}

function Assets({ tabs, start }: { tabs: React.ReactNode; start: string }) {
  const { propertyId, revision, changed, management } = useWorkspace();
  const choices = useChoices();
  const [text, setText] = useState(""), [status, setStatus] = useState(start), [category, setCategory] = useState(""), [page, setPage] = useState(1);
  const [open, setOpen] = useState<number>(), [adding, setAdding] = useState(false), [finding, setFinding] = useState(false);
  const term = useDebounced(text.trim());
  const list = useResource<Paged<Asset>>("assets" + query({ propertyId, status, category, search: term, page, pageSize: 12 }));
  useReloadOn(revision, list.reload);
  const toast = useToast();
  const filter = (apply: () => void) => { apply(); setPage(1); };
  return <><PageHeader title="Assets" sub="Equipment and furniture, where it is and how it is doing.">{tabs}<Button icon="search" onClick={() => setFinding(!finding)}>Find by label</Button>{management && <Button variant="primary" icon="plus" onClick={() => setAdding(true)}>Add new</Button>}</PageHeader>
    {finding && <Card title="Find by label"><CodeEntry label="Asset code" submit="Find" onCode={async (code) => { const a = await get<{ id: number }>(`assets/find?code=${encodeURIComponent(code)}`); setOpen(a.id); }} /></Card>}
    <div className="filters" role="group" aria-label="Filter assets"><input type="search" aria-label="Search assets" placeholder="Search assets" value={text} onChange={(e) => filter(() => setText(e.target.value))} /><select aria-label="Filter status" value={status} onChange={(e) => filter(() => setStatus(e.target.value))}><option value="">All current</option>{FILTERS.map((f) => <option key={f} value={f}>{f === "Ending" ? "Warranty or AMC ending" : f}</option>)}</select><select aria-label="Filter category" value={category} onChange={(e) => filter(() => setCategory(e.target.value))}><option value="">All categories</option>{choices?.assets.map((c) => <option key={c}>{c}</option>)}</select></div>
    <Remote resource={list}>{(l) => l.items.length ? <><div className="grid three">{l.items.map((a) => <AssetCard key={a.id} a={a} open={() => setOpen(a.id)} />)}</div>
      {l.total > l.pageSize && <div className="pager"><span aria-live="polite">{(page - 1) * l.pageSize + 1}–{Math.min(page * l.pageSize, l.total)} of {l.total}</span><Button disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button><Button disabled={page * l.pageSize >= l.total} onClick={() => setPage(page + 1)}>Next</Button></div>}</>
      : <EmptyState icon="box" title={term || status || category ? "Nothing matches these filters" : "No assets yet"}>{!term && !status && !category && management && "Add the equipment you look after."}</EmptyState>}</Remote>
    {adding && <AssetForm close={() => setAdding(false)} done={(id) => { setAdding(false); changed(); toast("Asset added"); setOpen(id); }} />}
    {open && <AssetDialog id={open} close={() => setOpen(undefined)} />}</>;
}

const ends = (until: string | null) => until && <span className={until < today() ? "late" : undefined}>{day(until)}{until < today() && " · ended"}</span>;
function AssetCard({ a, open }: { a: Asset; open: () => void }) {
  const picture = usePrivateImage(a.photoId ? `assets/${a.id}/photos/${a.photoId}` : null);
  return <article className="room-card asset"><header><div><strong>{a.name}</strong><small className="under">{a.code} · {a.category}</small></div><Condition>{a.condition}</Condition></header>{picture ? <img src={picture} alt={`Photo of ${a.name}`} /> : <div className="no-photo" aria-hidden="true"><Icon name="box" size={26} /></div>}
    <Details items={[["Where", [a.property, a.room && `room ${a.room}`].filter(Boolean).join(", ")], ["Next service", day(a.nextService)], ["Warranty", ends(a.warrantyUntil)], ["AMC", ends(a.amcUntil)]]} />{(a.openRequests > 0 || a.status !== "In use") && <ul className="tags">{a.status !== "In use" && <li>{a.status}</li>}{a.openRequests > 0 && <li>{a.openRequests} open {a.openRequests === 1 ? "request" : "requests"}</li>}</ul>}<Button onClick={open} aria-label={`Open ${a.name}, ${a.code}`}>Open</Button></article>;
}

function AssetDialog({ id, close }: { id: number; close: () => void }) {
  const { management, changed } = useWorkspace();
  const detail = useResource<Detail>(`assets/${id}`);
  const [step, setStep] = useState<"edit" | "move" | "report" | "retire">(), [ticket, setTicket] = useState<number>();
  const toast = useToast();
  const back = () => setStep(undefined), done = (message: string) => { back(); detail.reload(); changed(); toast(message); };
  return <><Dialog id="editor" wide title={detail.data?.asset.name ?? "Asset"} eyebrow={detail.data && `${detail.data.asset.code} · ${detail.data.asset.category}`} onClose={close}><Remote resource={detail}>{(d) => { const a = d.asset, current = a.status !== "Retired"; return <>
    <div className="beside"><Details items={[["Status", <Badge key="s">{a.status}</Badge>], ["Condition", <Condition key="c">{a.condition}</Condition>], ["Where", [a.property, a.room && `room ${a.room}`].filter(Boolean).join(", ")], ["Serial number", a.serialNumber], ["Bought", a.purchasedOn && `${day(a.purchasedOn)}${a.supplier ? ` from ${a.supplier}` : ""}`], ["Price", a.cost ? inr(a.cost) : null], ["Repairs and services", inr(d.spent)], ["Warranty until", ends(a.warrantyUntil)], ["AMC until", ends(a.amcUntil)]]} /><Label code={a.code} name={a.name} /></div>
    {a.notes && <p className="prose">{a.notes}</p>}
    {current && !step && <div className="actions"><Button onClick={() => setStep("report")}>Report condition or repair</Button>{management && <><Button onClick={() => setStep("move")}>Move</Button><Button onClick={() => setStep("edit")}>Edit</Button><Button onClick={() => setStep("retire")}>Retire</Button></>}</div>}
    {step === "report" && <Report a={a} close={back} done={() => done("Saved to the history")} />}
    {step === "move" && <MoveAsset a={a} close={back} done={() => done("Asset moved")} />}
    {step === "retire" && <Form submit="Retire" danger cancel="Back" onCancel={back} onSubmit={async (v) => { await send("POST", `assets/${id}/retire`, { text: v.text }); done("Asset retired"); }}><TextField label="Why it is not used any more" name="text" maxLength={300} wide hint="Its history is kept, and its schedules stop." /></Form>}
    {d.schedules.length > 0 && <Card title="Servicing" level={3}><ul className="queue">{d.schedules.map((s) => <li key={s.id}><div><strong>{s.title}</strong><small>{s.frequency}, next {day(s.nextOn)}{s.lastOn && `, last ${day(s.lastOn)}`}{s.professionalOnly && ". Only by a licensed professional"}</small></div>{!s.isActive && <Badge>Paused</Badge>}</li>)}</ul></Card>}
    {d.requests.length > 0 && <Card title="Maintenance requests" level={3}><ul className="queue">{d.requests.map((r) => <li key={r.id}><div><strong>{r.subject}</strong><small>{day(r.createdAt)}{r.resolvedAt && `, resolved ${day(r.resolvedAt)}`}</small></div><Badge>{r.status}</Badge><Button variant="link" aria-label={`Open ${r.subject}`} onClick={() => setTicket(r.id)}>Open</Button></li>)}</ul></Card>}
    <h3>Photos</h3><Photos base={`assets/${id}/photos`} photos={d.files} upload={current} done={() => { detail.reload(); changed(); }} />
    <h3>History</h3><ol className="timeline">{d.events.map((e) => <li key={e.id}><strong>{e.kind}{e.cost > 0 && `, ${inr(e.cost)}`}</strong>{e.note && <span>{e.note}</span>}<small>{[moment(e.createdAt), e.by].filter(Boolean).join(" · ")}</small></li>)}</ol></>; }}</Remote></Dialog>
    {step === "edit" && detail.data && <AssetForm a={detail.data.asset} close={back} done={() => done("Saved successfully")} />}{ticket && <TicketDialog id={ticket} close={() => { setTicket(undefined); detail.reload(); }} />}</>;
}

function Report({ a, close, done }: { a: Asset; close: () => void; done: () => void }) {
  const choices = useChoices();
  const [kind, setKind] = useState("Condition");
  return <Form submit="Save report" cancel="Back" onCancel={close} onSubmit={async (v, _, key) => { await send("POST", `assets/${a.id}/reports`, { kind, note: v.note, condition: v.condition || null, cost: Number(v.cost || 0), method: v.method || null, paidTo: v.paidTo || null, underRepair: !!v.repair }, key); done(); }}>
    <SelectField label="About" value={kind} onChange={(e) => setKind(e.target.value)} options={[{ value: "Condition", label: "Its condition" }, { value: "Damage", label: "Damage" }, { value: "Repair", label: "A repair" }]} /><SelectField key={choices ? "c" : "w"} label="Condition now" name="condition" defaultValue={a.condition} options={choices?.conditions ?? [a.condition]} /><TextAreaField label="What you saw or did" name="note" maxLength={300} />
    {kind === "Repair" && <><TextField label="Cost (₹)" name="cost" type="number" min={0} step="0.01" optional hint="Becomes one expense." /><SelectField label="Method" name="method" options={METHODS} placeholder="Not set" defaultValue="" optional /><TextField label="Paid to" name="paidTo" maxLength={150} optional /></>}<div className="wide"><CheckField label="It cannot be used until it is repaired" name="repair" value="yes" defaultChecked={a.status === "Under repair"} /></div></Form>;
}

function MoveAsset({ a, close, done }: { a: Asset; close: () => void; done: () => void }) {
  const [place, field] = usePlace(a.propertyId);
  const rooms = useRooms(place);
  return <Form submit="Move" cancel="Back" onCancel={close} onSubmit={async (v) => { await send("POST", `assets/${a.id}/move`, { propertyId: place, roomId: v.roomId ? Number(v.roomId) : null, note: v.note || null }); done(); }}>{field}<SelectField key={rooms.length} label="Room" name="roomId" optional placeholder="A shared area" defaultValue="" options={rooms.map((r) => ({ value: r.id, label: r.number }))} /><TextField label="Why" name="note" maxLength={200} optional /></Form>;
}

// A new asset, a correction, or an entry of the earlier register that becomes an asset.
export function AssetForm({ a, from, close, done }: { a?: Asset; from?: RecordRow; close: () => void; done: (id: number) => void }) {
  const choices = useChoices();
  const [place, field] = usePlace(a?.propertyId ?? from?.propertyId);
  const rooms = useRooms(place), vendors = useVendors(place, place > 0);
  return <Dialog id="editor" wide title={a ? `Edit ${a.name}` : from ? `Make ${from.data.subject} an asset` : "New asset"} onClose={close}><Form submit="Save" onCancel={close} onSubmit={async (v) => { const made = await send<{ id: number }>(a ? "PUT" : "POST", "assets" + (a ? `/${a.id}` : ""), { propertyId: place, name: v.name, category: v.category, roomId: a ? a.roomId : v.roomId ? Number(v.roomId) : null, condition: a ? a.condition : v.condition, serialNumber: v.serialNumber || null, supplier: v.supplier || null, purchasedOn: v.purchasedOn || null, cost: Number(v.cost || 0), warrantyUntil: v.warrantyUntil || null, amcUntil: v.amcUntil || null, amcVendorId: v.amcVendorId ? Number(v.amcVendorId) : null, notes: v.notes || null, sourceRecordId: from?.id ?? null }); done(made.id); }}>
    <TextField label="Name" name="name" maxLength={120} defaultValue={a?.name ?? from?.data.subject} /><SelectField key={choices ? "c" : "w"} label="Category" name="category" placeholder="Select…" defaultValue={a?.category ?? ""} options={choices?.assets ?? []} />
    {!a && <>{field}<SelectField key={`r${rooms.length}`} label="Room" name="roomId" optional placeholder="A shared area" defaultValue="" options={rooms.map((r) => ({ value: r.id, label: r.number }))} /><SelectField key={choices ? "d" : "x"} label="Condition" name="condition" defaultValue="Good" options={choices?.conditions ?? ["Good"]} /></>}
    <TextField label="Serial number" name="serialNumber" maxLength={80} defaultValue={a?.serialNumber} optional /><TextField label="Bought from" name="supplier" maxLength={150} defaultValue={a?.supplier} optional /><TextField label="Bought on" name="purchasedOn" type="date" max={today()} defaultValue={a?.purchasedOn ?? ""} optional /><TextField label="Price (₹)" name="cost" type="number" min={0} step="0.01" defaultValue={a?.cost || ""} optional hint="For your records. It is not added to expenses." />
    <TextField label="Warranty until" name="warrantyUntil" type="date" defaultValue={a?.warrantyUntil ?? ""} optional /><TextField label="Yearly service contract (AMC) until" name="amcUntil" type="date" defaultValue={a?.amcUntil ?? ""} optional /><SelectField key={`v${vendors.length}`} label="AMC with" name="amcVendorId" optional placeholder="Not set" defaultValue={a?.amcVendorId ?? ""} options={vendors.map((v) => ({ value: v.id, label: v.name }))} /><TextAreaField label="Notes" name="notes" maxLength={500} defaultValue={a?.notes ?? (from ? `${from.data.quantity ?? ""} in ${from.data.location ?? ""}`.trim() : "")} optional /></Form></Dialog>;
}

// ---- Room condition at check-in and checkout ----

type Item = { item: string; condition: string; note?: string | null; charge: number; assetId?: number | null };
type Inspection = { id: number; propertyId: number; room: string; property: string; resident: string | null; kind: string; inspectedOn: string; items: Item[]; notes: string; charge: number; status: string; settlementId: number | null; photos: number };
// A charge waits for a manager. Without one there is nothing to decide.
const state = (i: Inspection) => (i.status === "Recorded" ? "To approve" : i.charge ? i.status : "Recorded");
const USUAL = ["Bed and mattress", "Cupboard", "Table and chair", "Fan and lights", "Walls and floor", "Door, lock and keys", "Bathroom"];

function Inspections({ tabs, start }: { tabs: React.ReactNode; start: string }) {
  const { propertyId, revision, changed } = useWorkspace();
  const [status, setStatus] = useState(start), [page, setPage] = useState(1), [adding, setAdding] = useState(false), [open, setOpen] = useState<number>();
  const list = useResource<Paged<Inspection>>("inspections" + query({ propertyId, status, page, pageSize: 12 }));
  useReloadOn(revision, list.reload);
  const toast = useToast();
  const shown = list.data?.items.find((i) => i.id === open);
  return <><PageHeader title="Room inspections" sub="The condition of a room when a resident arrives, and when they leave.">{tabs}<Button variant="primary" icon="plus" onClick={() => setAdding(true)}>New inspection</Button></PageHeader>
    <div className="filters" role="group" aria-label="Filter inspections"><select aria-label="Filter status" value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }}><option value="">All inspections</option>{["To approve", "Approved", "Rejected"].map((s) => <option key={s}>{s}</option>)}</select></div>
    <Remote resource={list}>{(l) => l.items.length ? <><div className="grid three">{l.items.map((i) => <article className="room-card" key={i.id}><header><div><strong>Room {i.room}, {i.kind.toLowerCase()}</strong><small className="under">{[i.property, i.resident, day(i.inspectedOn)].filter(Boolean).join(" · ")}</small></div><Badge tone={state(i) === "To approve" ? "warn" : undefined}>{state(i)}</Badge></header><ul className="tags">{(i.items.filter((x) => x.condition === "Poor" || x.condition === "Damaged")).map((x) => <li key={x.item}>{x.item}: {x.condition.toLowerCase()}</li>)}{!i.items.some((x) => x.condition === "Poor" || x.condition === "Damaged") && <li>Nothing damaged</li>}</ul>{i.charge > 0 && <p className="money">Damage {inr(i.charge)}</p>}<Button onClick={() => setOpen(i.id)} aria-label={`Open inspection of room ${i.room}`}>Open</Button></article>)}</div>{l.total > l.pageSize && <div className="pager"><span>{l.total} inspections</span><Button disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button><Button disabled={page * l.pageSize >= l.total} onClick={() => setPage(page + 1)}>Next</Button></div>}</>
      : <EmptyState icon="door" title={status ? "Nothing here" : "No inspections yet"}>Inspect a room when a resident moves in, so that damage at checkout is clear.</EmptyState>}</Remote>
    {adding && <Inspect close={() => setAdding(false)} done={(id) => { setAdding(false); setStatus(""); changed(); toast("Inspection saved. Add photos if you have them."); setOpen(id); }} />}{shown && <InspectionDialog i={shown} close={() => setOpen(undefined)} />}</>;
}

function InspectionDialog({ i, close }: { i: Inspection; close: () => void }) {
  const { management, changed } = useWorkspace();
  const files = useResource<Photo[]>(`inspections/${i.id}/photos`);
  const toast = useToast();
  const decide = async (approve: boolean) => { await send("POST", `inspections/${i.id}/decision`, { approve }); changed(); toast(approve ? "Approved. The charge goes into the final settlement." : "Rejected. Nothing is charged."); };
  return <Dialog id="editor" wide title={`Room ${i.room}, ${i.kind.toLowerCase()}`} eyebrow={i.property} onClose={close}><Details items={[["Resident", i.resident], ["Inspected", day(i.inspectedOn)], ["Status", <Badge key="s" tone={state(i) === "To approve" ? "warn" : undefined}>{state(i)}</Badge>], ["Damage", i.charge ? inr(i.charge) : "None"], ["Settlement", i.settlementId && `Added to settlement ${i.settlementId}`]]} />
    <ul className="queue">{i.items.map((x) => <li key={x.item}><div><strong>{x.item}</strong>{x.note && <small>{x.note}</small>}</div>{x.charge > 0 && <span>{inr(x.charge)}</span>}<Condition>{x.condition}</Condition></li>)}</ul>{i.notes && <p className="prose">{i.notes}</p>}
    {state(i) === "To approve" && (management ? <div className="actions"><Form className="bare" submit="Approve charge" onSubmit={() => decide(true)} /><Form className="bare" submit="Reject charge" plain onSubmit={() => decide(false)} /></div> : <p className="quiet">A manager decides about the charge.</p>)}
    <h3>Photos</h3><Remote resource={files} rows={1}>{(f) => <Photos base={`inspections/${i.id}/photos`} photos={f} upload done={files.reload} />}</Remote></Dialog>;
}

function Inspect({ close, done }: { close: () => void; done: (id: number) => void }) {
  const [place, field] = usePlace();
  const rooms = useRooms(place), assets = useAssets(place), choices = useChoices();
  const [room, setRoom] = useState(0), [kind, setKind] = useState("Check-in");
  const [items, setItems] = useState<Item[]>(USUAL.map((item) => ({ item, condition: "Good", note: "", charge: 0 })));
  const set = (n: number, change: Partial<Item>) => setItems(items.map((i, k) => (k === n ? { ...i, ...change } : i)));
  // What is registered in this room is part of the inspection.
  const choose = (id: number) => { setRoom(id); setItems([...items.filter((i) => !i.assetId), ...assets.filter((a) => a.roomId === id).map((a) => ({ item: `${a.name} (${a.code})`, condition: "Good", note: "", charge: 0, assetId: a.id }))]); };
  return <Dialog id="editor" wide title="New room inspection" onClose={close}><Form submit="Save inspection" onCancel={close} onSubmit={async (v) => { const made = await send<{ id: number }>("POST", "inspections", { roomId: room, residentId: v.residentId ? Number(v.residentId) : null, kind, inspectedOn: v.inspectedOn, notes: v.notes || null, items: items.map((i) => ({ ...i, note: i.note || null, charge: kind === "Check-in" ? 0 : Number(i.charge || 0) })) }); done(made.id); }}>
    {field}<SelectField label="Room" placeholder="Select…" value={room || ""} onChange={(e) => choose(Number(e.target.value))} options={rooms.map((r) => ({ value: r.id, label: r.number }))} /><SelectField label="Kind" value={kind} onChange={(e) => setKind(e.target.value)} options={["Check-in", "Checkout", "Routine"]} /><SelectField key={room} label="Resident" name="residentId" optional={kind === "Routine"} placeholder={kind === "Routine" ? "Nobody" : "Select…"} defaultValue="" options={(rooms.find((r) => r.id === room)?.residents ?? []).map((r) => ({ value: r.id, label: `${r.name}, bed ${r.bed}` }))} /><TextField label="Inspected on" name="inspectedOn" type="date" max={today()} defaultValue={today()} />
    <div className="field wide"><span className="label">What you looked at</span>{items.map((i, n) => <div className="inspect-row" key={n}><input aria-label={`Thing ${n + 1}`} maxLength={100} value={i.item} onChange={(e) => set(n, { item: e.target.value })} /><select aria-label={`Condition of ${i.item || n + 1}`} value={i.condition} onChange={(e) => set(n, { condition: e.target.value })}>{(choices?.conditions ?? ["Good"]).map((c) => <option key={c}>{c}</option>)}</select><input aria-label={`Note about ${i.item || n + 1}`} placeholder="Note" maxLength={200} value={i.note ?? ""} onChange={(e) => set(n, { note: e.target.value })} />{kind !== "Check-in" && <input type="number" min={0} step="0.01" aria-label={`Charge for ${i.item || n + 1}`} placeholder="Charge ₹" value={i.charge || ""} onChange={(e) => set(n, { charge: Number(e.target.value) })} />}<IconButton icon="close" label={`Remove ${i.item || n + 1}`} onClick={() => setItems(items.filter((_, k) => k !== n))} /></div>)}<div><Button icon="plus" onClick={() => setItems([...items, { item: "", condition: "Good", note: "", charge: 0 }])}>Add another</Button></div></div>
    {kind !== "Check-in" && <p className="quiet wide">A charge is added to the final settlement only after a manager approves it.</p>}<TextAreaField label="Notes" name="notes" maxLength={500} optional /></Form></Dialog>;
}
