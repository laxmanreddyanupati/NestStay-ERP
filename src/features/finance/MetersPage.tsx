import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, inr, plural, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Dialog, EmptyState, Form, Notice, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import { FileList } from "./common";

type Meter = { id: number; propertyId: number; property: string; scope: string; roomId: number | null; room: string | null; bed: number | null; name: string; serial: string | null; sharing: string; rate: number; fixedCharge: number; startReading: number; startOn: string; isArchived: boolean; last: { readOn: string; current: number } | null };
type Checked = { meterId: number; meter: string; fromOn: string; previous: number; current: number; units: number; amount: number; error: string | null; warning: string | null };
type Reading = Row & { meter: string; scope: string; property: string; fromOn: string; readOn: string; previous: number; current: number; units: number; rate: number; amount: number; billed: number; status: string; photos: number };
type Bill = { count: number; total: number; residents: { residentId: number; resident: string; total: number; lines: { meter: string; fromOn: string; readOn: string; days: number; units: number; amount: number }[] }[]; departed: { resident: string; meter: string; days: number; amount: number }[]; vacant: { name: string; amount: number }[]; common: { name: string; amount: number }[] };
const TABS = ["Meters", "Readings", "Bill residents"] as const;
const scopes = [{ value: "Room", label: "One room" }, { value: "Individual", label: "One bed" }, { value: "Property", label: "Whole property, shared by everyone" }, { value: "Common", label: "Common area, paid by the property" }];
const units = (n: number) => n.toLocaleString("en-IN", { maximumFractionDigits: 2 });

export default function MetersPage() {
  const { propertyId, revision, properties, entry } = useWorkspace();
  const [tab, setTab] = useState<(typeof TABS)[number]>(entry.status === "Bill" ? "Bill residents" : "Meters");
  const meters = useResource<Meter[]>("meters" + query({ propertyId }));
  useReloadOn(revision, meters.reload);
  const [editing, setEditing] = useState<Partial<Meter>>();
  const [reading, setReading] = useState(false);
  return <>
    <PageHeader title="Electricity meters" sub="Read meters, share the cost by days stayed, and bill everyone at once."><Button icon="plus" onClick={() => setEditing({})} disabled={!properties.length}>Add meter</Button><Button variant="primary" onClick={() => setReading(true)} disabled={!meters.data?.length}>Enter readings</Button></PageHeader>
    <Tabs label="Meter sections" options={TABS} value={tab} onChange={setTab} />
    {tab === "Meters" && <Remote resource={meters}>{(list) => list.length ? <div className="grid three">{list.map((m) => <Card key={m.id} title={m.name} action={<Button onClick={() => setEditing(m)} aria-label={`Edit ${m.name}`}>Edit</Button>}><p className="quiet">{m.property} · {m.scope === "Room" ? `room ${m.room}` : m.scope === "Individual" ? `room ${m.room}, bed ${m.bed}` : m.scope === "Property" ? "shared by everyone" : "common area"}</p>
      <ul className="queue"><li><span>Last reading</span><strong>{m.last ? units(m.last.current) : units(m.startReading)}</strong></li><li><span>Read on</span><span>{day(m.last?.readOn ?? m.startOn)}</span></li><li><span>Rate</span><span>{inr(m.rate)} a unit{m.fixedCharge ? ` + ${inr(m.fixedCharge)}` : ""}</span></li>{["Room", "Property"].includes(m.scope) && <li><span>Shared</span><span>{m.sharing === "Days" ? "by days stayed" : "equally"}</span></li>}</ul></Card>)}</div> : <EmptyState icon="bolt" title="No meters yet">{properties.length > 0 && <Button onClick={() => setEditing({})}>Add the first meter</Button>}</EmptyState>}</Remote>}
    {tab === "Readings" && <Readings />}
    {tab === "Bill residents" && <BillRun />}
    {editing && <MeterEditor meter={editing} close={() => setEditing(undefined)} />}
    {reading && meters.data && <ReadingsDialog meters={meters.data.filter((m) => !m.isArchived)} close={() => setReading(false)} />}
  </>;
}

function MeterEditor({ meter: m, close }: { meter: Partial<Meter>; close: () => void }) {
  const { properties, propertyId, changed } = useWorkspace();
  const toast = useToast();
  const [property, setProperty] = useState(m.propertyId ?? propertyId ?? (properties.length === 1 ? properties[0].id : 0));
  const [scope, setScope] = useState(m.scope ?? "Room");
  const own = scope === "Room" || scope === "Individual";
  const rooms = useResource<{ id: number; number: string }[]>(property && own ? "meters/rooms" + query({ propertyId: property }) : null);
  return <Dialog id="editor" title={m.id ? `Edit ${m.name}` : "Add a meter"} onClose={close}>{m.last && <p className="quiet">This meter has readings, so its place and starting point cannot change.</p>}<Form submit="Save" onCancel={close} onSubmit={async (v) => {
    await send(m.id ? "PUT" : "POST", `meters${m.id ? `/${m.id}` : ""}`, { propertyId: property, scope, roomId: own ? Number(v.roomId || m.roomId) : null, bed: scope === "Individual" ? Number(v.bed || m.bed) : null, name: v.name, serial: v.serial || null, rate: Number(v.rate), fixedCharge: Number(v.fixedCharge || 0), startReading: m.last ? m.startReading : Number(v.startReading), startOn: m.last ? m.startOn : v.startOn, sharing: v.sharing || "Days", isArchived: !!v.isArchived });
    toast("Meter saved"); changed(); close();
  }}>
    <TextField label="Name" name="name" maxLength={80} defaultValue={m.name} placeholder="Room 101" />
    <SelectField label="Property" name="propertyId" placeholder="Select…" value={property || ""} disabled={!!m.last} onChange={(e) => setProperty(Number(e.target.value))} options={properties.map((p) => ({ value: p.id, label: p.name }))} />
    <SelectField label="Measures" name="scope" options={scopes} value={scope} disabled={!!m.last} onChange={(e) => setScope(e.target.value)} />
    {own && <SelectField key={`${property}${rooms.data ? "r" : ""}`} label="Room" name="roomId" placeholder={rooms.loading ? "Loading…" : "Select…"} disabled={!!m.last} defaultValue={m.roomId ?? ""} options={(rooms.data ?? []).map((r) => ({ value: r.id, label: r.number }))} hint={rooms.error || undefined} />}
    {scope === "Individual" && <TextField label="Bed" name="bed" type="number" min={1} disabled={!!m.last} defaultValue={m.bed ?? ""} />}
    {(scope === "Room" || scope === "Property") && <SelectField label="Share the cost" name="sharing" defaultValue={m.sharing ?? "Days"} options={[{ value: "Days", label: "By days stayed" }, { value: "Equal", label: "Equally" }]} />}
    <TextField label="Rate for a unit (₹)" name="rate" type="number" min={0} step="0.01" defaultValue={m.rate} /><TextField label="Fixed charge (₹)" name="fixedCharge" type="number" min={0} step="0.01" defaultValue={m.fixedCharge || ""} hint="Added to every reading" optional />
    {!m.last && <><TextField label="Reading now" name="startReading" type="number" min={0} step="0.01" defaultValue={m.startReading ?? ""} /><TextField label="Read on" name="startOn" type="date" max={today()} defaultValue={m.startOn ?? today()} /></>}
    <TextField label="Serial number" name="serial" maxLength={60} defaultValue={m.serial ?? ""} optional />{m.id && <CheckField label="No longer in use" name="isArchived" value="yes" defaultChecked={m.isArchived} />}
  </Form></Dialog>;
}

function ReadingsDialog({ meters, close }: { meters: Meter[]; close: () => void }) {
  const { changed } = useWorkspace();
  const toast = useToast();
  const [on, setOn] = useState(today());
  const [values, setValues] = useState<Record<number, string>>({});
  const [checked, setChecked] = useState<Checked[]>();
  const readings = meters.filter((m) => values[m.id]).map((m) => ({ meterId: m.id, readOn: on, current: Number(values[m.id]) }));
  const warned = checked?.some((c) => c.warning), wrong = checked?.some((c) => c.error);
  return <Dialog id="editor" title="Enter readings" onClose={close} wide><p>Leave a meter empty to skip it.</p><Form submit={checked && !wrong ? `Save ${plural(readings.length, "reading")}` : "Check readings"} disabled={!readings.length || wrong} onCancel={close} onSubmit={async (v) => {
    if (!checked) { setChecked(await send<Checked[]>("POST", "meters/readings/check", { readings })); return; }
    await send("POST", "meters/readings", { readings, acceptWarnings: !!v.accept });
    toast(`${plural(readings.length, "reading")} saved`); changed(); close();
  }}>
    <TextField label="Read on" type="date" max={today()} value={on} onChange={(e) => { setOn(e.target.value); setChecked(undefined); }} />
    <div className="wide table-scroll" role="region" aria-label="Meter readings" tabIndex={0}><table><caption className="sr-only">Meter readings</caption><thead><tr><th scope="col">Meter</th><th scope="col" className="numeric">Last reading</th><th scope="col">New reading</th><th scope="col" className="numeric">Units</th><th scope="col" className="numeric">Cost</th></tr></thead><tbody>{meters.map((m) => { const c = checked?.find((x) => x.meterId === m.id); return <tr key={m.id}>
      <td data-label="Meter"><div>{m.name}<br /><small className="quiet">{m.property}</small>{(c?.error || c?.warning) && <p className={c.error ? "late" : "quiet"}>{c.error || c.warning}</p>}</div></td><td data-label="Last reading" className="numeric">{units(m.last?.current ?? m.startReading)}<br /><small>{day(m.last?.readOn ?? m.startOn)}</small></td>
      <td data-label="New reading"><input className="short" type="number" min={0} step="0.01" aria-label={`New reading for ${m.name}`} value={values[m.id] ?? ""} onChange={(e) => { setValues({ ...values, [m.id]: e.target.value }); setChecked(undefined); }} /></td><td data-label="Units" className="numeric">{c && !c.error ? units(c.units) : "—"}</td><td data-label="Cost" className="numeric">{c && !c.error ? inr(c.amount) : "—"}</td></tr>; })}</tbody></table></div>
    {warned && !wrong && <div className="wide"><CheckField label="I have checked the unusual readings" name="accept" value="yes" required /></div>}
  </Form></Dialog>;
}

function Readings() {
  const { propertyId, revision, changed, owner } = useWorkspace();
  const [open, setOpen] = useState<Reading>();
  const [cancelling, setCancelling] = useState(false);
  const toast = useToast();
  const close = () => { setOpen(undefined); setCancelling(false); changed(); };
  return <><DataTable<Reading> path="meters/readings" label="Meter readings" icon="bolt" exportName="Meter readings" search="Search meters" revision={revision} params={{ propertyId }} dates filters={[{ key: "status", label: "Filter status", options: [{ value: "Recorded", label: "Not billed" }, "Billed", "Cancelled"] }]} empty={{ title: "No readings yet" }}
    columns={[{ key: "readOn", label: "Read on", render: (r) => day(r.readOn) }, { key: "meter", label: "Meter" }, { key: "property", label: "Property" }, { key: "previous", label: "Previous", numeric: true, render: (r) => units(r.previous) }, { key: "current", label: "Current", numeric: true, render: (r) => units(r.current) }, { key: "units", label: "Units", numeric: true, render: (r) => units(r.units) }, { key: "amount", label: "Cost", numeric: true, render: (r) => inr(r.amount) }, { key: "billed", label: "Billed", numeric: true, render: (r) => inr(r.billed) }, { key: "status", label: "Status", render: (r) => <Badge tone={r.status === "Billed" ? "good" : r.status === "Recorded" ? "warn" : "neutral"}>{r.status === "Recorded" ? "Not billed" : r.status}</Badge> }]}
    actions={(r) => <Button variant="link" onClick={() => setOpen(r)}>{r.photos ? `Details (${plural(r.photos, "photo")})` : "Details"}</Button>} />
    {open && <Dialog id="editor" title={`${open.meter}, ${day(open.readOn)}`} eyebrow={`${units(open.units)} units · ${inr(open.amount)}`} onClose={close}><FileList base={`meters/readings/${open.id}/photos`} title="Meter photos" accept="image/jpeg,image/png" hint="JPG or PNG, up to 5 MB" />
      {open.status !== "Cancelled" && (open.status === "Recorded" || owner) && !cancelling && <Button variant="danger" onClick={() => setCancelling(true)}>Cancel reading</Button>}
      {cancelling && <Card title="Cancel this reading" level={3}><p className="quiet">{open.status === "Billed" ? "Residents who were billed get a credit note." : "Enter the correct reading afterwards."}</p><Form submit="Confirm cancellation" danger cancel="Back" onCancel={() => setCancelling(false)} onSubmit={async (v) => { await send("POST", `meters/readings/${open.id}/cancel`, { reason: v.reason }); toast("Reading cancelled"); close(); }}><TextAreaField label="Reason" name="reason" maxLength={250} /></Form></Card>}</Dialog>}</>;
}

function BillRun() {
  const { propertyId, revision, changed } = useWorkspace();
  const bill = useResource<Bill>("meters/bill" + query({ propertyId }));
  useReloadOn(revision, bill.reload);
  const toast = useToast();
  return <Remote resource={bill}>{(b) => <>
    {b.count > 0 ? <><Stats label="Before you bill"><Stat label="Residents" value={b.count} /><Stat label="Total" value={inr(b.total)} /></Stats>
      <Card title="Each resident's share"><ul className="queue">{b.residents.map((r) => <li key={r.residentId}><div><strong>{r.resident}</strong>{r.lines.map((l, n) => <small key={n}>{l.meter}: {units(l.units)} units, {plural(l.days, "day")} from {day(l.fromOn)} to {day(l.readOn)}, {inr(l.amount)}</small>)}</div><strong className="nowrap">{inr(r.total)}</strong></li>)}</ul></Card>
      <Card title="Issue the bills"><Form className="inline" submit={`Bill ${plural(b.count, "resident")}`} disabled={bill.loading} onSubmit={async (v) => { const r = await send<{ added: number }>("POST", "meters/bill", { propertyId: propertyId ?? null, dueDate: v.dueDate, expectedCount: b.count, expectedTotal: b.total }); toast(`${plural(r.added, "electricity bill")} issued`); changed(); bill.reload(); }}><TextField label="Due date" name="dueDate" type="date" min={today()} defaultValue={today()} /></Form></Card></> : <EmptyState icon="bolt" title="Nothing to bill">Enter new readings first.</EmptyState>}
    {b.common.length > 0 && <Notice>Paid by the property: {b.common.map((c) => `${c.name} ${inr(c.amount)}`).join(", ")}.</Notice>}
    {b.vacant.length > 0 && <Notice>Nobody stayed there, so the property pays: {b.vacant.map((c) => `${c.name} ${inr(c.amount)}`).join(", ")}.</Notice>}
    {b.departed.length > 0 && <Alert>These residents left before this was billed, and nobody else is charged for it: {b.departed.map((d) => `${d.resident} ${inr(d.amount)}`).join(", ")}.</Alert>}
  </>}</Remote>;
}
