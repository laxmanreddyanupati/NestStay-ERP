import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query } from "../../lib/api";
import { day, inr, plural, today } from "../../lib/format";
import { useDebounced, useReloadOn, useRefreshOnReturn, useResource } from "../../lib/hooks";
import { Button, Card, EmptyState, PageHeader, Remote, Stat, Stats } from "../../ui";
import { Split, Trend } from "../dashboard/Overview";
import { useSave } from "./common";

const monthStart = (back = 0) => { const [y, m] = today().split("-").map(Number); return new Date(Date.UTC(y, m - 1 - back, 1)).toISOString().slice(0, 10); };
const dayBefore = (value: string) => new Date(Date.parse(value) - 86_400_000).toISOString().slice(0, 10);
const yearStart = () => { const [y, m] = today().split("-").map(Number); return `${m >= 4 ? y : y - 1}-04-01`; };
const PRESETS: [string, () => [string, string]][] = [["This month", () => [monthStart(), today()]], ["Last month", () => [monthStart(1), dayBefore(monthStart())]], ["Financial year", () => [yearStart(), today()]]];
type Range = { from: string; to: string };
function Period({ range, onChange }: { range: Range; onChange: (r: Range) => void }) {
  return <><span className="range"><label htmlFor="fin-from">From</label><input id="fin-from" type="date" value={range.from} max={range.to} onChange={(e) => onChange({ ...range, from: e.target.value })} /><label htmlFor="fin-to">To</label><input id="fin-to" type="date" value={range.to} min={range.from} onChange={(e) => onChange({ ...range, to: e.target.value })} /></span>
    {PRESETS.map(([name, dates]) => { const [from, to] = dates(); return <button type="button" className="chip" key={name} aria-pressed={from === range.from && to === range.to} onClick={() => onChange({ from, to })}>{name}</button>; })}</>;
}

// ---- Finance overview ----

type Overview = {
  collected: number; collectedToday: number; revenue: number; expenses: number; profit: number; outstanding: number; overdue: number; overdueInvoices: number; depositsHeld: number; advances: number; dueSoon: number;
  refundsToApprove: number; refundsToPay: number; refundsAmount: number; expensesToApprove: number; settlementsToApprove: number; readingsToBill: number; unmatched: number;
  byMethod: { name: string; amount: number }[]; byCategory: { name: string; amount: number }[]; trend: { month: string; collected: number; revenue: number; expenses: number }[];
};
export function FinanceOverview() {
  const { go, propertyId, revision, owner } = useWorkspace();
  const [range, setRange] = useState<Range>({ from: monthStart(), to: today() });
  const overview = useResource<Overview>(range.from && range.to && range.from <= range.to ? "finance/overview" + query({ ...range, propertyId }) : null);
  useReloadOn(revision, overview.reload);
  useRefreshOnReturn(overview.reload);
  return <>
    <PageHeader title="Finance overview" sub="What came in, what you earned, what is owed and what you hold for residents."><Button variant="primary" onClick={() => go("Payments", { add: true })}>Record payment</Button><Button onClick={() => go("Billing")}>Issue invoices</Button><Button onClick={() => go("Financial reports")}>Reports</Button></PageHeader>
    <div className="filters" role="group" aria-label="Reporting period"><Period range={range} onChange={setRange} /></div>
    <Remote resource={overview} rows={6}>{(o) => { const waiting: [number, string, string, string, string?][] = [[o.refundsToApprove, "refund to approve", "refunds to approve", "Settlements", "Refunds"], [o.refundsToPay, "refund to pay", "refunds to pay", "Settlements", "Refunds"], [o.settlementsToApprove, "settlement to approve", "settlements to approve", "Settlements"], [o.expensesToApprove, "expense to approve", "expenses to approve", "Expenses", "Awaiting approval"], [o.readingsToBill, "meter reading to bill", "meter readings to bill", "Meters", "Bill"], [o.unmatched, "bank entry to match", "bank entries to match", "Reconciliation"]]; const open = waiting.filter(([n]) => n > 0); return <>
      <Stats label="In this period"><Stat label="Collected" value={inr(o.collected)} note={`${inr(o.collectedToday)} today`} /><Stat label="Revenue" value={inr(o.revenue)} note="billed and earned" /><Stat label="Expenses" value={inr(o.expenses)} /><Stat label="Profit" value={inr(o.profit)} note="revenue less expenses" tone={o.profit < 0 ? "warn" : undefined} /></Stats>
      <Stats label="As of now"><Stat label="Outstanding" value={inr(o.outstanding)} note={o.overdueInvoices ? `${inr(o.overdue)} overdue` : "nothing overdue"} tone={o.overdue ? "warn" : undefined} /><Stat label="Due in 30 days" value={inr(o.dueSoon)} /><Stat label="Advances" value={inr(o.advances)} note="paid before it was due" /><Stat label="Deposits held" value={inr(o.depositsHeld)} note="owed back, not income" /></Stats>
      <div className="grid two"><Card title="Collected and spent, six months"><Trend first="Collected" second="Expenses" rows={o.trend.map((t) => ({ month: t.month, income: t.collected, expenses: t.expenses, last: inr(t.revenue) }))} lastLabel="Revenue" /></Card>
        <Card title="Needs your attention">{open.length ? <ul className="queue">{open.map(([n, one, many, page, status]) => <li key={one}><span>{plural(n, one, many)}</span><Button onClick={() => go(page, { status })} aria-label={`Open ${plural(n, one, many)}`}>Open</Button></li>)}</ul> : <EmptyState icon="check" title="Nothing is waiting" />}{owner && <Button variant="link" onClick={() => go("Automations")}>Set up reminders and reports</Button>}</Card></div>
      <div className="grid two"><Card title="Collected by method"><Split rows={o.byMethod} total={o.collected} empty="No payments in this period" /></Card><Card title="Expenses by category"><Split rows={o.byCategory} total={o.expenses} empty="No expenses in this period" /></Card></div>
    </>; }}</Remote>
  </>;
}

// ---- Reports ----

type Info = { key: string; title: string; help: string; dated: boolean; grouped?: boolean };
type Column = { key: string; title: string; kind?: string | null };
type Report = { title: string; subtitle: string; columns: Column[]; rows: (string | number | null)[][]; totals: (string | number | null)[] | null; page: number; pageSize: number; total: number };
const numeric = (c: Column) => ["money", "number", "percent", "days", "rate"].includes(c.kind ?? "");
const show = (c: Column, v: string | number | null) => v === null || v === "" ? "—" : c.kind === "money" || c.kind === "rate" ? inr(v) : c.kind === "date" ? day(String(v)) : c.kind === "percent" ? `${v}%` : typeof v === "number" ? v.toLocaleString("en-IN", { maximumFractionDigits: 2 }) : v;

export const FinanceReportsPage = () => <Reports heading="Financial reports" source="finance/reports" first="collections" />;
export const OperationsReportsPage = () => <Reports heading="Operations reports" source="operations/reports" first="complaint-times" />;
function Reports({ heading, source, first }: { heading: string; source: string; first: string }) {
  const { entry, propertyId, revision } = useWorkspace();
  const list = useResource<Info[]>(source);
  const [key, setKey] = useState(entry.status ?? first);
  const [range, setRange] = useState<Range>({ from: monthStart(), to: today() });
  const [group, setGroup] = useState("day");
  const [text, setText] = useState("");
  const search = useDebounced(text.trim());
  const info = list.data?.find((r) => r.key === key);
  const criteria = query({ ...(info?.dated ? range : {}), propertyId, group: info?.grouped ? group : undefined, search });
  const [position, setPosition] = useState({ at: "", page: 1 });
  const at = key + criteria, page = position.at === at ? position.page : 1;
  const join = criteria ? "&" : "?";
  const report = useResource<Report>(info && (!info.dated || (range.from && range.to && range.from <= range.to)) ? `${source}/${key}${criteria}${join}page=${page}` : null);
  useReloadOn(revision, report.reload);
  const [save, error] = useSave();
  return <>
    <PageHeader title={heading} sub={info?.help}>{["pdf", "xlsx", "csv"].map((f) => <Button key={f} disabled={!info} onClick={() => save(`${source}/${key}${criteria}${join}format=${f}`, `${key}.${f}`)}>{f === "xlsx" ? "Excel" : f.toUpperCase()}</Button>)}</PageHeader>{error}
    <Remote resource={list} rows={2}>{(all) => <div className="filters" role="group" aria-label="Report options"><select aria-label="Report" value={key} onChange={(e) => { setKey(e.target.value); setText(""); }}>{all.map((r) => <option key={r.key} value={r.key}>{r.title}</option>)}</select>
      {info?.dated && <Period range={range} onChange={setRange} />}{info?.grouped && <select aria-label="Group by" value={group} onChange={(e) => setGroup(e.target.value)}><option value="day">By day</option><option value="week">By week</option><option value="month">By month</option></select>}<input type="search" aria-label="Search this report" placeholder="Search this report" value={text} onChange={(e) => setText(e.target.value)} /></div>}</Remote>
    {info && <Remote resource={report}>{(r) => { const pages = Math.max(1, Math.ceil(r.total / r.pageSize)); return <><h2>{r.title}</h2><p className="quiet">{r.subtitle}</p>
      {r.rows.length ? <div className="table-scroll" role="region" aria-label={r.title} tabIndex={0}><table><caption className="sr-only">{r.title}</caption><thead><tr>{r.columns.map((c) => <th key={c.key} scope="col" className={numeric(c) ? "numeric" : undefined}>{c.title}</th>)}</tr></thead><tbody>{r.rows.map((row, n) => <tr key={n}>{r.columns.map((c, i) => <td key={c.key} data-label={c.title} className={numeric(c) ? "numeric" : undefined}>{show(c, row[i])}</td>)}</tr>)}
        {r.totals && <tr className="totals">{r.columns.map((c, i) => <td key={c.key} data-label={c.title} className={numeric(c) ? "numeric" : undefined}>{i === 0 ? "Total" : r.totals![i] === null ? "" : show(c, r.totals![i])}</td>)}</tr>}</tbody></table></div> : <EmptyState icon="chart" title="No entries for this report" />}
      {pages > 1 && <div className="pager"><span>{plural(r.total, "row")}, page {page} of {pages}</span><Button disabled={page <= 1} onClick={() => setPosition({ at, page: page - 1 })}>Previous</Button><Button disabled={page >= pages} onClick={() => setPosition({ at, page: page + 1 })}>Next</Button></div>}</>; }}</Remote>}
  </>;
}
