import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, query } from "../../lib/api";
import { inr, month, plural, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Button, Card, EmptyState, PageHeader, Remote, Stat, Stats } from "../../ui";
import Chart, { Bars, compact } from "../../ui/Chart";

export const size = (bytes: number) => bytes >= 1024 ** 3 ? `${(bytes / 1024 ** 3).toFixed(1)} GB` : bytes >= 1024 ** 2 ? `${(bytes / 1024 ** 2).toFixed(1)} MB` : `${Math.ceil(bytes / 1024)} KB`;
const count = (n: number) => n.toLocaleString("en-IN");
const percent = (value: number | null) => (value === null ? "No data" : `${value}%`);
const ago = (months: number) => { const [y, m] = today().split("-").map(Number); return new Date(Date.UTC(y, m - 1 - months, 1)).toISOString().slice(0, 10); };

type Totals = {
  businesses: number; active: number; pending: number; suspended: number; archived: number; trials: number; paying: number; pastDue: number; expired: number; founding: number; mrr: number; arr: number; collectedThisMonth: number; properties: number; beds: number; residents: number;
  activeUsers: number; storageBytes: number; newThisWeek: number; trialsEnding: number; openInvoices: number; paymentProblems: number; tickets: { open: number; overdue: number; unassigned: number }; failedAutomations: number; leads: number;
};
export function DashboardPage() {
  const { go, user } = useWorkspace();
  const totals = useResource<Totals>("super-admin/dashboard");
  const may = (permission: string) => user.role === "SuperAdmin" || !!user.permissions?.includes(permission);
  return <>
    <PageHeader title="Platform overview" sub="Every business on NestStay, in totals. Residents and records stay private to each business." />
    <Remote resource={totals} rows={6}>{(t) => {
      const waiting = ([[t.pending, "business to approve", "businesses to approve", "Businesses", "businesses", "Pending"], [t.trialsEnding, "trial ends this week", "trials end this week", "Businesses", "businesses", "Trialing"], [t.pastDue, "customer has a payment due", "customers have a payment due", "Subscription billing", "billing", "Open"], [t.paymentProblems, "payment to check", "payments to check", "Subscription billing", "billing", "Payments"],
        [t.tickets.overdue, "ticket is late", "tickets are late", "Tickets", "support", "Overdue"], [t.tickets.unassigned, "ticket has nobody assigned", "tickets have nobody assigned", "Tickets", "support", "Open"], [t.failedAutomations, "automation failed", "automations failed", "System health", "health", ""], [t.leads, "new enquiry", "new enquiries", "Enquiries", "marketing", "New"]] as const).filter(([n, , , , permission]) => n > 0 && may(permission));
      return <>
        <Stats label="Subscriptions"><Stat label="Monthly recurring revenue" value={inr(t.mrr)} note={`${inr(t.arr)} a year`} /><Stat label="Collected this month" value={inr(t.collectedThisMonth)} note={t.openInvoices ? `${inr(t.openInvoices)} invoiced and not paid` : "no open invoices"} /><Stat label="Paying customers" value={count(t.paying)} note={`${count(t.pastDue)} with a payment due`} /><Stat label="On trial" value={count(t.trials)} note={`${count(t.trialsEnding)} ending within a week`} /></Stats>
        <div className="grid two">
          <Card title="Needs attention">{waiting.length ? <ul className="queue">{waiting.map(([n, one, many, page, , status]) => <li key={one}><span>{plural(n, one, many)}</span><Button aria-label={`Open ${plural(n, one, many)}`} onClick={() => go(page, { status })}>Open</Button></li>)}</ul> : <EmptyState icon="check" title="Nothing is waiting" />}</Card>
          <Card title="Accounts"><Bars label="Businesses by state" format={count} rows={[{ name: "Paying", value: t.paying }, { name: "On trial", value: t.trials }, { name: "Founding customers", value: t.founding }, { name: "Ended or cancelled", value: t.expired }, { name: "Waiting for approval", value: t.pending }, { name: "Suspended", value: t.suspended }, { name: "Archived", value: t.archived }]} /></Card>
        </div>
        <Stats label="What the platform looks after"><Stat label="Businesses" value={count(t.businesses)} note={`${count(t.newThisWeek)} new this week`} /><Stat label="Properties" value={count(t.properties)} /><Stat label="Beds" value={count(t.beds)} /><Stat label="Active residents" value={count(t.residents)} /><Stat label="People signed in recently" value={count(t.activeUsers)} /><Stat label="Files stored" value={size(t.storageBytes)} /></Stats>
      </>;
    }}</Remote>
  </>;
}

type Month = { month: string; mrr: number; paying: number; registrations: number; collected: number; lostCustomers: number; lostMrr: number; failedPayments: number; tickets: number };
type Analytics = {
  from: string; to: string; businesses: number; paying: number; trials: number; mrr: number; arr: number; openingMrr: number; growth: number | null; collected: number; refunded: number; registrations: number; trialsStarted: number; trialsPaid: number; conversion: number | null; lostCustomers: number; customerChurn: number | null; lostMrr: number; revenueChurn: number | null; failedPayments: number;
  months: Month[]; usage: { month: string; storageBytes: number; notifications: number; automationRuns: number; reports: number; apiCalls: number }[]; plans: { name: string; customers: number; mrr: number }[]; features: { name: string; customers: number; share: number | null }[];
  support: { opened: number; resolved: number; averageHours: number | null; rating: number | null; categories: { name: string; count: number }[] }; definitions: { key: string; name: string; meaning: string }[];
};
const RANGES: [string, () => [string, string]][] = [["3 months", () => [ago(2), today()]], ["6 months", () => [ago(5), today()]], ["12 months", () => [ago(11), today()]]];
const rupees = (n: number) => `₹${compact(n)}`;

export function PlatformAnalyticsPage() {
  const [range, setRange] = useState(() => { const [from, to] = RANGES[1][1](); return { from, to }; });
  const [failed, setFailed] = useState("");
  const valid = range.from && range.to && range.from <= range.to;
  const data = useResource<Analytics>(valid ? "super-admin/analytics" + query(range) : null);
  const save = (format: string) => { setFailed(""); download("super-admin/analytics/revenue" + query({ ...range, format }), `NestStay-subscription-revenue.${format}`).catch((e) => setFailed(e.message)); };
  return <>
    <PageHeader title="Platform analytics" sub="Recurring revenue, growth and use. The rent that residents pay to their property is never part of these figures."><Button onClick={() => save("xlsx")}>Revenue, Excel</Button><Button onClick={() => save("pdf")}>Revenue, PDF</Button></PageHeader>
    <div className="filters" role="group" aria-label="Period">{RANGES.map(([name, dates]) => { const [from, to] = dates(); return <button type="button" className="chip" key={name} aria-pressed={from === range.from && to === range.to} onClick={() => setRange({ from, to })}>{name}</button>; })}
      <span className="range"><label htmlFor="pa-from">From</label><input id="pa-from" type="date" value={range.from} max={range.to} onChange={(e) => setRange({ ...range, from: e.target.value })} /><label htmlFor="pa-to">To</label><input id="pa-to" type="date" value={range.to} min={range.from} onChange={(e) => setRange({ ...range, to: e.target.value })} /></span></div>
    {failed && <Alert>{failed}</Alert>}{!valid && <Alert>Choose a start date that is not after the end date.</Alert>}
    {valid && <Remote resource={data} rows={8}>{(a) => { const rows = a.months.map((m) => ({ ...m, label: month(m.month) })), use = a.usage.map((u) => ({ ...u, label: month(u.month) })); return <>
      <Stats label="Recurring revenue"><Stat label="Monthly recurring revenue" value={inr(a.mrr)} note={`from ${inr(a.openingMrr)} at the start`} /><Stat label="Annual recurring revenue" value={inr(a.arr)} /><Stat label="Growth" value={percent(a.growth)} note="in this period" /><Stat label="Collected" value={inr(a.collected)} note={a.refunded ? `after ${inr(a.refunded)} refunded` : "no refunds"} /></Stats>
      <Stats label="Customers"><Stat label="Paying customers" value={count(a.paying)} /><Stat label="New registrations" value={count(a.registrations)} /><Stat label="Trial to paid" value={percent(a.conversion)} note={`${a.trialsPaid} of ${plural(a.trialsStarted, "trial")}`} /><Stat label="Customer churn" value={percent(a.customerChurn)} note={plural(a.lostCustomers, "customer") + " lost"} /><Stat label="Revenue churn" value={percent(a.revenueChurn)} note={`${inr(a.lostMrr)} a month`} /></Stats>
      <div className="grid two">
        <Card title="Monthly recurring revenue"><Chart label="Monthly recurring revenue at the end of each month" rows={rows} series={[{ key: "mrr", name: "Recurring revenue" }]} format={inr} axis={rupees} empty="No recurring revenue yet" /></Card>
        <Card title="Collected each month"><Chart label="Subscription payments collected each month, less refunds" rows={rows} series={[{ key: "collected", name: "Collected" }]} kind="column" format={inr} axis={rupees} empty="Nothing collected in this period" /></Card>
        <Card title="New and lost customers"><Chart label="New registrations and lost customers each month" rows={rows} series={[{ key: "registrations", name: "Registered" }, { key: "lostCustomers", name: "Lost" }]} kind="column" empty="Nobody joined or left" /></Card>
        <Card title="Customers on each plan"><Bars label="Customers on each plan" format={(n) => plural(n, "customer")} rows={a.plans.map((p) => ({ name: p.name, value: p.customers, note: `${inr(p.mrr)} a month` }))} empty="No running plans" /></Card>
        <Card title="Parts of NestStay in use"><Bars label="Share of running customers using each part" full={100} format={(n) => `${n}%`} rows={a.features.map((f) => ({ name: f.name, value: f.share ?? 0, note: plural(f.customers, "customer") }))} /></Card>
        <Card title="Support"><Stats label="Support in this period"><Stat label="Opened" value={count(a.support.opened)} /><Stat label="Solved" value={count(a.support.resolved)} note={a.support.averageHours === null ? undefined : `in ${a.support.averageHours === 0 ? "under an hour" : plural(a.support.averageHours, "hour")} on average`} /><Stat label="Rating" value={a.support.rating === null ? "None yet" : `${a.support.rating} of 5`} /></Stats><Bars label="Tickets by category" format={count} rows={a.support.categories.map((c) => ({ name: c.name, value: c.count }))} empty="No tickets in this period" /></Card>
        <Card title="Messages sent"><Chart label="Messages sent for customers each month" rows={use} series={[{ key: "notifications", name: "Messages" }]} kind="column" empty="No messages recorded yet" /></Card>
        <Card title="Files stored"><Chart label="Storage used at the end of each month" rows={use} series={[{ key: "storageBytes", name: "Storage" }]} format={size} axis={size} empty="No files recorded yet" /></Card>
      </div>
      <p className="quiet">{plural(a.failedPayments, "payment")} failed in this period.</p>
      <details className="card"><summary>How these figures are worked out</summary><dl className="definitions">{a.definitions.map((d) => <div key={d.key}><dt>{d.name}</dt><dd>{d.meaning}</dd></div>)}</dl></details>
    </>; }}</Remote>}
  </>;
}
