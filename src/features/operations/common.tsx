import { useEffect, useRef, useState, type ReactNode } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, inr } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Dialog, Form, IconButton, Remote, SelectField, TextField, useToast } from "../../ui";
import { METHODS } from "../finance/common";
import Qr from "../../ui/Qr";

export const DAYS = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
export const MEALS = ["breakfast", "lunch", "snacks", "dinner"];
export type Choices = { complaints: Record<string, string[]>; priorities: string[]; assets: string[]; conditions: string[]; stock: string[]; laundry: string[] };
// The lists the forms offer come from the server, so they are always the ones it accepts.
export const useChoices = () => useResource<Choices>("operations/choices").data;

export const Priority = ({ children }: { children?: string | null }) => <Badge tone={children === "Emergency" || children === "High" ? "danger" : children === "Low" ? "neutral" : "warn"}>{children || "Medium"}</Badge>;
export const Condition = ({ children }: { children: string }) => <Badge tone={children === "New" || children === "Good" ? "good" : children === "Fair" ? "warn" : "danger"}>{children}</Badge>;
export const amount = (n: number) => n.toLocaleString("en-IN", { maximumFractionDigits: 3 });
export const lines = (text?: string) => (text ?? "").split("\n").map((s) => s.trim()).filter(Boolean);
export const hours = Array.from({ length: 24 }, (_, h) => ({ value: h, label: `${String(h).padStart(2, "0")}:00` }));

// Work at one property. It follows the property chosen at the top, and can be changed here.
export function usePlace(start?: number | null) {
  const { properties, propertyId } = useWorkspace();
  const [id, setId] = useState(start ?? propertyId ?? (properties.length === 1 ? properties[0].id : 0));
  return [id, <SelectField key="place" label="Property" name="propertyId" placeholder="Select…" value={id || ""} onChange={(e) => setId(Number(e.target.value))} options={properties.map((p) => ({ value: p.id, label: p.name }))} />, setId] as const;
}
// The same for a whole page, where one property is always shown.
export function usePageProperty() {
  const { properties, propertyId } = useWorkspace();
  const [id, setId] = useState(propertyId ?? properties[0]?.id ?? 0);
  useEffect(() => { if (propertyId) setId(propertyId); }, [propertyId]);
  return [id, properties.length > 1 && <select key="place" aria-label="Property shown" value={id} onChange={(e) => setId(Number(e.target.value))}>{properties.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select>] as const;
}

export type RoomChoice = { id: number; number: string; floor: number; residents: { id: number; name: string; bed: number }[] };
export const useRooms = (propertyId: number, on = true) => useResource<RoomChoice[]>(propertyId && on ? `inspections/rooms?propertyId=${propertyId}` : null).data ?? [];
export type Person = { id: number; name: string; role: string; open: number; away: string | null };
export const usePeople = (propertyId: number | null | undefined, module: string, on = true) => useResource<Person[]>(on ? "work/people" + query({ propertyId: propertyId || undefined, module }) : null).data ?? [];
export const personLabel = (p: Person) => `${p.name}${p.away ? `, ${p.away.toLowerCase()}` : p.open ? `, ${p.open} open` : ", free"}`;
export const useVendors = (propertyId?: number | null, on = true) => useResource<{ id: number; name: string; category: string }[]>(on ? "vendors/names" + query({ propertyId: propertyId || undefined }) : null).data ?? [];
export type AssetChoice = { id: number; code: string; name: string; roomId: number | null };
export const useAssets = (propertyId: number, on = true) => useResource<{ items: AssetChoice[] }>(propertyId && on ? `assets?page=1&pageSize=100&sort=name&propertyId=${propertyId}` : null).data?.items ?? [];

// Quantities of stock items: what was used, or what a recipe needs.
export type ItemChoice = { id: number; name: string; unit: string; category: string; left: number };
export type Line = { itemId: number; quantity: string };
export const useItems = (propertyId?: number) => useResource<ItemChoice[]>("stock/items" + query({ propertyId: propertyId || undefined })).data;
export const filled = (rows: Line[]) => rows.filter((l) => l.itemId && Number(l.quantity) > 0).map((l) => ({ itemId: l.itemId, quantity: Number(l.quantity) }));
export function ItemLines({ rows, onChange, items, label, category, stock = true }: { rows: Line[]; onChange: (rows: Line[]) => void; items?: ItemChoice[]; label: string; category?: string; stock?: boolean }) {
  const all = (items ?? []).filter((i) => !category || i.category === category), set = (n: number, change: Partial<Line>) => onChange(rows.map((r, i) => (i === n ? { ...r, ...change } : r)));
  return <div className="field wide"><span className="label">{label}</span>{items && !all.length ? <p className="quiet">Add items under Inventory first.</p> : <>
    {rows.map((r, n) => { const item = all.find((i) => i.id === r.itemId); return <div className="charge-row" key={n}><select aria-label={`${label}, item ${n + 1}`} value={r.itemId || ""} onChange={(e) => set(n, { itemId: Number(e.target.value) })}><option value="">Select…</option>{all.map((i) => <option key={i.id} value={i.id} disabled={rows.some((x, k) => k !== n && x.itemId === i.id)}>{i.name}{stock ? ` (${amount(i.left)} ${i.unit} left)` : ` (${i.unit})`}</option>)}</select>
      <input type="number" min={0} step="0.001" aria-label={`Quantity${item ? ` in ${item.unit}` : ` ${n + 1}`}`} placeholder={item?.unit ?? "Quantity"} value={r.quantity} onChange={(e) => set(n, { quantity: e.target.value })} /><IconButton icon="close" label={`Remove item ${n + 1}`} onClick={() => onChange(rows.filter((_, i) => i !== n))} /></div>; })}
    <div><Button icon="plus" onClick={() => onChange([...rows, { itemId: 0, quantity: "" }])}>Add item</Button></div></>}</div>;
}

// Money spent and supplies used for one piece of work. Each cost becomes one expense in the books.
type Costs = { items: { id: number; recordDate: string; status: string; category: string; amount: number; paidTo: string }[]; total: number; supplies: { id: number; name: string; unit: string; quantity: number; value: number }[] };
export function WorkCosts({ id, propertyId, open }: { id: number; propertyId?: number | null; open: boolean }) {
  const costs = useResource<Costs>(`work/${id}/costs`);
  const items = useItems(propertyId ?? undefined);
  const [step, setStep] = useState<"cost" | "supplies">();
  const [used, setUsed] = useState<Line[]>([{ itemId: 0, quantity: "" }]);
  const toast = useToast();
  const done = (message: string) => { setStep(undefined); setUsed([{ itemId: 0, quantity: "" }]); costs.reload(); toast(message); };
  return <Card title="Costs and supplies" level={3}><Remote resource={costs} rows={1}>{(c) => <>
    {c.items.length + c.supplies.length > 0 ? <ul className="queue">{c.items.map((e) => <li key={e.id}><div><strong>{inr(e.amount)}</strong><small>{[day(e.recordDate), e.paidTo].filter(Boolean).join(" · ")}</small></div><Badge tone={e.status === "Recorded" ? "good" : e.status === "Cancelled" ? "neutral" : "warn"}>{e.status}</Badge></li>)}
      {c.supplies.map((s) => <li key={"s" + s.id}><div><strong>{amount(s.quantity)} {s.unit} of {s.name}</strong><small>from stock, worth {inr(s.value)}</small></div></li>)}</ul> : <p className="quiet">Nothing spent yet.</p>}
    {open && !step && <div className="actions"><Button onClick={() => setStep("cost")}>Add cost</Button>{propertyId && <Button onClick={() => setStep("supplies")}>Use supplies</Button>}</div>}
    {step === "cost" && <Form submit="Save cost" cancel="Back" onCancel={() => setStep(undefined)} onSubmit={async (v, _, key) => { const r = await send<{ status: string }>("POST", `work/${id}/costs`, { description: v.description, amount: Number(v.amount), method: v.method || null, paidTo: v.paidTo || null }, key); done(r.status === "Recorded" ? "Cost recorded as an expense" : "Cost sent to the owner for approval"); }}>
      <TextField label="What it was for" name="description" maxLength={200} /><TextField label="Amount (₹)" name="amount" type="number" min={0.01} step="0.01" /><SelectField label="Method" name="method" options={METHODS} placeholder="Not set" defaultValue="" optional /><TextField label="Paid to" name="paidTo" maxLength={150} optional /></Form>}
    {step === "supplies" && <Form submit="Take from stock" cancel="Back" onCancel={() => setStep(undefined)} disabled={!filled(used).length} onSubmit={async (_, __, key) => { await send("POST", `work/${id}/supplies`, { items: filled(used) }, key); done("Taken from stock"); }}><ItemLines rows={used} onChange={setUsed} items={items} label="Supplies" /></Form>}
  </>}</Remote></Card>;
}

// ---- Codes ----

type Detector = { detect: (source: HTMLVideoElement) => Promise<{ rawValue: string }[]> };
const camera = () => (typeof window !== "undefined" && "BarcodeDetector" in window && !!navigator.mediaDevices?.getUserMedia);
// Reads a code with the camera where the browser can, and always lets the person type it.
export function CodeEntry({ label, submit, onCode, hint }: { label: string; submit: string; onCode: (code: string) => Promise<unknown>; hint?: string }) {
  const [looking, setLooking] = useState(false);
  const [error, setError] = useState("");
  const video = useRef<HTMLVideoElement>(null);
  const use = useRef(onCode);
  use.current = onCode;
  useEffect(() => {
    if (!looking) return;
    let stream: MediaStream | undefined, live = true, timer = 0;
    void (async () => {
      try {
        stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: "environment" } });
        if (!live || !video.current) { stream.getTracks().forEach((t) => t.stop()); return; }
        video.current.srcObject = stream;
        await video.current.play();
        const detector = new (window as unknown as { BarcodeDetector: new (o: object) => Detector }).BarcodeDetector({ formats: ["qr_code"] });
        const look = async () => {
          const [found] = video.current ? await detector.detect(video.current).catch(() => []) : [];
          if (!live) return;
          if (found) { setLooking(false); use.current(found.rawValue).catch((e: Error) => setError(e.message)); } else timer = window.setTimeout(look, 250);
        };
        void look();
      } catch { if (live) { setLooking(false); setError("The camera could not be opened. Type the code instead."); } }
    })();
    return () => { live = false; clearTimeout(timer); stream?.getTracks().forEach((t) => t.stop()); };
  }, [looking]);
  return <div className="code-entry">{error && <Alert>{error}</Alert>}
    {looking && <video ref={video} muted playsInline aria-label="Camera view" />}
    <Form className="inline" submit={submit} onSubmit={async (v) => { setError(""); await onCode(v.code); }} footer={camera() && <Button icon="image" onClick={() => { setError(""); setLooking(!looking); }}>{looking ? "Stop camera" : "Scan with camera"}</Button>}><TextField label={label} name="code" maxLength={400} autoComplete="off" autoCapitalize="characters" hint={hint} /></Form></div>;
}
export const Label = ({ code, name }: { code: string; name: string }) => <figure className="asset-label"><Qr value={code} label={`Label ${code}`} /><figcaption><strong>{code}</strong><span>{name}</span></figcaption></figure>;

// ---- How one property runs ----

type Rules = { visits: { hostApproval: boolean; managerApproval: boolean; opensAt: string; closesAt: string }; meals: { deadlines: Record<string, { daysBefore: number; time: string }>; guestPrice: number; assumeEating: boolean }; laundry: { charged: boolean; freePieces: number; piecePrice: number; prices: Record<string, number> | null; deliveryDays: number }; laundryCategories: string[] };
const TITLES = { visits: "Visiting rules", meals: "Meal rules", laundry: "Laundry rules" };
export function RulesButton({ part }: { part: keyof typeof TITLES }) {
  const { management, properties } = useWorkspace();
  const [open, setOpen] = useState(false);
  return management && properties.length ? <><Button icon="settings" onClick={() => setOpen(true)}>{TITLES[part]}</Button>{open && <RulesDialog part={part} close={() => setOpen(false)} />}</> : null;
}
function RulesDialog({ part, close }: { part: keyof typeof TITLES; close: () => void }) {
  const [place, field] = usePlace();
  const rules = useResource<Rules>(place ? `operations/rules/${place}` : null);
  return <Dialog id="editor" title={TITLES[part]} onClose={close}><p>Each property has its own rules.</p>{field}{place > 0 && <Remote resource={rules} rows={3}>{(r) => <RulesForm key={place + JSON.stringify(r)} part={part} place={place} r={r} close={close} />}</Remote>}</Dialog>;
}
function RulesForm({ part, place, r, close }: { part: keyof typeof TITLES; place: number; r: Rules; close: () => void }) {
  const toast = useToast();
  const { changed } = useWorkspace();
  const [charged, setCharged] = useState(r.laundry.charged);
  const own: Record<keyof typeof TITLES, [ReactNode, (v: Record<string, string>) => object]> = {
    visits: [<><TextField label="Visitors from" name="opensAt" type="time" defaultValue={r.visits.opensAt} /><TextField label="Visitors until" name="closesAt" type="time" defaultValue={r.visits.closesAt} /><div className="wide stack"><CheckField label="A manager approves visits that residents announce" name="manager" value="yes" defaultChecked={r.visits.managerApproval} /><CheckField label="Ask the resident before letting in an unannounced visitor" name="host" value="yes" defaultChecked={r.visits.hostApproval} /></div></>,
      (v) => ({ opensAt: v.opensAt, closesAt: v.closesAt, managerApproval: !!v.manager, hostApproval: !!v.host })],
    meals: [<>{MEALS.map((m) => <div className="wide pair" key={m}><SelectField label={`Answer for ${m} by`} name={m + "Days"} defaultValue={r.meals.deadlines[m].daysBefore} options={[0, 1, 2, 3, 4, 5, 6, 7].map((n) => ({ value: n, label: n === 0 ? "the same day" : n === 1 ? "the day before" : `${n} days before` }))} /><TextField label={`Time for ${m}`} name={m + "Time"} type="time" defaultValue={r.meals.deadlines[m].time} /></div>)}<TextField label="Price of a guest meal (₹)" name="guestPrice" type="number" min={0} step="0.01" defaultValue={r.meals.guestPrice} hint="Added to the resident's next invoice." /><div className="wide"><CheckField label="Count people who do not answer" name="assume" value="yes" defaultChecked={r.meals.assumeEating} hint="Used only until there are past meals to estimate from." /></div></>,
      (v) => ({ deadlines: Object.fromEntries(MEALS.map((m) => [m, { daysBefore: Number(v[m + "Days"]), time: v[m + "Time"] }])), guestPrice: Number(v.guestPrice), assumeEating: !!v.assume })],
    laundry: [<><TextField label="Days until delivery" name="deliveryDays" type="number" min={0} max={30} defaultValue={r.laundry.deliveryDays} /><div className="wide"><CheckField label="Charge for laundry" checked={charged} onChange={(e) => setCharged(e.target.checked)} /></div>{charged && <><TextField label="Free pieces each month" name="freePieces" type="number" min={0} max={1000} defaultValue={r.laundry.freePieces} /><TextField label="Price for each piece (₹)" name="piecePrice" type="number" min={0} step="0.01" defaultValue={r.laundry.piecePrice} />{r.laundryCategories.map((c) => <TextField key={c} label={`${c} (₹)`} name={`price:${c}`} type="number" min={0} step="0.01" defaultValue={r.laundry.prices?.[c] || ""} hint="If it costs something else" optional />)}</>}</>,
      (v) => ({ charged, deliveryDays: Number(v.deliveryDays), freePieces: charged ? Number(v.freePieces) : r.laundry.freePieces, piecePrice: charged ? Number(v.piecePrice) : r.laundry.piecePrice, prices: charged ? Object.fromEntries(r.laundryCategories.filter((c) => Number(v[`price:${c}`]) > 0).map((c) => [c, Number(v[`price:${c}`])])) : r.laundry.prices })],
  };
  return <Form submit="Save rules" onCancel={close} onSubmit={async (v) => { await send("PUT", `operations/rules/${place}`, { visits: r.visits, meals: r.meals, laundry: r.laundry, [part]: own[part][1](v) }); toast("Rules saved"); changed(); close(); }}>{own[part][0]}</Form>;
}
