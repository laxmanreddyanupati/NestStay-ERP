import { useState, type ReactNode } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, inr, today } from "../../lib/format";
import { Badge, Button, Confirm, Dialog, Form, Notice, PageHeader, SelectField, Tabs, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";
import { METHODS } from "../finance/common";
import { AssetForm } from "./AssetsPage";
import { amount, filled, ItemLines, useChoices, useItems, usePlace, useVendors, type Line } from "./common";
import RecordsPage, { type RecordRow } from "./RecordsPage";

type Stock = { id: number; itemId: number; propertyId: number; property: string; name: string; category: string; unit: string; quantity: number; minimum: number; value: number; expiresOn: string | null; vendorId: number | null };
type Movement = { id: number; occurredOn: string; itemId: number; item: string; unit: string; property: string; kind: string; quantity: number; value: number; note: string; purpose: string; by: string | null };
const PARTS = ["Stock", "Movements", "Earlier register"] as const;
type Task = { kind: "item" | "buy" | "use" | "loss" | "count" | "move" | "archive"; row?: Stock };

export default function StockPage() {
  const { propertyId, entry, revision, changed, management } = useWorkspace();
  const choices = useChoices();
  const [part, setPart] = useState<(typeof PARTS)[number]>("Stock");
  const [task, setTask] = useState<Task | undefined>(entry.add ? { kind: "item" } : undefined);
  const [convert, setConvert] = useState<RecordRow>();
  const toast = useToast();
  const close = () => setTask(undefined), done = (message: string) => { close(); changed(); toast(message); };
  const tabs = <Tabs label="View" options={PARTS} value={part} onChange={setPart} />;
  if (part === "Earlier register") return <RecordsPage page="Earlier register" header={tabs} extra={convert && <AssetForm from={convert} close={() => setConvert(undefined)} done={() => { setConvert(undefined); changed(); toast("Added to assets"); }} />}
    details={(row, shut) => <Dialog id="editor" title={row.data.subject} onClose={shut}><p>{row.data.quantity} in {row.data.location || "an unnamed place"}. {row.data.category}.</p>{management && row.status !== "Archived" && <Button variant="primary" onClick={() => { shut(); setConvert(row); }}>Make this an asset</Button>}</Dialog>} />;
  const expired = (s: Stock) => !!s.expiresOn && s.expiresOn < today(), soon = (s: Stock) => !!s.expiresOn && s.expiresOn <= new Date(Date.now() + 7 * 86_400_000).toLocaleDateString("sv-SE", { timeZone: "Asia/Kolkata" });
  return <><PageHeader title="Inventory" sub="Food, cleaning and repair supplies at each property.">{tabs}<Button icon="exit" onClick={() => setTask({ kind: "use" })}>Use stock</Button><Button icon="card" onClick={() => setTask({ kind: "buy" })}>Record purchase</Button><Button variant="primary" icon="plus" onClick={() => setTask({ kind: "item" })}>Add new</Button></PageHeader>
    {part === "Stock" ? <DataTable<Stock> path="stock" label="Inventory" icon="box" exportName="Inventory" params={{ propertyId }} revision={revision} search="Search inventory" initial={entry.status ? { status: entry.status } : {}}
      filters={[{ key: "status", label: "Filter status", options: [{ value: "Low", label: "Running low" }, { value: "Expiring", label: "Expiring soon" }, "Expired"], all: "All stock" }, { key: "category", label: "Filter category", options: choices?.stock ?? [], all: "All categories" }]} empty={{ title: "No supplies yet", hint: "Add an item with what you have now." }}
      columns={[{ key: "name", label: "Item", sort: true, render: (s) => <><strong>{s.name}</strong><small className="under">{s.category}</small></> }, { key: "property", label: "Property" }, { key: "quantity", label: "In stock", sort: true, numeric: true, render: (s) => `${amount(s.quantity)} ${s.unit}` }, { key: "minimum", label: "Keep at least", numeric: true, render: (s) => (s.minimum ? `${amount(s.minimum)} ${s.unit}` : "—") }, { key: "value", label: "Worth", sort: true, numeric: true, render: (s) => inr(s.value) }, { key: "expiresOn", label: "First expiry", render: (s) => day(s.expiresOn) },
        { key: "state", label: "Status", render: (s) => expired(s) ? <Badge tone="danger">Expired</Badge> : s.minimum > 0 && s.quantity <= s.minimum ? <Badge tone="danger">Low</Badge> : soon(s) ? <Badge tone="warn">Expiring</Badge> : <Badge tone="good">Enough</Badge> }]}
      actions={(s) => <><Button variant="link" onClick={() => setTask({ kind: "buy", row: s })}>Buy</Button><Button variant="link" onClick={() => setTask({ kind: "use", row: s })}>Use</Button><Button variant="link" onClick={() => setTask({ kind: "loss", row: s })}>Damaged</Button>{management && <><Button variant="link" onClick={() => setTask({ kind: "count", row: s })}>Count</Button><Button variant="link" onClick={() => setTask({ kind: "move", row: s })}>Send</Button></>}<Button variant="link" onClick={() => setTask({ kind: "item", row: s })}>Edit</Button>{management && <Button variant="link" onClick={() => setTask({ kind: "archive", row: s })}>Archive</Button>}</>} />
      : <DataTable<Movement> path="stock/movements" label="Stock movements" icon="move" exportName="Stock movements" params={{ propertyId }} revision={revision} dates search="Search movements" filters={[{ key: "kind", label: "Filter kind", options: ["Opening", "Purchase", "Used", "Adjustment", "Transfer in", "Transfer out", "Damaged", "Expired"], all: "All kinds" }]} empty={{ title: "Nothing has moved yet" }}
        columns={[{ key: "occurredOn", label: "Date", render: (m) => day(m.occurredOn) }, { key: "item", label: "Item" }, { key: "property", label: "Property" }, { key: "kind", label: "Kind", render: (m) => <Badge tone="neutral">{m.kind}</Badge> }, { key: "quantity", label: "Quantity", numeric: true, render: (m) => `${m.quantity > 0 ? "+" : ""}${amount(m.quantity)} ${m.unit}` }, { key: "value", label: "Worth", numeric: true, render: (m) => inr(m.value) }, { key: "note", label: "Note" }, { key: "by", label: "By" }]} />}
    {task?.kind === "item" && <ItemDialog row={task.row} close={close} done={done} />}{task?.kind === "buy" && <Buy row={task.row} close={close} done={done} />}{task?.kind === "use" && <Use row={task.row} close={close} done={done} />}
    {task?.kind === "loss" && task.row && <Small row={task.row} title={`Write off ${task.row.name}`} submit="Write off" close={close} send={(v) => send("POST", "stock/losses", { propertyId: task.row!.propertyId, itemId: task.row!.itemId, quantity: Number(v.quantity), kind: v.kind, note: v.note })} done={() => done("Written off")}><Quantity row={task.row} /><SelectField label="Why" name="kind" options={["Damaged", "Expired"]} /><TextField label="What happened" name="note" maxLength={300} /></Small>}
    {task?.kind === "count" && task.row && <Small row={task.row} title={`Count ${task.row.name}`} submit="Save count" close={close} send={(v) => send("POST", "stock/counts", { propertyId: task.row!.propertyId, itemId: task.row!.itemId, counted: Number(v.counted), reason: v.reason })} done={() => done("Stock corrected")}><TextField label={`You counted (${task.row.unit})`} name="counted" type="number" min={0} step="0.001" defaultValue={task.row.quantity} /><TextField label="Reason for the difference" name="reason" maxLength={300} /></Small>}
    {task?.kind === "move" && task.row && <MoveDialog row={task.row} close={close} done={done} />}
    {task?.kind === "archive" && task.row && <Confirm id="editor" title={`Archive ${task.row.name}?`} submit="Confirm archive" onClose={close} onConfirm={async () => { await send("POST", `stock/${task.row!.itemId}/archive`); done("Archived successfully"); }}>It must be used up at every property first. Its history is kept.</Confirm>}</>;
}

const Quantity = ({ row }: { row: Stock }) => <TextField label={`Quantity (${row.unit})`} name="quantity" type="number" min={0.001} max={row.quantity} step="0.001" />;
function Small({ row, title, submit, close, send: save, done, children }: { row: Stock; title: string; submit: string; close: () => void; send: (v: Record<string, string>, key: string) => Promise<unknown>; done: () => void; children: ReactNode }) {
  return <Dialog id="editor" title={title} eyebrow={row.property} onClose={close}><p>{amount(row.quantity)} {row.unit} in stock.</p><Form submit={submit} onCancel={close} onSubmit={async (v, _, key) => { await save(v, key); done(); }}>{children}</Form></Dialog>;
}
function MoveDialog({ row, close, done }: { row: Stock; close: () => void; done: (message: string) => void }) {
  const { properties } = useWorkspace();
  return <Small row={row} title={`Send ${row.name}`} submit="Send" close={close} send={(v, key) => send("POST", "stock/transfers", { fromPropertyId: row.propertyId, toPropertyId: Number(v.toPropertyId), itemId: row.itemId, quantity: Number(v.quantity) }, key)} done={() => done("Stock sent")}><SelectField label="To" name="toPropertyId" placeholder="Select…" options={properties.filter((p) => p.id !== row.propertyId).map((p) => ({ value: p.id, label: p.name }))} /><Quantity row={row} /></Small>;
}

function ItemDialog({ row, close, done }: { row?: Stock; close: () => void; done: (message: string) => void }) {
  const { management } = useWorkspace();
  const choices = useChoices();
  const [place, field] = usePlace(row?.propertyId);
  const vendors = useVendors(place, management && place > 0);
  return <Dialog id="editor" title={row ? `Edit ${row.name}` : "New supply"} eyebrow={row?.property} onClose={close}><Form submit="Save" onCancel={close} onSubmit={async (v) => { await send(row ? "PUT" : "POST", "stock" + (row ? `/${row.itemId}` : ""), { propertyId: place, name: v.name, category: v.category, unit: v.unit, minimum: Number(v.minimum || 0), vendorId: v.vendorId ? Number(v.vendorId) : management ? null : row?.vendorId ?? null, opening: v.opening ? Number(v.opening) : null, openingCost: Number(v.openingCost || 0), expiresOn: v.expiresOn || null }); done("Saved successfully"); }}>
    {!row && field}<TextField label="Item" name="name" maxLength={120} defaultValue={row?.name} /><SelectField key={choices ? "c" : "w"} label="Category" name="category" placeholder="Select…" defaultValue={row?.category ?? ""} options={choices?.stock ?? []} /><TextField label="Unit" name="unit" maxLength={20} defaultValue={row?.unit} suggestions={["kg", "litre", "piece", "packet", "box"]} /><TextField label="Keep at least" name="minimum" type="number" min={0} step="0.001" defaultValue={row?.minimum ?? 0} hint="You are told when there is this much left, or less." />
    {management && <SelectField key={`v${vendors.length}`} label="Usual supplier" name="vendorId" optional placeholder="Not set" defaultValue={row?.vendorId ?? ""} options={vendors.map((v) => ({ value: v.id, label: v.name }))} />}
    {!row && <><TextField label="In stock now" name="opening" type="number" min={0} step="0.001" optional /><TextField label="Worth of that stock (₹)" name="openingCost" type="number" min={0} step="0.01" optional /><TextField label="Expires on" name="expiresOn" type="date" optional /></>}</Form></Dialog>;
}

function Buy({ row, close, done }: { row?: Stock; close: () => void; done: (message: string) => void }) {
  const { management } = useWorkspace();
  const [place, field] = usePlace(row?.propertyId);
  const [payment, setPayment] = useState("Paid"), [item, setItem] = useState(row?.itemId ?? 0);
  const items = useItems(place || undefined) ?? [], vendors = useVendors(place, management && place > 0), unit = items.find((i) => i.id === item)?.unit ?? row?.unit;
  return <Dialog id="editor" title={row ? `Buy ${row.name}` : "Record purchase"} eyebrow={row?.property} onClose={close}><Notice>A paid purchase becomes one expense. Do not enter it again under Expenses.</Notice><Form submit="Save purchase" onCancel={close} onSubmit={async (v, _, key) => { await send("POST", "stock/purchases", { propertyId: place, itemId: item, quantity: Number(v.quantity), amount: payment === "Free" ? 0 : Number(v.amount), payment, method: payment === "Paid" ? v.method : null, expiresOn: v.expiresOn || null, vendorId: v.vendorId ? Number(v.vendorId) : null, billNumber: v.billNumber || null, date: v.date || null, note: v.note || null }, key); done("Purchase recorded"); }}>
    {!row && <>{field}<SelectField label="Item" placeholder="Select…" value={item || ""} onChange={(e) => setItem(Number(e.target.value))} options={items.map((i) => ({ value: i.id, label: i.name }))} /></>}
    <TextField label={`Quantity${unit ? ` (${unit})` : ""}`} name="quantity" type="number" min={0.001} step="0.001" /><SelectField label="Payment" value={payment} onChange={(e) => setPayment(e.target.value)} options={[{ value: "Paid", label: "Paid now" }, ...(management ? [{ value: "Credit", label: "To pay later, on the vendor's bill" }] : []), { value: "Free", label: "Free of charge" }]} />
    {payment !== "Free" && <TextField label="Total price (₹)" name="amount" type="number" min={0.01} step="0.01" />}{payment === "Paid" && <SelectField label="Method" name="method" options={METHODS} placeholder="Select…" defaultValue="" />}
    {management && <SelectField key={`v${vendors.length}`} label="Supplier" name="vendorId" optional={payment !== "Credit"} placeholder="Select…" defaultValue={row?.vendorId ?? ""} options={vendors.map((v) => ({ value: v.id, label: v.name }))} />}{payment !== "Free" && <TextField label="Bill number" name="billNumber" maxLength={60} optional={payment !== "Credit"} />}
    <TextField label="Bought on" name="date" type="date" max={today()} defaultValue={today()} /><TextField label="Expires on" name="expiresOn" type="date" optional /><TextField label="Note" name="note" maxLength={300} optional /></Form></Dialog>;
}

function Use({ row, close, done }: { row?: Stock; close: () => void; done: (message: string) => void }) {
  const [place, field] = usePlace(row?.propertyId);
  const [rows, setRows] = useState<Line[]>([{ itemId: row?.itemId ?? 0, quantity: "" }]);
  const items = useItems(place || undefined);
  return <Dialog id="editor" title="Use stock" eyebrow={row?.property} onClose={close}><p>For supplies used outside a task or a meal. Stock with the nearest expiry date is used first.</p><Form submit="Take from stock" onCancel={close} disabled={!place || !filled(rows).length} onSubmit={async (v, _, key) => { await send("POST", `stock/use/${place}`, { items: filled(rows), note: v.note || null }, key); done("Taken from stock"); }}>{!row && field}<ItemLines rows={rows} onChange={setRows} items={items} label="Supplies used" /><TextField label="Used for" name="note" maxLength={300} optional wide /></Form></Dialog>;
}
