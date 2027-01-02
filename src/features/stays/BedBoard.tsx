import { useEffect, useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, inr, moment, plural } from "../../lib/format";
import { useDebounced, useReloadOn, useResource } from "../../lib/hooks";
import { Badge, Button, Details, Dialog, EmptyState, Form, PageHeader, Remote, TextField, useToast } from "../../ui";
import FloorPanel from "../properties/FloorPanel";
import type { FloorData } from "../properties/floorTypes";
import { sharingName } from "./common";

type Bed = { number: number; label: string; customLabel: string; ownRent: number | null; rent: number; status: string; residentId: number | null; residentName: string | null; leavingOn: string | null; note: string; until: string | null; heldFor: string | null };
type Room = { id: number; propertyId: number; property: string; number: string; name: string; floor: number; floorName: string; capacity: number; rent: number; deposit: number; isAc: boolean; amenities: string; condition: string; beds: Bed[] };
type Data = { page: number; pageSize: number; total: number; totals: Record<"beds" | "available" | "occupied" | "underNotice" | "reserved" | "maintenance" | "blocked", number>; items: Room[] };
const STATUSES = [["Available", "available"], ["Occupied", "occupied"], ["Under notice", "underNotice"], ["Reserved", "reserved"], ["Maintenance", "maintenance"], ["Blocked", "blocked"]] as const;
const RENTS: [string, string, string][] = [["Up to ₹6,000", "", "6000"], ["₹6,000 to ₹10,000", "6000", "10000"], ["₹10,000 to ₹15,000", "10000", "15000"], ["Over ₹15,000", "15000", ""]];

export default function BedBoard() {
  const { propertyId, revision, go, owner } = useWorkspace();
  const [text, setText] = useState("");
  const [f, setF] = useState({ floor: "", sharing: "", ac: "", rent: "", condition: "", status: "" });
  const [page, setPage] = useState(1);
  const [chosen, setChosen] = useState<{ room: Room; bed: Bed }>();
  const [details, setDetails] = useState<number>();
  const search = useDebounced(text.trim());
  const [, from, to] = RENTS[Number(f.rent || -1)] ?? [];
  const criteria = query({ propertyId, search, status: f.status, floor: f.floor, sharing: f.sharing, ac: f.ac, condition: f.condition, rentFrom: from, rentTo: to });
  useEffect(() => setPage(1), [criteria]);
  const board = useResource<Data>("beds/board" + (criteria ? criteria + "&" : "?") + `page=${page}&pageSize=24`);
  useReloadOn(revision, board.reload);
  const pick = (key: keyof typeof f, value: string) => setF((x) => ({ ...x, [key]: value }));
  const filtered = !!search || Object.values(f).some(Boolean);
  const Select = ({ name, label, options }: { name: keyof typeof f; label: string; options: [string, string][] }) => <select aria-label={label} value={f[name]} onChange={(e) => pick(name, e.target.value)}><option value="">{label}</option>{options.map(([v, l]) => <option key={v} value={v}>{l}</option>)}</select>;
  return (
    <>
      <PageHeader title="Bed board" sub="Every bed and who is in it. Choose a bed to act on it."><Button icon="plan" onClick={() => go("Floor plan")}>Open floor plan</Button><Button icon="calendar" onClick={() => go("Vacancies")}>Vacancies</Button></PageHeader>
      <div className="filters" role="group" aria-label="Filter beds">
        <input type="search" aria-label="Search beds" placeholder="Search room, bed or resident" value={text} onChange={(e) => setText(e.target.value)} />
        {Select({ name: "floor", label: "Any floor", options: Array.from({ length: 21 }, (_, i) => [String(i), i ? `Floor ${i}` : "Ground floor"]) })}
        {Select({ name: "sharing", label: "Any sharing", options: [1, 2, 3, 4, 5, 6].map((n) => [String(n), sharingName(n)]) })}
        {Select({ name: "ac", label: "Any cooling", options: [["true", "AC"], ["false", "Non-AC"]] })}
        {Select({ name: "rent", label: "Any rent", options: RENTS.map((r, i) => [String(i), r[0]]) })}
        {Select({ name: "condition", label: "Any condition", options: ["Good", "Needs attention", "Under repair"].map((c) => [c, c]) })}
        {filtered && <Button variant="link" onClick={() => { setText(""); setF({ floor: "", sharing: "", ac: "", rent: "", condition: "", status: "" }); }}>Clear filters</Button>}
      </div>
      <Remote resource={board} rows={6}>{(d) => {
        const groups = new Map<string, Room[]>();
        for (const room of d.items) { const key = `${room.propertyId}/${room.floor}`; groups.set(key, [...(groups.get(key) ?? []), room]); }
        return <>
          <div className="statuses" role="group" aria-label="Beds by status">{STATUSES.map(([name, key]) => <button type="button" key={name} data-bed={name} aria-pressed={f.status === name} onClick={() => pick("status", f.status === name ? "" : name)}><i className="dot" aria-hidden="true" />{name} <b>{d.totals[key]}</b></button>)}</div>
          {!d.items.length && <EmptyState icon="bed" title={filtered ? "No rooms match these filters" : "No rooms yet"}>{!filtered && owner && <Button onClick={() => go("Rooms")}>Add rooms</Button>}</EmptyState>}
          {[...groups.values()].map((rooms) => (
            <section key={`${rooms[0].propertyId}/${rooms[0].floor}`} aria-label={`${rooms[0].property}, ${rooms[0].floorName}`}>
              <div className="floor-head"><h2>{rooms[0].property} · {rooms[0].floorName}</h2><small>{plural(rooms.length, "room")} shown</small></div>
              <div className="room-grid">{rooms.map((room) => (
                <article className="room-card" key={room.id}>
                  <header><button type="button" aria-label={`Room ${room.number} details`} onClick={() => setDetails(room.id)}>Room {room.number}{room.name && <small>{room.name}</small>}</button><div>{room.condition !== "Good" && <Badge tone="warn">{room.condition}</Badge>}</div></header>
                  <p className="quiet">{sharingName(room.capacity)} · {room.isAc ? "AC" : "Non-AC"} · {inr(room.rent)}</p>
                  <div className="bed-list">{room.beds.map((bed) => <BedButton key={bed.number} bed={bed} open={() => setChosen({ room, bed })} />)}</div>
                </article>
              ))}</div>
            </section>
          ))}
          {d.total > d.pageSize && <div className="pager"><span>{`${(d.page - 1) * d.pageSize + 1}–${Math.min(d.page * d.pageSize, d.total)} of ${plural(d.total, "room")}`}</span><Button disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button><Button disabled={page * d.pageSize >= d.total} onClick={() => setPage(page + 1)}>Next</Button></div>}
          {details && d.items.some((r) => r.id === details) && <RoomDialog room={d.items.find((r) => r.id === details)!} close={() => setDetails(undefined)} />}
        </>;
      }}</Remote>
      {chosen && (chosen.bed.heldFor ? <Held {...chosen} close={() => setChosen(undefined)} /> : <BedActions {...chosen} close={() => setChosen(undefined)} />)}
    </>
  );
}

function BedButton({ bed, open }: { bed: Bed; open: () => void }) {
  const person = bed.residentName ?? (bed.status === "Reserved" ? bed.note : "");
  const facts = [bed.ownRent !== null && inr(bed.ownRent), bed.leavingOn && `leaves ${day(bed.leavingOn)}`, bed.until && `until ${moment(bed.until)}`, bed.status === "Maintenance" && bed.note].filter(Boolean);
  return (
    <button type="button" data-bed={bed.status} onClick={open}>
      {/* The spoken name. What is drawn below repeats it for sighted users. */}
      <span className="sr-only">{[`Bed ${bed.label}`, bed.status, person, ...facts].filter(Boolean).join(", ")}</span>
      <i className="dot" aria-hidden="true" /><strong aria-hidden="true">{person || bed.label}</strong><span aria-hidden="true">{bed.status}</span>
      <small aria-hidden="true">{[person && bed.label, ...facts].filter(Boolean).join(" · ")}</small>
    </button>
  );
}

// The same panel as the floor plan, so every action on a bed works in one way.
function BedActions({ room, bed, close }: { room: Room; bed: Bed; close: () => void }) {
  const { owner, go, changed } = useWorkspace();
  const plan = useResource<{ floorPlan: FloorData }>(`dashboard?propertyId=${room.propertyId}`);
  const data = plan.data?.floorPlan, planRoom = data?.rooms.find((r) => r.id === room.id), planBed = planRoom?.beds.find((b) => b.number === bed.number);
  if (!data || !planRoom || !planBed) return <Dialog drawer title={`Room ${room.number} · ${bed.label}`} onClose={close} closeLabel="Close panel"><Remote resource={plan} rows={3}>{() => <p>This bed has changed. Close this and refresh.</p>}</Remote></Dialog>;
  return <FloorPanel data={data} owner={owner} go={go} refresh={changed} room={planRoom} bed={planBed} propertyId={room.propertyId} floor={room.floor} close={close} />;
}

function Held({ room, bed, close }: { room: Room; bed: Bed; close: () => void }) {
  const { go } = useWorkspace();
  const registration = bed.heldFor === "registration", move = bed.note.startsWith("Move: ");
  return <Dialog drawer title={`Room ${room.number} · ${bed.label}`} eyebrow={room.property} onClose={close} closeLabel="Close panel">
    <Badge>{bed.status}</Badge><Details items={[["Held for", bed.note], ["Until", bed.until ? moment(bed.until) : "Move-in"], ["Monthly rent", inr(bed.rent)]]} />
    <p>{registration ? "This bed is kept for an online registration." : move ? "This bed is kept for a planned move." : "This bed is kept for a booking."} Change it there.</p>
    <Button variant="primary" onClick={() => go(registration ? "Onboarding" : move ? "Transfers" : "Bookings")}>{registration ? "Open onboarding" : move ? "Open transfers" : "Open bookings"}</Button>
  </Dialog>;
}

function RoomDialog({ room, close }: { room: Room; close: () => void }) {
  const { owner, changed } = useWorkspace();
  const toast = useToast();
  return <Dialog title={`Room ${room.number}${room.name ? ` · ${room.name}` : ""}`} eyebrow={`${room.property} · ${room.floorName}`} onClose={close} wide>
    <Details items={[["Sharing", sharingName(room.capacity)], ["Cooling", room.isAc ? "AC" : "Non-AC"], ["Monthly rent", inr(room.rent)], ["Deposit", room.deposit ? inr(room.deposit) : "Property default"], ["Condition", room.condition], ["Amenities", room.amenities]]} />
    <h3>Beds</h3>
    {owner ? room.beds.map((b) => <Form key={b.number + b.customLabel + b.ownRent} className="inline" submit={`Save bed ${b.number}`} onSubmit={async (v) => { await send("PUT", `rooms/${room.id}/beds/${b.number}/profile`, { label: v.label, rent: v.rent ? Number(v.rent) : null }); toast("Bed saved"); changed(); }}>
      <TextField label={`Bed ${b.number} label`} name="label" maxLength={40} defaultValue={b.customLabel} placeholder={b.label} optional /><TextField label={`Bed ${b.number} rent (₹)`} name="rent" type="number" min={0} step="0.01" defaultValue={b.ownRent ?? ""} placeholder={String(room.rent)} optional />
    </Form>) : <ul className="queue">{room.beds.map((b) => <li key={b.number}><span>{b.label}</span><small>{inr(b.rent)}</small></li>)}</ul>}
  </Dialog>;
}
