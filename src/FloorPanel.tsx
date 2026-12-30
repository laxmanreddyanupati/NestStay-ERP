import { useEffect, useRef, useState, type ReactNode } from "react";
import { request } from "./api";
import type { FloorData, PanelProps, PlanBed, PlanRoom } from "./floorTypes";
import "./floorPanel.css";

type Invoice = {
  id: number;
  month: string;
  amount: number;
  balance: number;
  payments: { paidOn: string; amount: number; method: string; reference: string }[];
};

type Stay = {
  id: number;
  name: string;
  phone: string;
  email: string | null;
  joinedOn: string;
  rent: number;
  deposit: number;
  organization: string;
  emergencyContact: string;
  photoUrl: string | null;
  expectedVacating: string | null;
  invoices: Invoice[];
};

type Allocation = {
  bed: number;
  action: string;
  residentName: string | null;
  note: string;
  createdAt: string;
};

const inr = new Intl.NumberFormat("en-IN", {
  style: "currency", currency: "INR", minimumFractionDigits: 0, maximumFractionDigits: 2,
});
const money = (value: number) => inr.format(value);
const paise = (value: number) => Math.round(value * 100);
const today = () => new Date().toLocaleDateString("sv-SE", { timeZone: "Asia/Kolkata" });
const date = (value: string) => new Date(value).toLocaleDateString("en-IN", {
  day: "numeric", month: "short", year: "numeric", timeZone: "Asia/Kolkata",
});

type View = "summary" | "edit" | "history" | "archive" | "profile" | "payment" | "ledger"
  | "transfer" | "extend" | "checkout" | "admit" | "allocate" | "Reserved" | "Maintenance"
  | "Inactive" | "Available";

type Controls = {
  view: View;
  open: (view: View) => void;
  submit: (operation: () => Promise<unknown>) => void;
  busy: boolean;
  error: string;
};

function Load<T>({ path, children }: { path: string; children: (data: T) => ReactNode }) {
  const [result, setResult] = useState<T>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let active = true;
    setError("");
    setResult(undefined);
    request<T>(path)
      .then(value => { if (active) setResult(value); })
      .catch(e => { if (active) setError(e.message); });
    return () => { active = false; };
  }, [path, attempt]);
  if (error) return (
    <div role="alert">
      <p>{error}</p>
      <button onClick={() => setAttempt(value => value + 1)}>Retry</button>
    </div>
  );
  if (!result) return <p role="status">Loading details…</p>;
  return children(result);
}

function Form({ ui, label, save, children, destructive }: {
  ui: Controls;
  label: string;
  save: (values: Record<string, string>) => Promise<unknown>;
  children: ReactNode;
  destructive?: boolean;
}) {
  return (
    <form onSubmit={event => {
      event.preventDefault();
      const values: Record<string, string> = {};
      for (const [key, value] of new FormData(event.currentTarget)) {
        values[key] = key === "temporaryPassword" ? String(value) : String(value).trim();
      }
      ui.submit(() => save(values));
    }}>
      <fieldset disabled={ui.busy}>{children}</fieldset>
      {ui.error && <p role="alert">{ui.error}</p>}
      <button className={destructive ? "fpd-danger" : "fpd-primary"} disabled={ui.busy}>
        {ui.busy ? "Saving…" : label}
      </button>
    </form>
  );
}

function Rate({ rent }: { rent: number }) {
  return <label>Monthly rent (₹)
    <input type="number" name="rent" defaultValue={rent} min="0" max="10000000" step="0.01" required />
  </label>;
}

function ProfilePhoto({ url }: { url?: string | null }) {
  return <label>Profile photo URL
    <input type="url" name="photoUrl" pattern="https://.+" maxLength={2048} defaultValue={url ?? ""} placeholder="https://" />
  </label>;
}

function Detail({ title, children }: { title: string; children: ReactNode }) {
  return <div><dt>{title}</dt><dd>{children}</dd></div>;
}

function RoomEditor({ room, floor, propertyId, ui }: PanelProps & { ui: Controls }) {
  return <Form ui={ui} label="Save room" save={v => {
    const photos = v.photos.split("\n").map(line => line.trim()).filter(Boolean);
    if (photos.length > 8 || photos.some(url => !url.startsWith("https://") || url.length > 2048))
      throw new Error("Use up to eight HTTPS photo links, one per line.");
    return request(room ? "admin/rooms/" + room.id : "rooms", room ? "PATCH" : "POST", {
      propertyId: room?.propertyId ?? propertyId,
      number: v.number, floor: Number(v.floor), capacity: Number(v.capacity),
      rent: Number(v.rent), isAc: v.isAc === "yes", side: v.side,
      position: Number(v.position), layout: v.layout, amenities: v.amenities, photos,
    });
  }}>
    <div className="fpd-pair">
      <label>Room number<input name="number" defaultValue={room?.number} required maxLength={40} /></label>
      <label>Floor<input name="floor" type="number" min={0} max={100} defaultValue={room?.floor ?? floor} required /></label>
    </div>
    <div className="fpd-pair">
      <label>Sharing type
        <select name="capacity" defaultValue={room?.capacity ?? 2}>
          {Array.from({ length: 10 }, (_, i) => (
            <option key={i} value={i + 1}>{i === 0 ? "Single" : (i + 1) + " sharing"}</option>
          ))}
        </select>
      </label>
      <label>Cooling
        <select name="isAc" defaultValue={room?.isAc ? "yes" : "no"}>
          <option value="yes">AC</option><option value="no">Non-AC</option>
        </select>
      </label>
    </div>
    <Rate rent={room?.rent ?? 0} />
    <h3>Floor plan</h3>
    <div className="fpd-pair">
      <label>Corridor side
        <select name="side" defaultValue={room?.side}>
          <option>Auto</option><option>North</option><option>South</option>
        </select>
      </label>
      <label>Room order<input type="number" name="position" min={0} max={9999} defaultValue={room?.position ?? 0} required /></label>
    </div>
    <label>Bed layout
      <select name="layout" defaultValue={room?.layout}>
        <option>Auto</option><option>Rows</option><option>Paired</option>
      </select>
    </label>
    <label>Amenities<textarea rows={2} name="amenities" maxLength={500} defaultValue={room?.amenities} /></label>
    <label>Room photos
      <textarea name="photos" rows={3} placeholder="https://" defaultValue={room?.photos.join("\n")} />
      <small>Up to eight HTTPS links, one per line</small>
    </label>
  </Form>;
}

function RoomDetails({ ui, room, owner }: { ui: Controls; room: PlanRoom; owner: boolean }) {
  if (ui.view === "archive") return (
    <Form ui={ui} label="Confirm archive" destructive save={() => request("admin/rooms/" + room.id, "DELETE")}>
      <p>Remove room {room.number} from the active floor plan?</p>
    </Form>
  );
  if (ui.view === "history") return (
    <Load<Allocation[]> path={"rooms/" + room.id + "/history"}>
      {items => items.length ? (
        <ol className="fpd-list">
          {items.map((item, i) => (
            <li key={i}>
              <strong>Bed {item.bed} · {item.action}</strong>
              {item.residentName && <span>{item.residentName}</span>}
              {item.note && <span>{item.note}</span>}
              <small>{new Date(item.createdAt).toLocaleString("en-IN", {
                dateStyle: "medium", timeStyle: "short", timeZone: "Asia/Kolkata",
              })}</small>
            </li>
          ))}
        </ol>
      ) : <p>No bed activity recorded yet.</p>}
    </Load>
  );
  const occupied = room.beds.filter(b => b.status === "Occupied").length;
  return <>
    {room.photos.length > 0 && <div className="fpd-photos">
      {room.photos.map((url, i) => (
        <a key={i} href={url} target="_blank" rel="noopener noreferrer">
          <img src={url} alt={"Room " + room.number + ", photo " + (i + 1)} loading="lazy" referrerPolicy="no-referrer" />
        </a>
      ))}
    </div>}
    <div className="fpd-amount">
      <div><small>Occupied beds</small><strong>{occupied} of {room.capacity}</strong></div>
      <div><small>Monthly rent</small><strong>{money(room.rent)}</strong></div>
    </div>
    <dl>
      <Detail title="Cooling">{room.isAc ? "AC" : "Non-AC"}</Detail>
      <Detail title="Bed layout">{room.layout}</Detail>
      <Detail title="Corridor side">{room.side}</Detail>
      <Detail title="Room order">{room.position}</Detail>
    </dl>
    {room.amenities && <p className="fpd-note">{room.amenities}</p>}
    <div className="fpd-actions">
      {owner && <button className="fpd-primary" onClick={() => ui.open("edit")}>Edit room</button>}
      <button onClick={() => ui.open("history")}>Allocation history</button>
      {owner && <button className="fpd-text-danger" onClick={() => ui.open("archive")}>Archive room</button>}
    </div>
  </>;
}

function Admit({ ui, room, bed, owner }: { ui: Controls; room: PlanRoom; bed: PlanBed; owner: boolean }) {
  const [portal, setPortal] = useState(false);
  return (
    <Form ui={ui} label="Confirm admission" save={v => request("residents", "POST", {
      name: v.name, phone: v.phone, email: v.email || null, roomId: room.id, bed: bed.number,
      joinedOn: v.joinedOn, rent: Number(v.rent), deposit: Number(v.deposit),
      expectedVacating: v.expectedVacating || null, photoUrl: v.photoUrl || null,
      portalEnabled: portal, temporaryPassword: v.temporaryPassword,
    })}>
      <label>Full name<input name="name" autoComplete="off" required maxLength={150} /></label>
      <label>Mobile number<input name="phone" type="tel" required maxLength={30} /></label>
      <label>Email<input name="email" type="email" autoComplete="off" required={portal} /></label>
      <label>Joining date<input name="joinedOn" type="date" defaultValue={today()} max={today()} required /></label>
      <div className="fpd-pair">
        <Rate rent={room.rent} />
        <label>Deposit (₹)<input name="deposit" type="number" min="0" max="10000000" step="0.01" defaultValue="0" required /></label>
      </div>
      <label>Expected vacating date<input name="expectedVacating" type="date" min={today()} /></label>
      <ProfilePhoto />
      {owner && <label className="fpd-check">
        <input type="checkbox" checked={portal} onChange={event => setPortal(event.target.checked)} />
        Enable resident login
      </label>}
      {portal && <label>Temporary password
        <input type="password" name="temporaryPassword" minLength={12} required autoComplete="new-password" />
        <small>Use at least 12 characters with uppercase, lowercase, a number and a symbol.</small>
      </label>}
    </Form>
  );
}

function Allocate({ data, room, bed, ui }: {
  data: FloorData; room: PlanRoom; bed: PlanBed; ui: Controls;
}) {
  const occupied = data.rooms.flatMap(source =>
    source.beds.filter(b => b.status === "Occupied" && b.residentId).map(b => ({
      id: b.residentId,
      label: b.residentName + " · " + source.property + " / " + source.number + " / Bed " + b.number,
    })),
  );
  if (!occupied.length) return <p>No current residents to move. Choose Admit resident to add someone new.</p>;
  return (
    <Form ui={ui} label="Confirm allocation" save={v => request("residents/" + v.residentId + "/transfer", "POST", {
      roomId: room.id, bed: bed.number, rent: Number(v.rent),
    })}>
      <label>Move resident
        <select name="residentId" required defaultValue="">
          <option value="" disabled>Choose resident</option>
          {occupied.map(res => <option key={res.id} value={res.id!}>{res.label}</option>)}
        </select>
      </label>
      <Rate rent={room.rent} />
      <p>This allocation will release the resident’s current bed.</p>
    </Form>
  );
}

const bedActions = {
  Reserved: ["Reserve bed", "Confirm reservation"],
  Maintenance: ["Block for maintenance", "Confirm maintenance"],
  Inactive: ["Mark inactive", "Confirm inactive"],
  Available: ["Release bed", "Release bed"],
};

function Unoccupied({ ui, room, bed, data, owner }: {
  ui: Controls; room: PlanRoom; bed: PlanBed; data: FloorData; owner: boolean;
}) {
  if (ui.view === "admit") return <Admit {...{ ui, room, bed, owner }} />;
  if (ui.view === "allocate") return <Allocate {...{ ui, data, room, bed }} />;
  const status = ui.view;
  if (status === "Available" || status === "Reserved" || status === "Inactive" || status === "Maintenance")
    return <Form ui={ui} label={bedActions[status][1]} save={v => request(
      "rooms/" + room.id + "/beds/" + bed.number, "PUT", {
        status, note: v.note ?? "", previousStatus: bed.status, previousNote: bed.note,
      },
    )}>
      {status === "Available" ? <p>Release this bed for admission or transfer?</p> : (
        <label>{status === "Reserved" ? "Guest name or reservation details" : "Reason"}
          <textarea rows={3} name="note" maxLength={200} required={status === "Reserved"} />
        </label>
      )}
    </Form>;
  return <>
    <div className="fpd-amount">
      <div><small>Monthly rent</small><strong>{money(room.rent)}</strong></div>
      <div><small>{room.isAc ? "AC" : "Non-AC"}</small><strong>{room.capacity === 1 ? "Single" : room.capacity + " sharing"}</strong></div>
    </div>
    {bed.note && <p className="fpd-note">{bed.note}</p>}
    {room.amenities && <p>{room.amenities}</p>}
    <div className="fpd-actions">
      {bed.status === "Available" ? <>
        <button className="fpd-primary" onClick={() => ui.open("admit")}>Admit resident</button>
        <button onClick={() => ui.open("allocate")}>Allocate bed</button>
        <button onClick={() => ui.open("Reserved")}>Reserve bed</button>
        {owner && <>
          <button onClick={() => ui.open("Maintenance")}>Block for maintenance</button>
          <button onClick={() => ui.open("Inactive")}>Mark inactive</button>
        </>}
      </> : (owner || bed.status === "Reserved") && (
        <button className="fpd-primary" onClick={() => ui.open("Available")}>Release bed</button>
      )}
    </div>
  </>;
}

function Transfer({ data, ui, stay }: { data: FloorData; ui: Controls; stay: Stay }) {
  const [roomId, setRoomId] = useState<number>();
  const choices = data.rooms.filter(room => room.beds.some(b => b.status === "Available"));
  const room = choices.find(choice => choice.id === roomId);
  if (!choices.length) return <p>There are no available beds for transfer.</p>;
  return <Form ui={ui} label="Confirm transfer" save={v => request("residents/" + stay.id + "/transfer", "POST", {
    roomId: Number(v.roomId), bed: Number(v.bed), rent: Number(v.rent),
  })}>
    <label>New room
      <select name="roomId" required value={room?.id ?? ""} onChange={event => setRoomId(Number(event.target.value))}>
        <option disabled value="">Choose room</option>
        {choices.map(dest => (
          <option key={dest.id} value={dest.id}>{dest.property} · Room {dest.number}</option>
        ))}
      </select>
    </label>
    <label>New bed
      <select name="bed" required key={room?.id} disabled={!room} defaultValue="">
        <option disabled value="">Choose bed</option>
        {room?.beds.filter(b => b.status === "Available").map(b => (
          <option key={b.number} value={b.number}>Bed {b.number}</option>
        ))}
      </select>
    </label>
    {room && <Rate key={room.id} rent={room.rent} />}
  </Form>;
}

function Collect({ ui, invoices }: { ui: Controls; invoices: Invoice[] }) {
  const unpaid = invoices.filter(i => i.balance > 0);
  const [id, setId] = useState(unpaid[0]?.id);
  const invoice = unpaid.find(i => i.id === id);
  if (!invoice) return <p>All rent invoices are settled.</p>;
  return <Form ui={ui} label="Confirm payment" save={v => request("payments", "POST", {
    invoiceId: invoice.id, amount: Number(v.amount), method: v.method, paidOn: v.paidOn, reference: v.reference,
  })}>
    <label>Invoice
      <select name="invoiceId" value={invoice.id} onChange={event => setId(Number(event.target.value))}>
        {unpaid.map(i => <option value={i.id} key={i.id}>{i.month} · {money(i.balance)} due</option>)}
      </select>
    </label>
    <label>Amount (₹)
      <input key={invoice.id} name="amount" type="number" min="0.01" step="0.01" max={invoice.balance} required defaultValue={invoice.balance} />
    </label>
    <label>Payment method
      <select name="method">
        <option>UPI</option><option>Cash</option><option>Bank transfer</option><option>Card</option>
      </select>
    </label>
    <label>Paid on<input type="date" name="paidOn" max={today()} defaultValue={today()} required /></label>
    <label>Reference<input name="reference" /></label>
  </Form>;
}

function PaymentHistory({ invoices }: { invoices: Invoice[] }) {
  const payments = invoices.flatMap(invoice => invoice.payments.map(payment => ({
    ...payment, month: invoice.month,
  }))).sort((a, b) => b.paidOn.localeCompare(a.paidOn));
  if (!payments.length) return <p>No payments recorded yet.</p>;
  return <ol className="fpd-list">
    {payments.map((payment, i) => (
      <li key={i}>
        <strong>{money(payment.amount)} · {payment.method}</strong>
        <span>{date(payment.paidOn)} · Invoice {payment.month}</span>
        {payment.reference && <small>{payment.reference}</small>}
      </li>
    ))}
  </ol>;
}

function Checkout({ stay, due, ui }: { stay: Stay; due: number; ui: Controls }) {
  const [damage, setDamage] = useState("0");
  const remaining = paise(stay.deposit) - due;
  const refund = (remaining - paise(Number(damage))) / 100;
  if (remaining < 0) return <>
    <p>Collect {money(-remaining / 100)} in excess rent before checkout.</p>
    <button className="fpd-primary" onClick={() => ui.open("payment")}>Record payment</button>
  </>;
  return <Form ui={ui} label="Confirm checkout" destructive save={v => request(
    "residents/" + stay.id + "/checkout", "POST", {
      checkoutDate: v.checkoutDate, applyRent: due / 100, damage: Number(v.damage), refund,
    },
  )}>
    <p>Check out {stay.name} and release this bed?</p>
    <dl>
      <Detail title="Deposit">{money(stay.deposit)}</Detail>
      <Detail title="Apply to rent">{money(due / 100)}</Detail>
    </dl>
    <label>Checkout date<input type="date" name="checkoutDate" required defaultValue={today()} min={stay.joinedOn} max={today()} /></label>
    <label>Damage deduction (₹)
      <input type="number" name="damage" value={damage} min="0" max={remaining / 100} step="0.01" required
        onChange={event => setDamage(event.target.value)} />
    </label>
    <strong aria-live="polite">Refund {money(refund)}</strong>
  </Form>;
}

function Occupied({ ui, stay, data }: { ui: Controls; stay: Stay; data: FloorData }) {
  const due = stay.invoices.reduce((total, invoice) => total + paise(invoice.balance), 0);
  const partial = stay.invoices.some(i => i.balance > 0 && i.balance < i.amount);
  const paymentStatus = !stay.invoices.length ? "No invoices" : !due ? "Paid" : partial ? "Part paid" : "Due";
  const earliest = stay.expectedVacating && stay.expectedVacating > today() ? stay.expectedVacating : today();
  switch (ui.view) {
    case "transfer": return <Transfer {...{ ui, stay, data }} />;
    case "payment": return <Collect ui={ui} invoices={stay.invoices} />;
    case "ledger": return <PaymentHistory invoices={stay.invoices} />;
    case "checkout": return <Checkout {...{ ui, due, stay }} />;
    case "extend": return (
      <Form ui={ui} label="Save stay" save={v => request("residents/" + stay.id + "/stay", "PATCH", {
        expectedVacating: v.expectedVacating, photoUrl: stay.photoUrl,
      })}>
        <label>Expected vacating date
          <input type="date" name="expectedVacating" min={earliest} defaultValue={stay.expectedVacating ?? ""} required />
        </label>
      </Form>
    );
  }
  return <>
    <div className="fpd-person">
      <div className="fpd-avatar" aria-hidden="true">
        {stay.name.trim().split(/\s+/).slice(0, 2).map(part => part[0]).join("").toUpperCase()}
        {stay.photoUrl && <img src={stay.photoUrl} alt="" referrerPolicy="no-referrer"
          onError={event => { event.currentTarget.hidden = true; }} />}
      </div>
      <div>
        <h3>{stay.name}</h3>
        <a href={"tel:" + stay.phone}>{stay.phone}</a>
      </div>
      {ui.view === "summary" && <button className="fpd-link" onClick={() => ui.open("profile")}>View profile</button>}
    </div>
    <div className="fpd-amount">
      <div><small>Outstanding balance</small><strong>{money(due / 100)}</strong></div>
      <span className={due ? "fpd-due" : "fpd-paid"}>{paymentStatus}</span>
    </div>
    <dl>
      <Detail title="Monthly rent">{money(stay.rent)}</Detail>
      <Detail title="Security deposit">{money(stay.deposit)}</Detail>
      <Detail title="Joining date">{date(stay.joinedOn)}</Detail>
      <Detail title="Expected vacating">{stay.expectedVacating ? date(stay.expectedVacating) : "Open-ended"}</Detail>
      {ui.view === "profile" && <>
        <Detail title="Email">{stay.email || "—"}</Detail>
        <Detail title="Organization">{stay.organization || "—"}</Detail>
        <Detail title="Emergency contact">{stay.emergencyContact || "—"}</Detail>
      </>}
    </dl>
    {ui.view === "profile" && (
      <Form ui={ui} label="Save photo" save={v => request("residents/" + stay.id + "/stay", "PATCH", {
        expectedVacating: null, photoUrl: v.photoUrl || null,
      })}>
        <ProfilePhoto url={stay.photoUrl} />
      </Form>
    )}
    <div className="fpd-actions">
      <button disabled={!due} className="fpd-primary" onClick={() => ui.open("payment")}>Record payment</button>
      <button onClick={() => ui.open("ledger")}>Payment history</button>
      <button onClick={() => ui.open("transfer")}>Transfer room or bed</button>
      <button onClick={() => ui.open("extend")}>Extend stay</button>
      <button className="fpd-text-danger" onClick={() => ui.open("checkout")}>Initiate checkout</button>
    </div>
  </>;
}

const titles: Record<Exclude<View, "summary">, string> = {
  edit: "Edit room", archive: "Archive room", history: "Allocation history",
  profile: "Resident profile", payment: "Record payment", ledger: "Payment history",
  checkout: "Initiate checkout", transfer: "Transfer room or bed", extend: "Extend stay",
  admit: "Admit resident", allocate: "Allocate bed", Reserved: bedActions.Reserved[0],
  Maintenance: bedActions.Maintenance[0], Inactive: bedActions.Inactive[0], Available: bedActions.Available[0],
};

function Drawer(props: PanelProps) {
  const { bed, room, floor, propertyId, owner, data, close, refresh } = props;
  const dialog = useRef<HTMLDialogElement>(null);
  const body = useRef<HTMLDivElement>(null);
  const [view, setView] = useState<View>("summary");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const property = data.properties.find(p => p.id === propertyId);
  const heading = room ? "Room " + room.number + (bed ? " · Bed " + bed.number : "") : "Add room";

  useEffect(() => {
    const element = dialog.current!;
    element.showModal();
    return () => element.close();
  }, []);
  useEffect(() => {
    body.current?.scrollTo(0, 0);
    body.current?.focus({ preventScroll: true });
  }, [view]);

  const ui: Controls = {
    view, busy, error,
    open(next) {
      setError("");
      setView(next);
    },
    async submit(operation) {
      if (busy) return;
      setBusy(true);
      setError("");
      try {
        await operation();
        refresh();
        close();
      } catch (e) {
        setError(e instanceof Error ? e.message : "Could not save changes.");
        setBusy(false);
      }
    },
  };

  return (
    <dialog ref={dialog} className="fpd-drawer" aria-labelledby="fpd-heading"
      onCancel={e => { e.preventDefault(); if (!busy) close(); }}
      onClick={e => { if (e.target === e.currentTarget && !busy) close(); }}>
      <div className="fpd-shell">
        <div className="fpd-banner">
          <div>
            <div className="fpd-location">{room?.property ?? property?.name} · Floor {room?.floor ?? floor}</div>
            <h2 id="fpd-heading">{heading}</h2>
          </div>
          <button disabled={busy} aria-label="Close panel" onClick={close}>
            <svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true">
              <path d="M4 4l12 12M4 16 16 4" stroke="currentColor" strokeWidth="1.7" />
            </svg>
          </button>
        </div>
        <div className="fpd-body" tabIndex={-1} ref={body}>
          {(view !== "summary" || bed) && <div className="fpd-top">
            {view !== "summary" && <button className="fpd-back" disabled={busy} onClick={() => ui.open("summary")}>
              <span aria-hidden="true">←</span> Back
            </button>}
            {bed && <span className="fpd-state" data-status={bed.status}>{bed.status}</span>}
          </div>}
          {view !== "summary" && <h3>{titles[view]}</h3>}
          {!room || view === "edit" ? (
            owner && <RoomEditor {...props} ui={ui} />
          ) : !bed ? (
            <RoomDetails {...{ ui, room, owner }} />
          ) : bed.residentId ? (
            <Load<Stay> path={"residents/" + bed.residentId + "/stay"}>
              {stay => <Occupied {...{ stay, data, ui }} />}
            </Load>
          ) : (
            <Unoccupied {...{ ui, room, bed, data, owner }} />
          )}
        </div>
      </div>
    </dialog>
  );
}

export default function FloorPanel(props: PanelProps) {
  const { room, bed } = props;
  // Preserve form edits across polling, but discard them if the selected allocation has changed.
  const key = [room?.id, bed?.number, bed?.residentId, bed?.status, bed?.note].join("/");
  return <Drawer key={key} {...props} />;
}
