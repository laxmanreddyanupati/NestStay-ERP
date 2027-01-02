import { useState } from "react";
import { send } from "../../lib/api";
import { day, inr, moment, paise, rentLabel, title, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, Details, Dialog, EmptyState, Form, Remote, SelectField, TextAreaField, TextField, useToast } from "../../ui";
import { DepositMethod, indiaInstant, indiaNow, loginNews, PortalFields, type Admitted } from "../stays/common";
import type { FloorData, PanelProps, PlanBed, PlanRoom } from "./floorTypes";

type Invoice = { id: number; month: string; amount: number; balance: number; payments: { id: number; paidOn: string; amount: number; method: string; reference: string }[] };
type Stay = { id: number; name: string; phone: string; email: string | null; joinedOn: string; rent: number; rentPlan: string; deposit: number; organization: string; emergencyContact: string; photoUrl: string | null; expectedVacating: string | null; invoices: Invoice[] };
type View = "summary" | "edit" | "history" | "archive" | "profile" | "payment" | "ledger" | "transfer" | "extend" | "checkout" | "admit" | "allocate" | "Reserved" | "Maintenance" | "Inactive" | "Available";
// save closes the panel and refreshes the plan once the request succeeds. A failure stays on the form.
type Controls = { open: (view: View) => void; save: (work: Promise<unknown>) => Promise<void> };

const titles: Record<Exclude<View, "summary">, string> = {
  edit: "Edit room", archive: "Archive room", history: "Allocation history", profile: "Resident profile", payment: "Record payment", ledger: "Payment history", checkout: "Initiate checkout", transfer: "Transfer room or bed",
  extend: "Extend stay", admit: "Admit resident", allocate: "Allocate bed", Reserved: "Reserve bed", Maintenance: "Block for maintenance", Inactive: "Mark inactive", Available: "Release bed",
};
const confirm = { Reserved: "Confirm reservation", Maintenance: "Confirm maintenance", Inactive: "Confirm inactive", Available: "Release bed" };

const Rent = ({ rent }: { rent?: number }) => <TextField label="Monthly rent (₹)" name="rent" type="number" min={0} max={10000000} step="0.01" defaultValue={rent ?? 0} />;

function RoomEditor({ room, floor, propertyId, ui }: PanelProps & { ui: Controls }) {
  return (
    <Form submit="Save room" onSubmit={async (v) => {
      const photos = v.photos.split("\n").map((l) => l.trim()).filter(Boolean);
      if (photos.length > 8 || photos.some((u) => !u.startsWith("https://"))) throw new Error("Use up to eight HTTPS photo links, one per line.");
      await ui.save(send(room ? "PATCH" : "POST", room ? `admin/rooms/${room.id}` : "rooms", { propertyId: room?.propertyId ?? propertyId, number: v.number, floor: Number(v.floor), capacity: Number(v.capacity), rent: Number(v.rent), isAc: v.isAc === "yes", side: v.side, position: Number(v.position), layout: v.layout, amenities: v.amenities, photos }));
    }}>
      <TextField label="Room number" name="number" defaultValue={room?.number} maxLength={40} />
      <TextField label="Floor" name="floor" type="number" min={0} max={100} defaultValue={room?.floor ?? floor} />
      <SelectField label="Sharing type" name="capacity" defaultValue={room?.capacity ?? 2} options={Array.from({ length: 10 }, (_, i) => ({ value: i + 1, label: i ? `${i + 1} sharing` : "Single" }))} />
      <SelectField label="Cooling" name="isAc" defaultValue={room?.isAc ? "yes" : "no"} options={[{ value: "yes", label: "AC" }, { value: "no", label: "Non-AC" }]} />
      <Rent rent={room?.rent} />
      <SelectField label="Corridor side" name="side" defaultValue={room?.side} options={["Auto", "North", "South"]} />
      <TextField label="Room order" name="position" type="number" min={0} max={9999} defaultValue={room?.position ?? 0} />
      <SelectField label="Bed layout" name="layout" defaultValue={room?.layout} options={["Auto", "Rows", "Paired"]} />
      <TextAreaField label="Amenities" name="amenities" maxLength={500} defaultValue={room?.amenities} hint="Separate with commas" optional />
      <TextAreaField label="Room photo links" name="photos" defaultValue={room?.photos.join("\n")} hint="Up to eight HTTPS links, one per line. To upload photos, use the Photo library." optional />
    </Form>
  );
}

function RoomDetails({ view, ui, room, owner }: { view: View; ui: Controls; room: PlanRoom; owner: boolean }) {
  if (view === "archive") return <><p>Remove room {room.number} from the active floor plan? It must be empty.</p><Form submit="Confirm archive" danger onSubmit={() => ui.save(send("DELETE", `admin/rooms/${room.id}`))} /></>;
  if (view === "history") return <History id={room.id} />;
  return <>
    {room.photos.length > 0 && <ul className="photos">{room.photos.map((url, i) => <li key={url}><a href={url} target="_blank" rel="noopener noreferrer"><img src={url} alt={`Room ${room.number}, photo ${i + 1}`} loading="lazy" referrerPolicy="no-referrer" /></a></li>)}</ul>}
    <Details items={[["Occupied beds", `${room.beds.filter((b) => b.status === "Occupied").length} of ${room.capacity}`], ["Monthly rent", inr(room.rent)], ["Cooling", room.isAc ? "AC" : "Non-AC"], ["Bed layout", room.layout], ["Corridor side", room.side], ["Amenities", room.amenities]]} />
    <div className="actions stack">{owner && <Button variant="primary" onClick={() => ui.open("edit")}>Edit room</Button>}<Button onClick={() => ui.open("history")}>Allocation history</Button>{owner && <Button variant="danger" onClick={() => ui.open("archive")}>Archive room</Button>}</div>
  </>;
}

function History({ id }: { id: number }) {
  const events = useResource<{ bed: number; action: string; residentName: string | null; note: string; createdAt: string }[]>(`rooms/${id}/history`);
  return <Remote resource={events}>{(list) => list.length ? <ol className="timeline">{list.map((e, i) => <li key={i}><strong>Bed {e.bed} · {e.action}</strong>{e.residentName && <span>{e.residentName}</span>}{e.note && <span>{e.note}</span>}<small>{moment(e.createdAt)}</small></li>)}</ol> : <EmptyState icon="bed" title="No bed activity recorded yet" />}</Remote>;
}

function Admit({ ui, room, bed, owner }: { ui: Controls; room: PlanRoom; bed: PlanBed; owner: boolean }) {
  const [portal, setPortal] = useState(false), toast = useToast();
  return (
    <Form submit="Confirm admission" onSubmit={(v) => ui.save(send<Admitted>("POST", "residents", { name: v.name, phone: v.phone, email: v.email || null, roomId: room.id, bed: bed.number, joinedOn: v.joinedOn, rent: Number(v.rent), deposit: Number(v.deposit), expectedVacating: v.expectedVacating || null, photoUrl: v.photoUrl || null, portalEnabled: portal, portalMethod: v.portalMethod || null, depositMethod: v.depositMethod || null }).then((result) => toast(loginNews(result) || "Resident admitted. Their first invoice has been created.")))}>
      <TextField label="Full name" name="name" autoComplete="off" maxLength={150} />
      <TextField label="Mobile number" name="phone" type="tel" maxLength={30} />
      <TextField label="Email" name="email" type="email" autoComplete="off" optional />
      <TextField label="Joining date" name="joinedOn" type="date" defaultValue={today()} max={today()} />
      <Rent rent={room.rent} />
      <TextField label="Deposit (₹)" name="deposit" type="number" min={0} max={10000000} step="0.01" defaultValue="0" />
      <DepositMethod />
      <TextField label="Expected vacating date" name="expectedVacating" type="date" min={today()} optional />
      <TextField label="Profile photo URL" name="photoUrl" type="url" pattern="https://.+" maxLength={2048} placeholder="https://" optional />
      {owner && <PortalFields on={portal} onChange={setPortal} />}
    </Form>
  );
}

function Allocate({ data, room, bed, ui }: { data: FloorData; room: PlanRoom; bed: PlanBed; ui: Controls }) {
  const people = data.rooms.flatMap((r) => r.beds.filter((b) => b.residentId).map((b) => ({ value: b.residentId!, label: `${b.residentName} · ${r.property} / ${r.number} / Bed ${b.number}` })));
  if (!people.length) return <p>No current residents to move. Choose Admit resident to add someone new.</p>;
  return <><p>This releases the resident’s current bed.</p><Form submit="Confirm allocation" onSubmit={(v) => ui.save(send("POST", `residents/${v.residentId}/transfer`, { roomId: room.id, bed: bed.number, rent: Number(v.rent) }))}><SelectField label="Move resident" name="residentId" placeholder="Choose resident" defaultValue="" options={people} wide /><Rent rent={room.rent} /></Form></>;
}

function FreeBed({ view, ui, room, bed, data, owner }: { view: View; ui: Controls; room: PlanRoom; bed: PlanBed; data: FloorData; owner: boolean }) {
  if (view === "admit") return <Admit {...{ ui, room, bed, owner }} />;
  if (view === "allocate") return <Allocate {...{ ui, data, room, bed }} />;
  if (view === "Available" || view === "Reserved" || view === "Inactive" || view === "Maintenance") return <>
    {view === "Available" && <p>Release this bed for admission or transfer?</p>}
    <Form submit={confirm[view]} onSubmit={(v) => ui.save(send("PUT", `rooms/${room.id}/beds/${bed.number}`, { status: view, note: v.note ?? "", previousStatus: bed.status, previousNote: bed.note, until: v.until ? indiaInstant(v.until) : null }))}>
      {view !== "Available" && <TextAreaField label={view === "Reserved" ? "Guest name or reservation details" : "Reason"} name="note" maxLength={200} optional={view !== "Reserved"} />}
      {view === "Reserved" && <TextField label="Hold until" name="until" type="datetime-local" min={indiaNow()} hint="The bed is freed then. Blank keeps it until you release it." optional wide />}
    </Form>
  </>;
  return <>
    <Details items={[["Monthly rent", inr(room.rent)], ["Room", `${room.capacity === 1 ? "Single" : `${room.capacity} sharing`} · ${room.isAc ? "AC" : "Non-AC"}`], ...(bed.note ? [["Note", bed.note] as [string, string]] : []), ["Amenities", room.amenities]]} />
    <div className="actions stack">
      {bed.status === "Available" ? <>
        <Button variant="primary" onClick={() => ui.open("admit")}>Admit resident</Button><Button onClick={() => ui.open("allocate")}>Allocate bed</Button><Button onClick={() => ui.open("Reserved")}>Reserve bed</Button>
        {owner && <><Button onClick={() => ui.open("Maintenance")}>Block for maintenance</Button><Button onClick={() => ui.open("Inactive")}>Mark inactive</Button></>}
      </> : owner || bed.status === "Reserved" ? <Button variant="primary" onClick={() => ui.open("Available")}>Release bed</Button> : <p>Only the owner can release this bed.</p>}
    </div>
  </>;
}

function Transfer({ data, ui, stay }: { data: FloorData; ui: Controls; stay: Stay }) {
  const [roomId, setRoomId] = useState("");
  const rooms = data.rooms.filter((r) => r.beds.some((b) => b.status === "Available")), room = rooms.find((r) => String(r.id) === roomId);
  if (!rooms.length) return <p>There are no available beds for transfer.</p>;
  return (
    <Form submit="Confirm transfer" onSubmit={(v) => ui.save(send("POST", `residents/${stay.id}/transfer`, { roomId: Number(v.roomId), bed: Number(v.bed), rent: Number(v.rent) }))}>
      <SelectField label="New room" name="roomId" placeholder="Choose room" value={roomId} onChange={(e) => setRoomId(e.target.value)} options={rooms.map((r) => ({ value: r.id, label: `${r.property} · Room ${r.number}` }))} wide />
      <SelectField key={roomId} label="New bed" name="bed" placeholder="Choose bed" disabled={!room} defaultValue="" options={(room?.beds ?? []).filter((b) => b.status === "Available").map((b) => ({ value: b.number, label: `Bed ${b.number}` }))} />
      {room && <Rent key={"rent" + room.id} rent={room.rent} />}
    </Form>
  );
}

function Payment({ ui, invoices }: { ui: Controls; invoices: Invoice[] }) {
  const unpaid = invoices.filter((i) => i.balance > 0);
  const [id, setId] = useState(String(unpaid[0]?.id ?? ""));
  const invoice = unpaid.find((i) => String(i.id) === id);
  if (!invoice) return <p>All rent invoices are settled.</p>;
  return (
    <Form submit="Confirm payment" onSubmit={(v, _, key) => ui.save(send("POST", "payments", { invoiceId: invoice.id, amount: Number(v.amount), method: v.method, paidOn: v.paidOn, reference: v.reference }, key))}>
      <SelectField label="Invoice" name="invoiceId" value={id} onChange={(e) => setId(e.target.value)} options={unpaid.map((i) => ({ value: i.id, label: `${i.month} · ${inr(i.balance)} due` }))} wide />
      <TextField key={invoice.id} label="Amount (₹)" name="amount" type="number" min={0.01} max={invoice.balance} step="0.01" defaultValue={invoice.balance} />
      <SelectField label="Payment method" name="method" options={["UPI", "Cash", "Bank transfer", "Card"]} />
      <TextField label="Paid on" name="paidOn" type="date" max={today()} defaultValue={today()} />
      <TextField label="Reference" name="reference" maxLength={200} optional />
    </Form>
  );
}

function Checkout({ stay, due, ui }: { stay: Stay; due: number; ui: Controls }) {
  const [damage, setDamage] = useState("0");
  const left = paise(stay.deposit) - due, refund = (left - paise(damage)) / 100;
  if (left < 0) return <><p>Collect {inr(-left / 100)} in excess rent before checkout.</p><Button variant="primary" onClick={() => ui.open("payment")}>Record payment</Button></>;
  return <>
    <p>Check out {stay.name} and release this bed?</p>
    <Details items={[["Deposit", inr(stay.deposit)], ["Apply to rent", inr(due / 100)]]} />
    <Form submit="Confirm checkout" danger disabled={refund < 0} footer={<strong aria-live="polite" className="refund">Refund {inr(Math.max(0, refund))}</strong>} onSubmit={(v) => ui.save(send("POST", `residents/${stay.id}/checkout`, { checkoutDate: v.checkoutDate, applyRent: due / 100, damage: Number(v.damage), refund }))}>
      <TextField label="Checkout date" name="checkoutDate" type="date" defaultValue={today()} min={stay.joinedOn} max={today()} />
      <TextField label="Damage deduction (₹)" name="damage" type="number" min={0} max={left / 100} step="0.01" value={damage} onChange={(e) => setDamage(e.target.value)} />
    </Form>
  </>;
}

function Occupied({ view, ui, stay, data }: { view: View; ui: Controls; stay: Stay; data: FloorData }) {
  const due = stay.invoices.reduce((n, i) => n + paise(i.balance), 0);
  switch (view) {
    case "transfer": return <Transfer {...{ ui, stay, data }} />;
    case "payment": return <Payment ui={ui} invoices={stay.invoices} />;
    case "checkout": return <Checkout {...{ ui, due, stay }} />;
    case "ledger": {
      const payments = stay.invoices.flatMap((i) => i.payments.map((p) => ({ ...p, month: i.month }))).sort((a, b) => b.paidOn.localeCompare(a.paidOn) || b.id - a.id);
      return payments.length ? <ol className="timeline">{payments.map((p) => <li key={p.id}><strong>{inr(p.amount)} · {p.method}</strong><span>{day(p.paidOn)} · Invoice {p.month}</span>{p.reference && <small>{p.reference}</small>}</li>)}</ol> : <EmptyState icon="receipt" title="No payments recorded yet" />;
    }
    case "extend": return <Form submit="Save stay" onSubmit={(v) => ui.save(send("PATCH", `residents/${stay.id}/stay`, { expectedVacating: v.expectedVacating, photoUrl: stay.photoUrl }))}><TextField label="Expected vacating date" name="expectedVacating" type="date" min={stay.expectedVacating && stay.expectedVacating > today() ? stay.expectedVacating : today()} defaultValue={stay.expectedVacating ?? ""} wide /></Form>;
  }
  const partial = stay.invoices.some((i) => i.balance > 0 && i.balance < i.amount);
  return <>
    <div className="person"><span className="avatar" aria-hidden="true">{stay.name.trim()[0]?.toUpperCase()}</span><div><strong>{stay.name}</strong><a href={"tel:" + stay.phone}>{stay.phone}</a></div>{view === "summary" && <Button variant="link" onClick={() => ui.open("profile")}>View profile</Button>}</div>
    <Details items={[["Outstanding balance", inr(due / 100)], ["Rent status", <Badge key="r">{!stay.invoices.length ? "No invoices" : !due ? "Paid" : partial ? "Partial" : "Unpaid"}</Badge>], [rentLabel(stay.rentPlan), inr(stay.rent)], ["Security deposit", inr(stay.deposit)], ["Joining date", day(stay.joinedOn)], ["Expected vacating", stay.expectedVacating ? day(stay.expectedVacating) : "Open-ended"],
      ...(view === "profile" ? [["Email", stay.email], [title("organization"), stay.organization], ["Emergency contact", stay.emergencyContact]] as [string, string | null][] : [])]} />
    {view === "profile" && <Form submit="Save photo" onSubmit={(v) => ui.save(send("PATCH", `residents/${stay.id}/stay`, { expectedVacating: null, photoUrl: v.photoUrl || null }))}><TextField label="Profile photo URL" name="photoUrl" type="url" pattern="https://.+" maxLength={2048} defaultValue={stay.photoUrl ?? ""} placeholder="https://" optional wide /></Form>}
    {view === "summary" && <div className="actions stack"><Button variant="primary" disabled={!due} onClick={() => ui.open("payment")}>Record payment</Button><Button onClick={() => ui.open("ledger")}>Payment history</Button><Button onClick={() => ui.open("transfer")}>Transfer room or bed</Button><Button onClick={() => ui.open("extend")}>Extend stay</Button><Button variant="danger" onClick={() => ui.open("checkout")}>Initiate checkout</Button></div>}
  </>;
}

function StayDetails({ id, ...rest }: { id: number; view: View; ui: Controls; data: FloorData }) {
  const stay = useResource<Stay>(`residents/${id}/stay`);
  return <Remote resource={stay}>{(s) => <Occupied {...rest} stay={s} />}</Remote>;
}

export default function FloorPanel(props: PanelProps) {
  const { bed, room, floor, propertyId, owner, data, close, refresh } = props;
  const [view, setView] = useState<View>("summary");
  const ui: Controls = { open: setView, async save(work) { await work; refresh(); close(); } };
  const property = room?.property ?? data.properties.find((p) => p.id === propertyId)?.name;
  return (
    <Dialog drawer title={room ? `Room ${room.number}${bed ? ` · Bed ${bed.number}` : ""}` : "Add room"} eyebrow={`${property} · Floor ${room?.floor ?? floor}`} onClose={close} closeLabel="Close panel">
      <div className="panel-top">{view !== "summary" && <Button variant="link" onClick={() => setView("summary")}>← Back</Button>}{bed && <Badge tone={bed.status === "Available" ? "good" : bed.status === "Occupied" ? "neutral" : "warn"}>{bed.status}</Badge>}</div>
      {view !== "summary" && <h3>{titles[view]}</h3>}
      {!room || view === "edit" ? owner && <RoomEditor {...props} ui={ui} /> : !bed ? <RoomDetails {...{ view, ui, room, owner }} /> : bed.residentId ? <StayDetails id={bed.residentId} {...{ view, ui, data }} /> : <FreeBed {...{ view, ui, room, bed, data, owner }} />}
    </Dialog>
  );
}
