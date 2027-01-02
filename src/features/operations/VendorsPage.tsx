import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, inr, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, Confirm, Details, Dialog, Form, Notice, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";
import { FileList, METHODS } from "../finance/common";
import { useAssets, usePlace, useVendors } from "./common";

type Vendor = { id: number; status: string; name: string; category: string; phone: string; openOrders: number; completedOrders: number; rating: number | null; agreementUntil: string | null; outstanding: number };
type Order = { id: number; vendorId: number; vendor: string; propertyId: number; property: string; title: string; details: string; category: string; recordId: number | null; assetId: number | null; estimatedCost: number; issuedOn: string; dueOn: string | null; status: string; completedOn: string | null; completionNote: string; rating: number | null; ratingNote: string; billed: number };
type Bill = { id: number; vendorId: number; vendor: string; propertyId: number; property: string; workOrderId: number | null; number: string; category: string; description: string; billedOn: string; amount: number; status: string; paid: number; waiting: number };
type Profile = Vendor & { propertyId: number | null; services: string | null; contactPerson: string | null; email: string | null; address: string | null; taxNumber: string | null; terms: string | null; agreementFrom: string | null; propertyIds: number[]; billed: number; paid: number; orders: Order[]; bills: Bill[]; assets: { id: number; code: string; name: string; amcUntil: string | null }[] };
const PARTS = ["Vendors", "Work orders", "Bills"] as const;
const left = (b: Bill) => b.amount - b.paid - b.waiting;
const billState = (b: Bill) => b.status !== "Approved" ? <Badge>{b.status}</Badge> : b.waiting > 0 ? <Badge tone="warn">Payment awaiting approval</Badge> : b.paid >= b.amount ? <Badge>Paid</Badge> : b.paid > 0 ? <Badge>Partial</Badge> : <Badge>Unpaid</Badge>;
const stars = (n: number | null) => (n ? `${n} of 5` : "—");
type Task = { kind: "vendor" | "order" | "bill"; vendor?: Vendor; order?: Order };

export default function VendorsPage() {
  const { propertyId, entry, revision, changed } = useWorkspace();
  const [part, setPart] = useState<(typeof PARTS)[number]>(entry.status === "Bills" ? "Bills" : entry.status === "Orders" ? "Work orders" : "Vendors");
  const [task, setTask] = useState<Task | undefined>(entry.add ? { kind: "vendor" } : undefined);
  const [vendor, setVendor] = useState<number>(), [order, setOrder] = useState<Order>(), [bill, setBill] = useState<Bill>(), [gone, setGone] = useState<Vendor>();
  // An open order or bill follows its row when the list refreshes.
  const [orders, setOrders] = useState<Order[]>([]), [bills, setBills] = useState<Bill[]>([]);
  const toast = useToast();
  const close = () => setTask(undefined), done = (message: string) => { close(); changed(); toast(message); };
  return <><PageHeader title="Vendors" sub="Suppliers and contractors, the work you gave them, and what you owe.">{<Tabs label="View" options={PARTS} value={part} onChange={setPart} />}
    <Button variant="primary" icon="plus" onClick={() => setTask({ kind: part === "Vendors" ? "vendor" : part === "Bills" ? "bill" : "order" })}>{part === "Vendors" ? "Add new" : part === "Bills" ? "Add bill" : "New work order"}</Button></PageHeader>
    {part === "Vendors" && <DataTable<Vendor> path="vendors" label="Vendors" icon="building" params={{ propertyId }} revision={revision} search="Search vendors" filters={[{ key: "status", label: "Filter status", options: ["Active", "Inactive", "Archived"], all: "All current" }]} empty={{ title: "No vendors yet" }}
      columns={[{ key: "name", label: "Vendor", render: (v) => <><strong>{v.name}</strong><small className="under">{v.category}</small></> }, { key: "phone", label: "Phone" }, { key: "openOrders", label: "Open orders", numeric: true }, { key: "rating", label: "Rating", render: (v) => stars(v.rating) }, { key: "agreementUntil", label: "Agreement until", render: (v) => day(v.agreementUntil) }, { key: "outstanding", label: "You owe", numeric: true, render: (v) => inr(v.outstanding) }, { key: "status", label: "Status", render: (v) => <Badge>{v.status}</Badge> }]}
      actions={(v) => <><Button variant="link" onClick={() => setVendor(v.id)}>Open</Button>{v.status === "Active" && <Button variant="link" onClick={() => setTask({ kind: "order", vendor: v })}>Order work</Button>}{v.status !== "Archived" && <Button variant="link" onClick={() => setGone(v)}>Archive</Button>}</>} />}
    {part === "Work orders" && <DataTable<Order> path="work-orders" onRows={setOrders} label="Work orders" icon="wrench" exportName="Work orders" params={{ propertyId }} revision={revision} search="Search work orders" filters={[{ key: "status", label: "Filter status", options: ["Open", "Overdue", "Issued", "In progress", "Completed", "Cancelled"] }]} empty={{ title: "No work orders yet" }}
      columns={[{ key: "title", label: "Work", render: (o) => <><strong>{o.title}</strong><small className="under">#{o.id}, {day(o.issuedOn)}</small></> }, { key: "vendor", label: "Vendor" }, { key: "property", label: "Property" }, { key: "dueOn", label: "Due", render: (o) => <span className={o.dueOn && o.dueOn < today() && ["Issued", "In progress"].includes(o.status) ? "late" : undefined}>{day(o.dueOn)}</span> }, { key: "estimatedCost", label: "Expected", numeric: true, render: (o) => (o.estimatedCost ? inr(o.estimatedCost) : "—") }, { key: "billed", label: "Billed", numeric: true, render: (o) => inr(o.billed) }, { key: "status", label: "Status", render: (o) => <Badge>{o.status}</Badge> }]}
      actions={(o) => <Button variant="link" onClick={() => setOrder(o)}>Open</Button>} />}
    {part === "Bills" && <DataTable<Bill> path="vendor-bills" onRows={setBills} label="Vendor bills" icon="receipt" exportName="Vendor bills" params={{ propertyId }} revision={revision} search="Search bills" initial={entry.status === "Bills" ? { status: "Submitted" } : {}} filters={[{ key: "status", label: "Filter status", options: [{ value: "Submitted", label: "Waiting for the owner" }, "Unpaid", "Approved", "Rejected"] }]} empty={{ title: "No bills yet" }}
      columns={[{ key: "number", label: "Bill", render: (b) => <><strong>{b.number}</strong><small className="under">{day(b.billedOn)}</small></> }, { key: "vendor", label: "Vendor" }, { key: "property", label: "Property" }, { key: "amount", label: "Amount", numeric: true, render: (b) => inr(b.amount) }, { key: "left", label: "Left to pay", numeric: true, render: (b) => (b.status === "Rejected" ? "—" : inr(left(b))) }, { key: "status", label: "Status", render: billState }]}
      actions={(b) => <Button variant="link" onClick={() => setBill(b)}>Open</Button>} />}
    {task?.kind === "vendor" && <VendorForm close={close} done={() => done("Saved successfully")} />}
    {task?.kind === "order" && <Dialog id="editor" title="New work order" onClose={close}><OrderForm start={{ vendorId: task.vendor?.id }} close={close} done={() => done("Work order saved")} /></Dialog>}
    {task?.kind === "bill" && <BillForm close={close} done={() => done("Bill saved")} order={task.order} />}
    {vendor && <VendorDialog id={vendor} close={() => setVendor(undefined)} open={(o) => { setVendor(undefined); setOrder(o); }} pay={(b) => { setVendor(undefined); setBill(b); }} />}
    {order && <OrderDialog o={orders.find((x) => x.id === order.id) ?? order} close={() => setOrder(undefined)} bill={() => { setTask({ kind: "bill", order }); setOrder(undefined); }} />}{bill && <BillDialog b={bills.find((x) => x.id === bill.id) ?? bill} close={() => setBill(undefined)} />}
    {gone && <Confirm id="editor" title={`Archive ${gone.name}?`} submit="Confirm archive" onClose={() => setGone(undefined)} onConfirm={async () => { await send("DELETE", `admin/records/vendors/${gone.id}`); setGone(undefined); done("Archived successfully"); }}>Its orders, bills and payments are kept.</Confirm>}</>;
}

function VendorForm({ v, close, done }: { v?: Profile; close: () => void; done: () => void }) {
  const { properties, owner } = useWorkspace();
  return <Dialog id="editor" wide title={v ? `Edit ${v.name}` : "New vendor"} onClose={close}><Form submit="Save" onCancel={close} onSubmit={async (x) => { await send(v ? "PUT" : "POST", "vendors" + (v ? `/${v.id}` : ""), { name: x.name, category: x.category, phone: x.phone, services: x.services || null, contactPerson: x.contactPerson || null, email: x.email || null, address: x.address || null, taxNumber: x.taxNumber || null, terms: x.terms || null, agreementFrom: x.agreementFrom || null, agreementUntil: x.agreementUntil || null, propertyIds: properties.filter((p) => x[`property:${p.id}`]).map((p) => p.id) }); done(); }}>
    <TextField label="Vendor" name="name" maxLength={150} defaultValue={v?.name} /><TextField label="Service" name="category" maxLength={100} defaultValue={v?.category} suggestions={["Plumbing", "Electrical", "Air conditioning", "Lift", "Pest control", "Groceries", "Cleaning supplies"]} /><TextField label="Phone" name="phone" type="tel" maxLength={30} defaultValue={v?.phone} /><TextField label="Contact person" name="contactPerson" maxLength={150} defaultValue={v?.contactPerson ?? ""} optional /><TextField label="Email" name="email" type="email" maxLength={256} defaultValue={v?.email ?? ""} optional /><TextField label="GST number" name="taxNumber" maxLength={30} defaultValue={v?.taxNumber ?? ""} optional />
    <TextField label="Address" name="address" maxLength={300} defaultValue={v?.address ?? ""} optional wide /><TextAreaField label="What they do for you" name="services" maxLength={500} defaultValue={v?.services ?? ""} optional />
    <TextField label="Agreement from" name="agreementFrom" type="date" defaultValue={v?.agreementFrom ?? ""} optional /><TextField label="Agreement until" name="agreementUntil" type="date" defaultValue={v?.agreementUntil ?? ""} optional /><TextAreaField label="Agreed terms" name="terms" maxLength={1000} defaultValue={v?.terms ?? ""} optional />
    <fieldset className="checks wide"><legend>Works for</legend>{properties.map((p) => <CheckField key={p.id} label={p.name} name={`property:${p.id}`} value="yes" defaultChecked={v ? v.propertyIds.includes(p.id) || v.propertyId === p.id : properties.length === 1} />)}{owner && <p className="quiet">Choose none if the vendor works for every property.</p>}</fieldset></Form></Dialog>;
}

// Used here, and from a maintenance request that somebody outside has to fix.
export function OrderForm({ start = {}, close, done }: { start?: { vendorId?: number; propertyId?: number; title?: string; details?: string; recordId?: number; assetId?: number }; close: () => void; done: () => void }) {
  const [place, field] = usePlace(start.propertyId);
  const vendors = useVendors(place, place > 0), assets = useAssets(place, !start.recordId);
  return <Form submit="Save order" onCancel={close} onSubmit={async (v) => { await send("POST", "work-orders", { vendorId: Number(v.vendorId), propertyId: place, title: v.title, details: v.details || null, category: null, recordId: start.recordId ?? null, assetId: start.assetId ?? (v.assetId ? Number(v.assetId) : null), estimatedCost: Number(v.estimatedCost || 0), dueOn: v.dueOn || null }); done(); }}>
    {!start.recordId && field}<SelectField key={`v${vendors.length}`} label="Vendor" name="vendorId" placeholder="Select…" defaultValue={start.vendorId ?? ""} options={vendors.map((v) => ({ value: v.id, label: `${v.name}, ${v.category}` }))} /><TextField label="Work" name="title" maxLength={150} defaultValue={start.title} />
    {!start.recordId && assets.length > 0 && <SelectField label="Asset" name="assetId" optional placeholder="Not about an asset" defaultValue="" options={assets.map((a) => ({ value: a.id, label: `${a.code} ${a.name}` }))} />}<TextField label="Finish by" name="dueOn" type="date" min={today()} optional /><TextField label="Expected cost (₹)" name="estimatedCost" type="number" min={0} step="0.01" optional /><TextAreaField label="Details" name="details" maxLength={1000} defaultValue={start.details} optional /></Form>;
}

function VendorDialog({ id, close, open, pay }: { id: number; close: () => void; open: (o: Order) => void; pay: (b: Bill) => void }) {
  const { changed } = useWorkspace();
  const vendor = useResource<Profile>(`vendors/${id}`);
  const [edit, setEdit] = useState(false);
  const toast = useToast();
  return <><Dialog id="editor" wide title={vendor.data?.name ?? "Vendor"} eyebrow={vendor.data?.category} onClose={close}><Remote resource={vendor}>{(v) => <>
    <Stats label="Account"><Stat label="Billed" value={inr(v.billed)} /><Stat label="Paid" value={inr(v.paid)} /><Stat label="You owe" value={inr(v.outstanding)} tone={v.outstanding > 0 ? "warn" : undefined} /></Stats>
    <Details items={[["Phone", v.phone], ["Contact person", v.contactPerson], ["Email", v.email], ["Address", v.address], ["GST number", v.taxNumber], ["Agreement", v.agreementUntil && `${day(v.agreementFrom)} to ${day(v.agreementUntil)}`]]} />{v.services && <p className="prose">{v.services}</p>}{v.terms && <p className="prose"><strong>Agreed terms:</strong> {v.terms}</p>}<div className="actions"><Button onClick={() => setEdit(true)}>Edit</Button></div>
    {v.assets.length > 0 && <Card title="Looks after" level={3}><ul className="tags">{v.assets.map((a) => <li key={a.id}>{a.code} {a.name}{a.amcUntil && `, until ${day(a.amcUntil)}`}</li>)}</ul></Card>}
    <Card title="Latest work orders" level={3}>{v.orders.length ? <ul className="queue">{v.orders.map((o) => <li key={o.id}><div><strong>{o.title}</strong><small>{[o.property, day(o.issuedOn), o.rating && stars(o.rating)].filter(Boolean).join(" · ")}</small></div><Badge>{o.status}</Badge><Button variant="link" aria-label={`Open ${o.title}`} onClick={() => open(o)}>Open</Button></li>)}</ul> : <p className="quiet">No work yet.</p>}</Card>
    <Card title="Latest bills" level={3}>{v.bills.length ? <ul className="queue">{v.bills.map((b) => <li key={b.id}><div><strong>{b.number}, {inr(b.amount)}</strong><small>{day(b.billedOn)}</small></div>{billState(b)}<Button variant="link" aria-label={`Open bill ${b.number}`} onClick={() => pay(b)}>Open</Button></li>)}</ul> : <p className="quiet">No bills yet.</p>}</Card></>}</Remote></Dialog>
    {edit && vendor.data && <VendorForm v={vendor.data} close={() => setEdit(false)} done={() => { setEdit(false); vendor.reload(); changed(); toast("Saved successfully"); }} />}</>;
}

function OrderDialog({ o, close, bill }: { o: Order; close: () => void; bill: () => void }) {
  const { changed } = useWorkspace();
  const [step, setStep] = useState<"Completed" | "Cancelled" | "rate">();
  const toast = useToast();
  const move = async (status: string, note?: string, on?: string) => { await send("POST", `work-orders/${o.id}/status`, { status, note: note || null, on: on || null }); changed(); toast("Work order updated"); close(); };
  const open = ["Issued", "In progress"].includes(o.status);
  return <Dialog id="editor" title={o.title} eyebrow={`Work order #${o.id}`} onClose={close}><Details items={[["Status", <Badge key="s">{o.status}</Badge>], ["Vendor", o.vendor], ["Property", o.property], ["Ordered", day(o.issuedOn)], ["Finish by", day(o.dueOn)], ["Finished", day(o.completedOn)], ["Expected cost", o.estimatedCost ? inr(o.estimatedCost) : null], ["Billed", inr(o.billed)], ["Rating", o.rating && `${stars(o.rating)}${o.ratingNote ? `. ${o.ratingNote}` : ""}`]]} />
    {o.details && <p className="prose">{o.details}</p>}{o.completionNote && <p className="prose"><strong>What was done:</strong> {o.completionNote}</p>}
    {!step && <div className="actions">{o.status === "Issued" && <Form className="bare" submit="Work has started" plain onSubmit={() => move("In progress")} />}{open && <Button variant="primary" onClick={() => setStep("Completed")}>Finish</Button>}{o.status !== "Cancelled" && <Button onClick={bill}>Add bill</Button>}{o.status === "Completed" && <Button onClick={() => setStep("rate")}>{o.rating ? "Change rating" : "Rate the work"}</Button>}{open && <Button onClick={() => setStep("Cancelled")}>Cancel order</Button>}</div>}
    {step === "Completed" && <Form submit="Finish" cancel="Back" onCancel={() => setStep(undefined)} onSubmit={(v) => move("Completed", v.note, v.on)}><TextField label="Finished on" name="on" type="date" min={o.issuedOn} max={today()} defaultValue={today()} /><TextAreaField label="What was done" name="note" maxLength={500} optional /></Form>}
    {step === "Cancelled" && <Form submit="Cancel order" danger cancel="Back" onCancel={() => setStep(undefined)} onSubmit={(v) => move("Cancelled", v.note)}><TextAreaField label="Why" name="note" maxLength={500} /></Form>}
    {step === "rate" && <Form submit="Save rating" cancel="Back" onCancel={() => setStep(undefined)} onSubmit={async (v) => { await send("POST", `work-orders/${o.id}/rating`, { stars: Number(v.stars), comment: v.comment || null }); changed(); toast("Rating saved"); close(); }}><SelectField label="Quality" name="stars" options={["5", "4", "3", "2", "1"]} defaultValue={String(o.rating ?? 5)} /><TextAreaField label="Comment" name="comment" maxLength={300} defaultValue={o.ratingNote} optional /></Form>}</Dialog>;
}

function BillForm({ order, close, done }: { order?: Order; close: () => void; done: () => void }) {
  const [place, field] = usePlace(order?.propertyId);
  const vendors = useVendors(place, place > 0 && !order);
  return <Dialog id="editor" title="New vendor bill" eyebrow={order?.vendor} onClose={close}><p>This bill is approved when you save it. Bills that come from stock bought on credit by other staff wait for the owner.</p><Form submit="Save bill" onCancel={close} onSubmit={async (v) => { await send("POST", "vendor-bills", { vendorId: order?.vendorId ?? Number(v.vendorId), propertyId: place, number: v.number, amount: Number(v.amount), billedOn: v.billedOn, workOrderId: order?.id ?? null, category: v.category || null, description: v.description || null }); done(); }}>
    {!order && <>{field}<SelectField label="Vendor" name="vendorId" placeholder="Select…" defaultValue="" options={vendors.map((v) => ({ value: v.id, label: v.name }))} /></>}<TextField label="Bill number" name="number" maxLength={60} /><TextField label="Amount (₹)" name="amount" type="number" min={0.01} step="0.01" defaultValue={order?.estimatedCost || ""} /><TextField label="Bill date" name="billedOn" type="date" max={today()} defaultValue={today()} /><TextField label="Expense category" name="category" maxLength={60} defaultValue={order?.category || "Maintenance"} optional /><TextField label="What it is for" name="description" maxLength={200} defaultValue={order?.title} optional wide /></Form></Dialog>;
}

function BillDialog({ b, close }: { b: Bill; close: () => void }) {
  const { owner, changed } = useWorkspace();
  const toast = useToast();
  const finish = (message: string) => { changed(); toast(message); close(); };
  return <Dialog id="editor" wide title={`Bill ${b.number}`} eyebrow={b.vendor} onClose={close}><Details items={[["Status", <span key="s">{billState(b)}</span>], ["Amount", inr(b.amount)], ["Paid", inr(b.paid)], ["Left to pay", b.status === "Rejected" ? null : inr(left(b))], ["Bill date", day(b.billedOn)], ["Property", b.property], ["Category", b.category], ["For", b.description]]} />
    {b.status === "Submitted" && (owner ? <div className="actions"><Form className="bare" submit="Approve bill" onSubmit={async () => { await send("POST", `vendor-bills/${b.id}/decision`, { approve: true }); finish("Bill approved"); }} /><Form className="bare" submit="Reject bill" plain onSubmit={async () => { await send("POST", `vendor-bills/${b.id}/decision`, { approve: false }); finish("Bill rejected"); }} /></div> : <Notice>The owner has to approve this bill before it can be paid.</Notice>)}
    {b.status === "Approved" && left(b) > 0 && <Card title="Record a payment" level={3}><p className="quiet">Record it after you have paid. It becomes one expense.</p><Form submit="Save payment" onSubmit={async (v, _, key) => { const r = await send<{ status?: string }>("POST", `vendor-bills/${b.id}/payments`, { amount: Number(v.amount), method: v.method, paidOn: v.paidOn, reference: v.reference || null }, key); finish(r?.status === "Awaiting approval" ? "Payment sent to the owner for approval" : "Payment recorded"); }}><TextField label="Amount (₹)" name="amount" type="number" min={0.01} max={left(b)} step="0.01" defaultValue={left(b)} /><SelectField label="Method" name="method" options={METHODS} placeholder="Select…" defaultValue="" /><TextField label="Paid on" name="paidOn" type="date" max={today()} defaultValue={today()} /><TextField label="Reference" name="reference" maxLength={200} optional /></Form></Card>}
    <FileList base={`vendor-bills/${b.id}/files`} title="Invoice from the vendor" accept="image/png,image/jpeg,image/webp,application/pdf" hint="PDF or photo, up to 5 MB." /></Dialog>;
}
