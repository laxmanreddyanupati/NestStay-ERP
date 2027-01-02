import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, query, saveBlob, send } from "../../lib/api";
import { day, inr, moment, month, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Details, Dialog, Form, Notice, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Column, type Row } from "../../ui/DataTable";
import { InvoiceDialog, invoiceName, METHODS, PaymentDialog, Status, useSave } from "../finance/common";

type Invoice = Row & { resident: string; kind: string; month: string; dueDate: string; amount: number; paid: number; balance: number; status: string; overdue: boolean };
type Summary = { income: number; outstanding: number; invoices: number; activeResidents: number; properties: number; depositsHeld: number; refunds: number; billed: number };

const invoiceColumns: Column<Invoice>[] = [
  { key: "resident", label: "Resident", sort: true }, { key: "month", label: "Month", sort: true, render: (r) => <>{month(r.month)}{r.kind !== "Rent" && <small> {r.kind}</small>}</> }, { key: "dueDate", label: "Due date", sort: true, render: (r) => day(r.dueDate) }, { key: "amount", label: "Amount", sort: true, numeric: true, render: (r) => inr(r.amount) },
  { key: "paid", label: "Paid", sort: true, numeric: true, render: (r) => inr(r.paid) }, { key: "balance", label: "Balance", sort: true, numeric: true, render: (r) => inr(r.balance) }, { key: "status", label: "Status", render: (r) => <><Badge>{r.status}</Badge>{r.overdue && <Badge>Overdue</Badge>}</> },
];

function useSummary() {
  const { propertyId, revision } = useWorkspace();
  const summary = useResource<Summary>("reports/summary" + query({ propertyId }));
  useReloadOn(revision, summary.reload);
  return summary;
}

function InvoiceTable({ status, filters }: { status?: string; filters: string[] }) {
  const { propertyId, revision, changed } = useWorkspace();
  const [collecting, setCollecting] = useState<Invoice>();
  const [open, setOpen] = useState<number>();
  const [error, setError] = useState("");
  const toast = useToast();
  return <>
    {error && <Alert>{error}</Alert>}
    <DataTable<Invoice> path="invoices" label="Invoices" icon="card" exportName="Invoices" search="Search by resident or month" revision={revision} params={{ propertyId }} columns={invoiceColumns} dates initial={status ? { status } : {}} initialSort={status === "Due" ? { key: "dueDate", dir: "asc" } : undefined}
      filters={[{ key: "status", label: "Filter status", options: filters, all: "All invoices" }]} empty={{ title: "No invoices yet" }}
      actions={(r) => <><Button variant="link" onClick={() => setOpen(r.id)}>Details</Button>{r.balance > 0 && <Button variant="link" onClick={() => setCollecting(r)}>Collect</Button>}<Button variant="link" onClick={() => { setError(""); download(`invoices/${r.id}/pdf`, `invoice-${r.id}.pdf`).catch((e) => setError(e.message)); }}>Invoice PDF</Button></>} />
    {open !== undefined && <InvoiceDialog id={open} close={() => setOpen(undefined)} />}
    {collecting && (
      <Dialog id="editor" title={`Collect ${collecting.kind === "Rent" ? "rent" : "payment"} from ${collecting.resident}`} eyebrow={month(collecting.month)} onClose={() => setCollecting(undefined)}>
        <p>Outstanding: <strong>{inr(collecting.balance)}</strong>. Record a payment only after you have received it.</p>
        <Form submit="Save" onCancel={() => setCollecting(undefined)} onSubmit={async (v, _, key) => {
          await send("POST", "payments", { invoiceId: collecting.id, amount: Number(v.amount), method: v.method, paidOn: v.paidOn, reference: v.reference }, key);
          setCollecting(undefined);
          toast("Payment recorded. The receipt is ready under Receipts.");
          changed();
        }}>
          <TextField label="Amount (₹)" name="amount" type="number" min={0.01} max={collecting.balance} step="0.01" defaultValue={collecting.balance} />
          <SelectField label="Method" name="method" options={METHODS} placeholder="Select…" defaultValue="" />
          <TextField label="Paid on" name="paidOn" type="date" max={today()} defaultValue={today()} />
          <TextField label="Reference" name="reference" maxLength={200} optional />
        </Form>
      </Dialog>
    )}
  </>;
}

export function PaymentsPage() {
  const { entry, changed } = useWorkspace();
  const [generating, setGenerating] = useState(false);
  const [paying, setPaying] = useState(!!entry.add);
  const [period, setPeriod] = useState(today().slice(0, 7));
  const lastDay = period ? `${period}-${new Date(Number(period.slice(0, 4)), Number(period.slice(5)), 0).getDate()}` : undefined;
  const toast = useToast();
  return (
    <>
      <PageHeader title="Rent & payments" sub="Invoices, balances and collections."><Button onClick={() => setPaying(true)}>Record payment</Button><Button variant="primary" icon="plus" onClick={() => setGenerating(true)}>Generate invoices</Button></PageHeader>
      <InvoiceTable status={entry.status ?? undefined} filters={["Due", "Due soon", "Overdue", "Unpaid", "Partial", "Paid", "Cancelled"]} />
      {paying && <PaymentDialog close={() => setPaying(false)} />}
      {generating && (
        <Dialog id="editor" title="Generate rent invoices" onClose={() => setGenerating(false)}>
          <p>Creates one invoice for each active resident who does not already have one for the month.</p>
          <Form submit="Save" onCancel={() => setGenerating(false)} onSubmit={async (v) => { const r = await send<{ added: number }>("POST", "invoices/generate", v); setGenerating(false); toast(r.added === 1 ? "1 invoice generated" : `${r.added} invoices generated`); changed(); }}>
            <TextField label="Billing month" name="month" type="month" value={period} onChange={(e) => setPeriod(e.target.value)} />
            <TextField key={period} label="Due date" name="dueDate" type="date" min={`${period}-01`} max={lastDay} defaultValue={period === today().slice(0, 7) ? today() : `${period}-05`} />
          </Form>
        </Dialog>
      )}
    </>
  );
}

export function DuesPage() {
  const summary = useSummary();
  return (
    <>
      <PageHeader title="Dues follow-up" sub="Unpaid rent, oldest first." />
      <Remote resource={summary} rows={1}>{(s) => <Stats label="Dues"><Stat label="Outstanding" value={inr(s.outstanding)} tone={s.outstanding > 0 ? "warn" : undefined} /><Stat label="Billed in total" value={inr(s.billed)} /><Stat label="Received in total" value={inr(s.income)} /></Stats>}</Remote>
      <InvoiceTable status="Due" filters={["Due", "Overdue", "Unpaid", "Partial"]} />
    </>
  );
}

type Payment = Row & { invoiceId: number; resident: string; month: string; amount: number; method: string; paidOn: string; reference: string };
type Receipt = Row & { residentId: number; resident: string; property: string; amount: number; settled: number; method: string; receivedOn: string; reference: string; status: string; note: string; recordedBy: string | null };
const TABS = ["Receipts", "By invoice"] as const;
export function ReceiptsPage() {
  const { propertyId, revision } = useWorkspace();
  const [tab, setTab] = useState<(typeof TABS)[number]>("Receipts");
  const [open, setOpen] = useState<number>();
  const [save, error] = useSave();
  return (
    <>
      <PageHeader title="Receipts" sub="Every payment received, with a stored receipt." />
      <Tabs label="Receipt views" options={TABS} value={tab} onChange={setTab} />
      {error}
      {tab === "Receipts" ? <DataTable<Receipt> path="receipts" label="Receipts" icon="receipt" exportName="Receipts" search="Search by resident or reference" revision={revision} params={{ propertyId }} dates filters={[{ key: "method", label: "Filter method", options: [...METHODS, "Online"], all: "All methods" }, { key: "status", label: "Filter status", options: ["Completed", "Reversed", "Reversal"], all: "All receipts" }]}
        columns={[{ key: "id", label: "Receipt", render: (r) => `#${r.id}` }, { key: "resident", label: "Resident", sort: true }, { key: "amount", label: "Amount", sort: true, numeric: true, render: (r) => inr(r.amount) }, { key: "settled", label: "Used for invoices", numeric: true, render: (r) => inr(r.settled) }, { key: "method", label: "Method" }, { key: "receivedOn", label: "Received on", sort: true, render: (r) => day(r.receivedOn) }, { key: "reference", label: "Reference" }, { key: "status", label: "Status", render: (r) => <Status>{r.status}</Status> }]}
        empty={{ title: "No payments received yet" }} actions={(r) => <><Button variant="link" onClick={() => setOpen(r.id)}>Details</Button><Button variant="link" onClick={() => save(`receipts/${r.id}/pdf`, `receipt-${r.id}.pdf`)}>Receipt PDF</Button></>} />
        : <DataTable<Payment> path="payments" label="Payments" icon="receipt" exportName="Payments by invoice" search="Search by resident or reference" revision={revision} params={{ propertyId }} dates filters={[{ key: "status", label: "Filter method", options: [...METHODS, "Online", "Deposit"], all: "All methods" }]}
        columns={[{ key: "invoiceId", label: "Invoice", render: (r) => `#${r.invoiceId}` }, { key: "resident", label: "Resident", sort: true }, { key: "month", label: "For", render: (r) => month(r.month) }, { key: "amount", label: "Amount", sort: true, numeric: true, render: (r) => inr(r.amount) }, { key: "method", label: "Method", sort: true }, { key: "paidOn", label: "Paid on", sort: true, render: (r) => day(r.paidOn) }, { key: "reference", label: "Reference" }]}
        empty={{ title: "No payments received yet" }} />}
      {open !== undefined && <ReceiptDialog id={open} close={() => setOpen(undefined)} />}
    </>
  );
}

function ReceiptDialog({ id, close }: { id: number; close: () => void }) {
  const { owner, changed } = useWorkspace();
  const receipt = useResource<{ receipt: Receipt & { source: string }; invoices: { id: number; invoiceId: number; month: string; kind: string; amount: number; paidOn: string }[]; reversal: { id: number; receivedOn: string; note: string } | null }>(`receipts/${id}`);
  const [reversing, setReversing] = useState(false);
  const toast = useToast();
  return <Dialog id="editor" title={`Receipt #${id}`} eyebrow={receipt.data?.receipt.resident} onClose={close}><Remote resource={receipt}>{({ receipt: r, invoices, reversal }) => <>
    <Details items={[["Amount", inr(r.amount)], ["Method", r.method], ["Received on", day(r.receivedOn)], ["Reference", r.reference], ["Status", <Status key="s">{r.status}</Status>], ["Recorded by", r.recordedBy ?? (r.method === "Online" ? "Payment provider" : null)], ["Note", r.note]]} />
    {reversal && <Notice>Reversed on {day(reversal.receivedOn)}. {reversal.note}</Notice>}
    <Card title="Used for" level={3}>{invoices.length ? <ul className="queue">{invoices.map((i) => <li key={i.id}><span>Invoice #{i.invoiceId}, {invoiceName(i)}</span><span className="nowrap">{inr(i.amount)}</span></li>)}</ul> : <p className="quiet">Kept as an advance.</p>}{r.status === "Completed" && r.amount > r.settled && invoices.length > 0 && <p className="quiet">{inr(r.amount - r.settled)} is not used for an invoice.</p>}</Card>
    {owner && r.status === "Completed" && r.method !== "Online" && !reversing && <Button variant="danger" onClick={() => setReversing(true)}>Reverse this receipt</Button>}
    {reversing && <Card title="Reverse this receipt" level={3}><p className="quiet">Use this when the payment bounced or was entered by mistake. Both entries stay in the history, and the invoices become unpaid again.</p><Form submit="Confirm reversal" danger cancel="Back" onCancel={() => setReversing(false)} onSubmit={async (v) => { await send("POST", `receipts/${id}/reverse`, { reason: v.reason }); toast("Receipt reversed"); setReversing(false); receipt.reload(); changed(); }}><TextAreaField label="Reason" name="reason" maxLength={250} /></Form></Card>}
  </>}</Remote></Dialog>;
}

export function LedgerPage() {
  const { propertyId, revision } = useWorkspace();
  return (
    <>
      <PageHeader title="Deposit ledger" sub="Each deposit collected, deducted, applied to rent or refunded." />
      <DataTable<Row & { createdAt: string; resident: string; kind: string; amount: number }> path="ledger" label="Deposit ledger" icon="book" exportName="Ledger" search="Search ledger" revision={revision} params={{ propertyId }} filters={[{ key: "status", label: "Filter entry", options: ["Collection", "Rent", "Damage", "Refund"], all: "All entries" }]}
        columns={[{ key: "createdAt", label: "Date", sort: true, render: (r) => moment(r.createdAt) }, { key: "resident", label: "Resident", sort: true }, { key: "kind", label: "Entry", sort: true }, { key: "amount", label: "Amount", sort: true, numeric: true, render: (r) => inr(r.amount) }]} empty={{ title: "No deposit activity yet" }} />
    </>
  );
}

export function ReportsPage() {
  const summary = useSummary();
  const { properties, propertyId } = useWorkspace();
  return (
    <>
      <PageHeader title="Reports & exports" sub={propertyId ? properties.find((p) => p.id === propertyId)?.name : "All properties"} />
      <Remote resource={summary} rows={3}>{(s) => {
        const rows: [string, string, string | number][] = [["Rent received", inr(s.income), s.income], ["Rent billed", inr(s.billed), s.billed], ["Outstanding rent", inr(s.outstanding), s.outstanding], ["Invoices", String(s.invoices), s.invoices], ["Active residents", String(s.activeResidents), s.activeResidents], ["Properties", String(s.properties), s.properties], ["Deposits held", inr(s.depositsHeld), s.depositsHeld], ["Deposits refunded", inr(s.refunds), s.refunds]];
        return <>
          <div className="filters"><Button className="export" onClick={() => saveBlob(new Blob(["\uFEFFMetric,Value\r\n" + rows.map(([k, , v]) => `"${k}","${v}"`).join("\r\n")], { type: "text/csv" }), "Reports.csv")}>Export CSV</Button></div>
          <div className="table-scroll"><table><caption className="sr-only">Summary</caption><thead><tr><th scope="col">Metric</th><th scope="col" className="numeric">Value</th></tr></thead><tbody>{rows.map(([k, v]) => <tr key={k}><td data-label="Metric">{k}</td><td data-label="Value" className="numeric">{v}</td></tr>)}</tbody></table></div>
          <p className="quiet">Collections, dues, profit and every other report with dates and totals are under Financial reports.</p>
        </>;
      }}</Remote>
    </>
  );
}
