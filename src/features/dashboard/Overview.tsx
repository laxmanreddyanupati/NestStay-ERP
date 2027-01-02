import { useState, type ReactNode } from "react";
import { Alerts, type ActionAlert } from "../../app/Shell";
import { useWorkspace } from "../../app/workspace";
import { query } from "../../lib/api";
import { day, inr, month, plural, today } from "../../lib/format";
import { useRefreshOnReturn, useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, EmptyState, PageHeader, Remote, Stat, Stats } from "../../ui";

type Named = { name: string; amount: number };
type Data = {
  occupancy: { id: number; name: string; beds: number; occupied: number; reserved: number; blocked: number; available: number; percent: number }[];
  totals: { beds: number; occupied: number; reserved: number; blocked: number; available: number; residents: number };
  finance: { income: number; expenses: number; net: number; outstanding: number; unpaid: number; overdue: number; billed: number; collectionRate: number | null; byMethod: Named[]; byCategory: Named[] };
  dues: { id: number; resident: string; month: string; dueDate: string; balance: number }[];
  checkIns: Group<{ id: number; name: string; date: string }>; checkOuts: Group<{ id: number; name: string; date: string }>; enquiries: Group<{ id: number; name: string; status: string; date: string | null }>;
  maintenance: Group<{ id: number; subject: string; priority: string; status: string }> & { resolved: number; averageHours: number | null; withinTarget: number | null }; agreements: Group<{ id: number; resident: string; expiresOn: string }>;
  alerts: ActionAlert[]; trend: Month[];
};
type Group<T> = { count: number; items: T[] };
type Month = { month: string; income: number; expenses: number; residents: number };
type Bars = { month: string; income: number; expenses: number; last: ReactNode };

const addDays = (n: number) => { const d = new Date(today() + "T12:00:00Z"); d.setUTCDate(d.getUTCDate() + n); return d.toISOString().slice(0, 10); };
const monthStart = (back = 0) => { const [y, m] = today().split("-").map(Number); return new Date(Date.UTC(y, m - 1 - back, 1)).toISOString().slice(0, 10); };
const presets: [string, () => [string, string]][] = [["This month", () => [monthStart(), today()]], ["Last month", () => [monthStart(1), new Date(Date.parse(monthStart()) - 86400000).toISOString().slice(0, 10)]], ["Last 90 days", () => [addDays(-89), today()]]];

export default function Overview() {
  const { user, propertyId, go, revision } = useWorkspace();
  const [range, setRange] = useState({ from: monthStart(), to: today() });
  const valid = !!range.from && !!range.to && range.from <= range.to;
  const center = useResource<Data>(valid ? "dashboard/action-center" + query({ ...range, propertyId }) : null);
  useReloadOn(revision, center.reload);
  useRefreshOnReturn(center.reload);
  return (
    <>
      <PageHeader title={`${user.role} overview`} sub={new Date().toLocaleDateString("en-IN", { dateStyle: "full", timeZone: "Asia/Kolkata" })}>
        <Button variant="primary" icon="plus" onClick={() => go("Residents", { add: true })}>Add resident</Button>
        <Button onClick={() => go("Payments", { status: "Due" })}>Collect rent</Button>
        <Button onClick={() => go("Bookings", { add: true })}>New booking</Button>
        <Button onClick={() => go("Maintenance", { add: true })}>Log maintenance</Button>
        <Button onClick={() => go("Expenses", { add: true })}>Add expense</Button>
      </PageHeader>
      <div className="filters" role="group" aria-label="Reporting period">
        <span className="range"><label htmlFor="from">From</label><input id="from" type="date" value={range.from} max={range.to} onChange={(e) => setRange({ ...range, from: e.target.value })} /><label htmlFor="to">To</label><input id="to" type="date" value={range.to} min={range.from} onChange={(e) => setRange({ ...range, to: e.target.value })} /></span>
        {presets.map(([name, dates]) => { const [from, to] = dates(); return <button type="button" className="chip" key={name} aria-pressed={from === range.from && to === range.to} onClick={() => setRange({ from, to })}>{name}</button>; })}
        <small>Sets income, expenses and resolved work. Everything else is as of now.</small>
      </div>
      {!valid ? <Alert>Choose a start date on or before the end date.</Alert> : <Remote resource={center} rows={8}>{(d) => <Figures d={d} />}</Remote>}
    </>
  );
}

function Figures({ d }: { d: Data }) {
  const { go } = useWorkspace();
  const { totals: t, finance: f, maintenance: m } = d;
  return (
    <>
      <Stats label="Key figures">
        <Stat label="Occupancy rate" value={(t.beds ? Math.round((t.occupied / t.beds) * 1000) / 10 : 0) + "%"} note={`${t.occupied} of ${plural(t.beds, "bed")} occupied`} />
        <Stat label="Available beds" value={t.available} note={`${t.reserved} reserved, ${t.blocked} blocked`} />
        <Stat label="Residents" value={t.residents} note="active stays" />
        <Stat label="Income" value={inr(f.income)} note={f.collectionRate === null ? "no rent fell due" : `${f.collectionRate}% of rent due collected`} />
        <Stat label="Expenses" value={inr(f.expenses)} note={`net ${inr(f.net)}`} />
        <Stat label="Outstanding dues" value={inr(f.outstanding)} note={`${f.unpaid} unpaid, ${f.overdue} overdue`} tone={f.overdue ? "warn" : undefined} />
      </Stats>
      <Card title="Smart Action Center"><Alerts alerts={d.alerts} go={go} /></Card>
      <div className="grid two">
        <Card title="Occupancy by property">
          {d.occupancy.length ? <ul className="bars">{d.occupancy.map((p) => (
            <li key={p.id}><div><strong>{p.name}</strong><span>{p.percent}%</span></div><progress value={p.occupied} max={p.beds || 1} aria-label={`${p.name}: ${p.occupied} of ${p.beds} beds occupied`} />
              <small>{p.occupied} occupied · {p.available} available · {p.reserved} reserved{p.blocked ? ` · ${p.blocked} blocked` : ""}</small></li>
          ))}</ul> : <EmptyState icon="building" title="No properties yet"><Button onClick={() => go("Properties", { add: true })}>Add a property</Button></EmptyState>}
        </Card>
        <Card title="Income and expenses, six months"><Trend rows={d.trend.map((t) => ({ ...t, last: t.residents }))} lastLabel="Residents at month end" /></Card>
      </div>
      <div className="grid three">
        <Queue title="Upcoming check-ins" group={d.checkIns} more={["Bookings", "Confirmed"]} empty="No confirmed arrivals in 14 days" row={(x) => [x.name, day(x.date)]} />
        <Queue title="Upcoming check-outs" group={d.checkOuts} more={["Residents", "Active"]} empty="No departures in 14 days" row={(x) => [x.name, day(x.date)]} />
        <Queue title="Pending enquiries" group={d.enquiries} more={["Bookings", null]} empty="No open enquiries" row={(x) => [x.name, x.status]} />
        <Queue title="Maintenance requests" group={m} more={["Maintenance", "Unresolved"]} empty="No open requests" row={(x) => [x.subject, `${x.priority || "Medium"} · ${x.status}`]} />
        <Queue title="Expiring agreements" group={d.agreements} more={["Residents", null]} empty="None expire within 30 days" row={(x) => [x.resident, `${x.expiresOn < today() ? "Expired" : "Expires"} ${day(x.expiresOn)}`]} />
        <Queue title="Oldest unpaid rent" group={{ count: f.unpaid, items: d.dues }} more={["Dues follow-up", null]} empty="No outstanding dues" row={(x) => [x.resident, `${inr(x.balance)} · due ${day(x.dueDate)}`]} />
      </div>
      <div className="grid three">
        <Card title="Income by method"><Split rows={f.byMethod} total={f.income} empty="No payments in this period" /></Card>
        <Card title="Expenses by category"><Split rows={f.byCategory} total={f.expenses} empty="No expenses in this period" /></Card>
        <Card title="Maintenance performance">
          {m.resolved ? <ul className="queue"><li><span>Requests resolved</span><strong>{m.resolved}</strong></li><li><span>Average time to resolve</span><strong>{m.averageHours! < 48 ? `${m.averageHours} hours` : `${Math.round(m.averageHours! / 24)} days`}</strong></li><li><span>Resolved within target</span><strong>{m.withinTarget}%</strong></li></ul> : <EmptyState icon="wrench" title="Nothing resolved in this period" />}
        </Card>
      </div>
    </>
  );
}

function Queue<T extends { id: number }>({ title, group, more, empty, row }: { title: string; group: Group<T>; more: [string, string | null]; empty: string; row: (item: T) => [ReactNode, ReactNode] }) {
  const { go } = useWorkspace();
  return (
    <Card title={title} action={<Badge tone={group.count ? "warn" : "neutral"}>{String(group.count)}</Badge>}>
      {group.items.length ? <><ul className="queue">{group.items.map((x) => { const [a, b] = row(x); return <li key={x.id}><span>{a}</span><small>{b}</small></li>; })}</ul>
        <Button variant="link" onClick={() => go(more[0], { status: more[1] })}>{group.count > group.items.length ? `See all ${group.count}` : `Open ${more[0].toLowerCase()}`}</Button></> : <EmptyState icon="check" title={empty} />}
    </Card>
  );
}

export function Split({ rows, total, empty }: { rows: Named[]; total: number; empty: string }) {
  if (!rows.length) return <EmptyState icon="chart" title={empty} />;
  return <ul className="bars">{rows.map((r) => <li key={r.name}><div><span>{r.name}</span><strong>{inr(r.amount)}</strong></div><progress value={r.amount} max={total || 1} aria-label={`${r.name}: ${inr(r.amount)}`} /></li>)}</ul>;
}

export function Trend({ rows, first = "Income", second = "Expenses", lastLabel }: { rows: Bars[]; first?: string; second?: string; lastLabel: string }) {
  const [at, setAt] = useState<number>();
  const peak = Math.max(...rows.flatMap((r) => [r.income, r.expenses]), 0);
  if (!peak) return <EmptyState icon="chart" title="No money recorded in these six months" />;
  const height = (v: number) => (v ? Math.max(2, (v / peak) * 100) : 0) + "%";
  const say = (r: Bars) => `${month(r.month)}: ${first.toLowerCase()} ${inr(r.income)}, ${second.toLowerCase()} ${inr(r.expenses)}`;
  return (
    <figure className="trend">
      <div className="legend"><span><i className="income" />{first}</span><span><i className="expense" />{second}</span></div>
      <p className="quiet" aria-live="polite">{at === undefined ? `Tallest bar: ${inr(peak)}` : say(rows[at])}</p>
      <div className="trend-plot">{rows.map((r, i) => (
        <button type="button" key={r.month} aria-label={say(r)} onMouseEnter={() => setAt(i)} onMouseLeave={() => setAt(undefined)} onFocus={() => setAt(i)} onBlur={() => setAt(undefined)}>
          <span><i className="income" style={{ height: height(r.income) }} /><i className="expense" style={{ height: height(r.expenses) }} /></span><small>{month(r.month).replace(/ \d+$/, "")}</small>
        </button>
      ))}</div>
      <details><summary>View as table</summary><div className="table-scroll" role="region" aria-label="Six month figures" tabIndex={0}><table><thead><tr><th scope="col">Month</th><th scope="col" className="numeric">{first}</th><th scope="col" className="numeric">{second}</th><th scope="col" className="numeric">{lastLabel}</th></tr></thead>
        <tbody>{rows.map((r) => <tr key={r.month}><td data-label="Month">{month(r.month)}</td><td data-label={first} className="numeric">{inr(r.income)}</td><td data-label={second} className="numeric">{inr(r.expenses)}</td><td data-label={lastLabel} className="numeric">{r.last}</td></tr>)}</tbody></table></div></details>
    </figure>
  );
}
