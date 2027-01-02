import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, query } from "../../lib/api";
import { day, inr, month, plural, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, EmptyState, PageHeader, Remote, SelectField, Stat, Stats } from "../../ui";
import Chart, { Bars, compact } from "../../ui/Chart";
import { NotIncluded, useAccount } from "../account/state";

type Figure = { key: string; name: string; kind: "money" | "percent" | "rating" | "days"; value: number | null; before: number | null; meaning: string; estimate: boolean };
type Month = { month: string; occupancy: number | null; revenue: number; collected: number; expenses: number; profit: number; maintenance: number; perAvailable: number | null };
type Property = { id: number; name: string; beds: number; occupancy: number | null; revenue: number; collected: number; expenses: number; profit: number; margin: number | null; perAvailable: number | null; perOccupied: number | null };
type Data = {
  from: string; to: string; compared: { from: string; to: string } | null; asOf: string; figures: Figure[]; deposits: number; outstanding: number; months: Month[]; properties: Property[];
  ageing: { name: string; amount: number }[]; upcoming: { period: string; billed: number; coming: number; total: number }[]; vacancies: { days: number; confirmed: number; expected: number; free: number; occupancy: number | null }[];
};
type Table = { columns: { key: string; title: string; kind?: string | null }[]; rows: (string | number | null)[][] };
const ago = (months: number) => { const [y, m] = today().split("-").map(Number); return new Date(Date.UTC(y, m - 1 - months, 1)).toISOString().slice(0, 10); };
const before = (value: string) => new Date(Date.parse(value) - 86_400_000).toISOString().slice(0, 10);
const RANGES: [string, () => [string, string]][] = [["This month", () => [ago(0), today()]], ["Last month", () => [ago(1), before(ago(0))]], ["6 months", () => [ago(5), today()]], ["12 months", () => [ago(11), today()]]];
const rupees = (n: number) => `₹${compact(n)}`, percent = (n: number | null) => (n === null ? "—" : `${n}%`);
const show = (f: Figure, value: number) => (f.kind === "money" ? inr(value) : f.kind === "percent" ? `${value}%` : f.kind === "days" ? plural(Math.round(value), "day") : `${value} of 5`);
// What the change was, in words. Whether it is good depends on the figure, so it is not coloured.
const change = (f: Figure) => f.value === null || f.before === null ? undefined : f.value === f.before ? "no change" : `${f.value > f.before ? "up" : "down"} from ${show(f, f.before)}`;
// The detail tables that are opened one at a time.
const MORE = [["staff", "Staff productivity"], ["stock", "Inventory use"], ["food", "Food cost"], ["maintenance", "Maintenance cost"], ["satisfaction", "Resident satisfaction"]] as const;

export default function AnalyticsPage() {
  const { state } = useAccount();
  if (state && !state.features.includes("advanced-reports")) return <><PageHeader title="Analytics" sub="Profit, occupancy and forecasts for each property." /><NotIncluded name="Business analytics">It compares your properties, shows trends and estimates coming rent and vacancies. Your financial and operations reports stay available as before.</NotIncluded></>;
  return <Analytics />;
}

function Analytics() {
  const { propertyId, revision, owner, go } = useWorkspace();
  const [range, setRange] = useState(() => { const [from, to] = RANGES[2][1](); return { from, to }; });
  const [compare, setCompare] = useState("previous"), [failed, setFailed] = useState("");
  const valid = !!range.from && !!range.to && range.from <= range.to, criteria = { ...range, compare, propertyId };
  const data = useResource<Data>(valid ? "analytics" + query(criteria) : null);
  useReloadOn(revision, data.reload);
  const save = (section: string, format: string) => { setFailed(""); download(`analytics/${section}` + query({ ...criteria, format }), `NestStay-${section}.${format}`).catch((e) => setFailed(e.message)); };
  return <>
    <PageHeader title="Analytics" sub="Worked out from your own records. Cash collected, revenue earned, unpaid rent and deposits are always shown apart."><Button disabled={!data.data} onClick={() => save("summary", "xlsx")}>Summary, Excel</Button><Button disabled={!data.data} onClick={() => save("summary", "pdf")}>Summary, PDF</Button>{owner && <Button onClick={() => go("Automations")}>Email it monthly</Button>}</PageHeader>
    <div className="filters" role="group" aria-label="Period and comparison">{RANGES.map(([name, dates]) => { const [from, to] = dates(); return <button type="button" className="chip" key={name} aria-pressed={from === range.from && to === range.to} onClick={() => setRange({ from, to })}>{name}</button>; })}
      <span className="range"><label htmlFor="an-from">From</label><input id="an-from" type="date" value={range.from} max={range.to} onChange={(e) => setRange({ ...range, from: e.target.value })} /><label htmlFor="an-to">To</label><input id="an-to" type="date" value={range.to} min={range.from} onChange={(e) => setRange({ ...range, to: e.target.value })} /></span>
      <select aria-label="Compare with" value={compare} onChange={(e) => setCompare(e.target.value)}><option value="previous">Compare with the period before</option><option value="year">Compare with a year earlier</option><option value="none">No comparison</option></select></div>
    {failed && <Alert>{failed}</Alert>}{!valid && <Alert>Choose a start date that is not after the end date.</Alert>}
    {valid && <Remote resource={data} rows={8}>{(d) => { const rows = d.months.map((m) => ({ ...m, label: month(m.month) })), files = (section: string) => <span className="tools"><Button variant="link" aria-label={`Download ${section}, Excel`} onClick={() => save(section, "xlsx")}>Excel</Button><Button variant="link" aria-label={`Download ${section}, PDF`} onClick={() => save(section, "pdf")}>PDF</Button></span>; return <>
      <p className="quiet">{`${day(d.from)} to ${day(d.to)}${d.compared ? `, compared with ${day(d.compared.from)} to ${day(d.compared.to)}` : ""}.`}</p>
      <Stats label="Main figures">{d.figures.map((f) => <Stat key={f.key} label={f.estimate ? `${f.name} (estimate)` : f.name} value={f.value === null ? "No data" : show(f, f.value)} note={change(f)} />)}</Stats>
      <Stats label="As of today"><Stat label="Unpaid rent and charges" value={inr(d.outstanding)} note="billed, not yet collected" /><Stat label="Deposits held" value={inr(d.deposits)} note="owed back to residents, not income" /></Stats>
      <div className="grid two">
        <Card title="Revenue earned and expenses" action={files("months")}><Chart label="Revenue earned and expenses each month" rows={rows} series={[{ key: "revenue", name: "Revenue earned" }, { key: "expenses", name: "Expenses" }]} kind="column" format={inr} axis={rupees} /></Card>
        <Card title="Bed utilization"><Chart label="Share of bed-days occupied each month" rows={rows} series={[{ key: "occupancy", name: "Occupied" }]} format={(n) => `${n}%`} axis={(n) => `${n}%`} empty="No stays in this period" /></Card>
        <Card title="Cash collected"><Chart label="Cash collected each month" rows={rows} series={[{ key: "collected", name: "Collected" }]} kind="column" format={inr} axis={rupees} /></Card>
        <Card title="Maintenance cost"><Chart label="Maintenance cost each month" rows={rows} series={[{ key: "maintenance", name: "Maintenance" }]} kind="column" format={inr} axis={rupees} empty="No maintenance cost recorded" /></Card>
        <Card title="Unpaid rent by age" action={files("ageing")}><Bars label="Unpaid rent by age" format={inr} rows={d.ageing.map((a) => ({ name: a.name, value: a.amount }))} empty="Nothing is unpaid" /></Card>
        <Card title="Revenue per available bed"><Chart label="Revenue earned for each available bed, by month" rows={rows} series={[{ key: "perAvailable", name: "Per available bed" }]} format={inr} axis={rupees} /></Card>
      </div>
      <Card title="Compare properties" action={files("properties")}>{d.properties.length ? <div className="table-scroll" role="region" aria-label="Compare properties" tabIndex={0}><table><thead><tr><th scope="col">Property</th>{["Beds", "Utilization", "Revenue", "Collected", "Expenses", "Profit", "Margin", "Per available bed", "Per occupied bed"].map((h) => <th scope="col" className="numeric" key={h}>{h}</th>)}</tr></thead>
        <tbody>{d.properties.map((p) => <tr key={p.id}><td data-label="Property">{p.name}</td>{([["Beds", p.beds], ["Utilization", percent(p.occupancy)], ["Revenue", inr(p.revenue)], ["Collected", inr(p.collected)], ["Expenses", inr(p.expenses)], ["Profit", inr(p.profit)], ["Margin", percent(p.margin)], ["Per available bed", p.perAvailable === null ? "—" : inr(p.perAvailable)], ["Per occupied bed", p.perOccupied === null ? "—" : inr(p.perOccupied)]] as const).map(([label, value]) => <td key={label} data-label={label} className="numeric">{value}</td>)}</tr>)}</tbody></table></div> : <EmptyState icon="building" title="Add a property to compare" />}</Card>
      <div className="grid two">
        <Card title="Coming rent" action={<Badge tone="warn">Estimate</Badge>}><p className="quiet">Already billed, plus the rent of people who are staying and have not given notice.</p><div className="table-scroll" role="region" aria-label="Coming rent" tabIndex={0}><table><thead><tr><th scope="col">Period</th><th scope="col" className="numeric">Billed</th><th scope="col" className="numeric">Still to bill</th><th scope="col" className="numeric">Expected</th></tr></thead><tbody>{d.upcoming.map((u) => <tr key={u.period}><td data-label="Period">{u.period}</td><td data-label="Billed" className="numeric">{inr(u.billed)}</td><td data-label="Still to bill" className="numeric">{inr(u.coming)}</td><td data-label="Expected" className="numeric">{inr(u.total)}</td></tr>)}</tbody></table></div>{files("upcoming")}</Card>
        <Card title="Coming vacancies" action={<Badge tone="warn">Estimate</Badge>}><p className="quiet">Confirmed move-outs are certain. Expected ones come from notices and ending stays.</p><div className="table-scroll" role="region" aria-label="Coming vacancies" tabIndex={0}><table><thead><tr><th scope="col">Within</th><th scope="col" className="numeric">Confirmed</th><th scope="col" className="numeric">Expected</th><th scope="col" className="numeric">Free beds</th><th scope="col" className="numeric">Utilization</th></tr></thead><tbody>{d.vacancies.map((v) => <tr key={v.days}><td data-label="Within">{v.days} days</td><td data-label="Confirmed" className="numeric">{v.confirmed}</td><td data-label="Expected" className="numeric">{v.expected}</td><td data-label="Free beds" className="numeric">{v.free}</td><td data-label="Utilization" className="numeric">{percent(v.occupancy)}</td></tr>)}</tbody></table></div>{files("vacancies")}</Card>
      </div>
      <More criteria={criteria} files={files} />
      <details className="card"><summary>How these figures are worked out</summary><dl className="definitions">{d.figures.map((f) => <div key={f.key}><dt>{f.name}</dt><dd>{f.meaning}</dd></div>)}</dl></details>
    </>; }}</Remote>}
  </>;
}

function More({ criteria, files }: { criteria: Record<string, string | number | undefined>; files: (section: string) => React.ReactNode }) {
  const [section, setSection] = useState<string>("staff");
  const table = useResource<Table>(`analytics/${section}` + query(criteria));
  const number = (kind?: string | null) => ["money", "number", "percent", "days", "rate"].includes(kind ?? "");
  const write = (kind: string | null | undefined, v: string | number | null) => v === null || v === "" ? "—" : kind === "money" || kind === "rate" ? inr(v) : kind === "percent" ? `${v}%` : kind === "date" ? day(String(v)) : typeof v === "number" ? v.toLocaleString("en-IN", { maximumFractionDigits: 2 }) : v;
  return <Card title="Look closer" action={files(section)}><SelectField label="Show" value={section} onChange={(e) => setSection(e.target.value)} options={MORE.map(([value, label]) => ({ value, label }))} />
    <Remote resource={table} rows={3}>{(t) => t.rows.length ? <div className="table-scroll" role="region" aria-label={MORE.find(([k]) => k === section)![1]} tabIndex={0}><table><thead><tr>{t.columns.map((c) => <th scope="col" key={c.key} className={number(c.kind) ? "numeric" : undefined}>{c.title}</th>)}</tr></thead><tbody>{t.rows.map((r, i) => <tr key={i}>{t.columns.map((c, n) => <td key={c.key} data-label={c.title} className={number(c.kind) ? "numeric" : undefined}>{write(c.kind, r[n])}</td>)}</tr>)}</tbody></table></div> : <EmptyState icon="chart" title="Nothing recorded in this period" />}</Remote></Card>;
}
