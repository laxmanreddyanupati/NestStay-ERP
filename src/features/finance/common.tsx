import { useState, type ReactNode } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, query, send, type Paged } from "../../lib/api";
import { day, inr, month, paise, today } from "../../lib/format";
import { useDebounced, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Details, Dialog, EmptyState, Form, Remote, SelectField, TextAreaField, TextField, useToast } from "../../ui";

export const METHODS = ["UPI", "Cash", "Bank transfer", "Card"];
export type Due = { id: number; month: string; kind: string; dueDate: string; amount: number; balance: number };
export type Entry = { date: string; kind: string; details: string; charge: number; credit: number; balance: number };
export type Account = {
  id: number; name: string; phone: string; status: string; property: string; room: string; bed: number | null; rent: number; rentPlan: string; joinedOn: string; checkoutDate: string | null; depositAgreed: number | null; due: number; advance: number; overdue: number; unpaid: Due[];
  opening: number; entries: Entry[]; closing: number; depositOpening: number; depositEntries: Entry[]; depositClosing: number;
};
export type AccountRow = { id: number; name: string; property: string; room: string; bed: number | null; status: string; rentPlan: string; rent: number; due: number; advance: number; deposit: number };

export function useSave() {
  const [error, setError] = useState("");
  return [(path: string, name: string) => { setError(""); void download(path, name).catch((e) => setError(e.message)); }, error && <Alert>{error}</Alert>] as const;
}

// What a charge is for, in the words used on the invoice.
export const invoiceName = (i: { kind: string; month: string }) => `${i.kind} · ${month(i.month)}`;

// Anyone with an account, living here or gone. A search box appears when the list is long.
export function AccountField({ onChange, value, status = "Active" }: { onChange: (id: number) => void; value?: number; status?: string }) {
  const { propertyId } = useWorkspace();
  const [text, setText] = useState("");
  const term = useDebounced(text.trim());
  const people = useResource<Paged<AccountRow>>("accounts" + query({ page: 1, pageSize: 100, status, search: term, propertyId, sort: "name" }));
  const many = text !== "" || (people.data?.total ?? 0) > 100;
  return <>
    {many && <TextField label="Find resident" value={text} onChange={(e) => setText(e.target.value)} optional />}
    <SelectField label="Resident" name="residentId" placeholder={people.loading ? "Loading…" : "Select…"} value={value || ""} onChange={(e) => onChange(Number(e.target.value))} hint={people.error || undefined} wide={!many}
      options={(people.data?.items ?? []).map((p) => ({ value: p.id, label: `${p.name} · ${p.property} / ${p.room}${p.bed ? ` / ${p.bed}` : ""}` }))} />
  </>;
}

// ---- Recording a payment ----

export function PaymentDialog({ residentId, close }: { residentId?: number; close: () => void }) {
  const { changed } = useWorkspace();
  const toast = useToast();
  const [person, setPerson] = useState(residentId ?? 0);
  const account = useResource<Account>(person ? `accounts/${person}` : null);
  const [amount, setAmount] = useState<string>();
  const [choose, setChoose] = useState(false);
  const [parts, setParts] = useState<Record<number, string>>({});
  const [repeated, setRepeated] = useState(false);
  const due = account.data?.due ?? 0, paid = amount ?? (due > 0 ? String(due) : ""), given = Object.values(parts).reduce((s, v) => s + paise(v || 0), 0), left = paise(paid || 0) - (choose ? given : Math.min(paise(paid || 0), paise(due)));
  return <Dialog id="editor" title={account.data && residentId ? `Record a payment from ${account.data.name}` : "Record a payment"} onClose={close} wide>
    <p>Record money only after you have received it. The receipt is made for you.</p>
    <Form submit="Save" onCancel={close} disabled={choose && left < 0} onSubmit={async (v, _, key) => {
      try {
        await send("POST", "receipts", { residentId: person, amount: Number(v.amount), method: v.method, receivedOn: v.receivedOn, reference: v.reference, note: v.note, allowDuplicate: !!v.allowDuplicate, allocations: choose ? Object.entries(parts).filter(([, x]) => Number(x) > 0).map(([id, x]) => ({ invoiceId: Number(id), amount: Number(x) })) : null }, key);
      } catch (e) { if ((e as Error).message.includes("reference was already")) setRepeated(true); throw e; }
      toast("Payment recorded. The receipt is ready under Receipts."); changed(); close();
    }}>
      {!residentId && <AccountField value={person} onChange={(id) => { setPerson(id); setAmount(undefined); setParts({}); }} />}
      <TextField label="Amount (₹)" name="amount" type="number" min={0.01} step="0.01" value={paid} onChange={(e) => setAmount(e.target.value)} />
      <SelectField label="Method" name="method" options={METHODS} placeholder="Select…" defaultValue="" />
      <TextField label="Received on" name="receivedOn" type="date" max={today()} defaultValue={today()} />
      <TextField label="Reference" name="reference" maxLength={200} hint="UPI, bank or card reference" optional />
      <TextField label="Note" name="note" maxLength={300} optional />
      {repeated && <div className="wide"><CheckField label="This is a different payment with the same reference" name="allowDuplicate" value="yes" /></div>}
      {person > 0 && <div className="wide"><Remote resource={account} rows={1}>{(a) => a.unpaid.length ? <>
        <CheckField label="Choose which invoices this pays" checked={choose} onChange={(e) => setChoose(e.target.checked)} hint="Otherwise the oldest dues are paid first." />
        {choose && <ul className="queue">{a.unpaid.map((i) => <li key={i.id}><div><strong>{invoiceName(i)}</strong><small>{inr(i.balance)} due {day(i.dueDate)}</small></div><input className="short" type="number" min={0} max={i.balance} step="0.01" aria-label={`Amount for ${invoiceName(i)}`} value={parts[i.id] ?? ""} onChange={(e) => setParts({ ...parts, [i.id]: e.target.value })} /></li>)}</ul>}
        <p className="total" aria-live="polite">{left < 0 ? `The invoices add up to ${inr(-left / 100)} more than the payment.` : <>Dues {inr(a.due)}. {left > 0 ? <><strong>{inr(left / 100)}</strong> stays as an advance for the next invoice.</> : "No advance is left over."}</>}</p>
      </> : <p className="total">Nothing is due. The full amount stays as an advance for the next invoice.</p>}</Remote></div>}
    </Form>
  </Dialog>;
}

// ---- One invoice ----

type Invoice = {
  invoice: { id: number; residentId: number; resident: string; property: string; room: string; month: string; kind: string; periodStart: string | null; periodEnd: string | null; dueDate: string; amount: number; cancelledAt: string | null; cancelReason: string | null };
  lines: { id: number; kind: string; description: string; amount: number; occurredOn: string; by: string | null }[]; payments: { id: number; receiptId: number | null; amount: number; method: string; paidOn: string; reference: string }[]; paid: number; balance: number; otherDues: number; advance: number;
};
export function InvoiceDialog({ id, close }: { id: number; close: () => void }) {
  const { owner, changed } = useWorkspace();
  const invoice = useResource<Invoice>(`billing/invoices/${id}`);
  const [step, setStep] = useState<"credit" | "cancel">();
  const toast = useToast();
  const act = async (path: string, body: unknown, message: string) => { await send("POST", `billing/invoices/${id}/${path}`, body); setStep(undefined); toast(message); invoice.reload(); changed(); };
  return <Dialog id="editor" title={invoice.data ? `${invoice.data.invoice.kind} invoice #${id}` : "Invoice"} eyebrow={invoice.data?.invoice.resident} onClose={close} wide><Remote resource={invoice}>{({ invoice: i, ...d }) => <>
    {i.cancelledAt && <Alert>Cancelled: {i.cancelReason}</Alert>}
    <Details items={[["Period", i.periodStart && i.periodEnd ? `${day(i.periodStart)} to ${day(i.periodEnd)}` : month(i.month)], ["Due", day(i.dueDate)], ["Total", inr(i.amount)], ["Paid", inr(d.paid)], ["Balance", inr(d.balance)], ["Other dues", inr(d.otherDues)]]} />
    <Card title="Charges" level={3}><ul className="queue">{d.lines.map((l) => <li key={l.id}><div><strong>{l.kind}</strong><small>{[l.description, day(l.occurredOn), l.by].filter(Boolean).join(" · ")}</small></div><span className="nowrap">{inr(l.amount)}</span></li>)}</ul></Card>
    <Card title="Payments" level={3}>{d.payments.length ? <ul className="queue">{d.payments.map((p) => <li key={p.id}><div><strong>{p.amount < 0 ? "Payment reversed" : p.method}</strong><small>{[day(p.paidOn), p.reference, p.receiptId && `receipt ${p.receiptId}`].filter(Boolean).join(" · ")}</small></div><span className="nowrap">{inr(p.amount)}</span></li>)}</ul> : <p className="quiet">Nothing paid yet.</p>}</Card>
    {owner && !i.cancelledAt && !step && <div className="actions"><Button onClick={() => setStep("credit")}>Give a discount or credit</Button><Button variant="danger" onClick={() => setStep("cancel")}>Cancel invoice</Button></div>}
    {step === "credit" && <Card title="Discount or credit" level={3}><Form submit="Add credit" cancel="Back" onCancel={() => setStep(undefined)} onSubmit={(v) => act("credit", { amount: Number(v.amount), reason: v.reason, discount: v.type === "Discount" }, "Credit added to the invoice")}>
      <SelectField label="Type" name="type" options={["Credit note", "Discount"]} /><TextField label="Amount (₹)" name="amount" type="number" min={0.01} max={i.amount} step="0.01" /><TextAreaField label="Reason" name="reason" maxLength={150} /></Form></Card>}
    {step === "cancel" && <Card title="Cancel this invoice" level={3}><p className="quiet">The invoice stays on record with a credit note for its full amount. Anything already paid becomes the resident's advance.</p><Form submit="Confirm cancellation" danger cancel="Back" onCancel={() => setStep(undefined)} onSubmit={(v) => act("cancel", { reason: v.reason, reissue: !!v.reissue }, "Invoice cancelled")}>
      <TextAreaField label="Reason" name="reason" maxLength={150} /><CheckField label="Let this period be billed again" name="reissue" value="yes" /></Form></Card>}
  </>}</Remote></Dialog>;
}

// ---- Entries with a running balance ----

export function Entries({ rows, opening, label, empty }: { rows: Entry[]; opening: number; label: string; empty: string }) {
  if (!rows.length && !opening) return <EmptyState icon="book" title={empty} />;
  return <div className="table-scroll" role="region" aria-label={label} tabIndex={0}><table><caption className="sr-only">{label}</caption><thead><tr><th scope="col">Date</th><th scope="col">Entry</th><th scope="col">Details</th><th scope="col" className="numeric">Charged</th><th scope="col" className="numeric">Paid or credited</th><th scope="col" className="numeric">Balance</th></tr></thead><tbody>
    {opening !== 0 && <tr><td data-label="Entry" colSpan={5}>Opening balance</td><td data-label="Balance" className="numeric">{inr(opening)}</td></tr>}
    {rows.map((e, n) => <tr key={n}><td data-label="Date" className="nowrap">{day(e.date)}</td><td data-label="Entry">{e.kind}</td><td data-label="Details">{e.details || "—"}</td><td data-label="Charged" className="numeric">{e.charge ? inr(e.charge) : "—"}</td><td data-label="Paid or credited" className="numeric">{e.credit ? inr(e.credit) : "—"}</td><td data-label="Balance" className="numeric">{inr(e.balance)}</td></tr>)}
  </tbody></table></div>;
}

export type Lines = { group: string; label: string; amount: number }[];
// A settlement's figures, kept in the order they are worked out.
export function SettlementLines({ lines }: { lines: Lines }) {
  const groups = [...new Set(lines.map((l) => l.group))];
  return <>{groups.map((g) => <Card key={g} title={g} level={3}><ul className="queue">{lines.filter((l) => l.group === g).map((l, n) => <li key={n}><span>{l.label}</span><span className="nowrap">{inr(l.amount)}</span></li>)}</ul></Card>)}</>;
}

export const Status = ({ children }: { children: ReactNode }) => <Badge tone={children === "Completed" || children === "Paid" ? "good" : children === "Reversed" || children === "Reversal" || children === "Cancelled" ? "neutral" : undefined}>{String(children)}</Badge>;

// Files kept with an expense or a meter reading.
export function FileList({ base, title: heading, accept, hint }: { base: string; title: string; accept: string; hint: string }) {
  const files = useResource<{ id: number; fileName: string; createdAt: string }[]>(base);
  const [save, error] = useSave();
  return <Card title={heading} level={3}>{error}<Remote resource={files} rows={1}>{(list) => <>
    {list.length ? <ul className="queue">{list.map((f) => <li key={f.id}><div><strong>{f.fileName}</strong><small>{day(f.createdAt)}</small></div><Button onClick={() => save(`${base}/${f.id}`, f.fileName)}>Download</Button></li>)}</ul> : <p className="quiet">No files yet.</p>}
    {list.length < 5 && <Form submit="Upload" onSubmit={async (_, form) => { await send("POST", base, form); files.reload(); }}><TextField label="Add a file" name="file" type="file" accept={accept} hint={hint} wide /></Form>}
  </>}</Remote></Card>;
}
