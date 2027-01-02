import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, query, send } from "../../lib/api";
import { day, moment, plural } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";

type Targets = { emergency: number; high: number; medium: number; low: number };
type Automation = { key: string; name: string; description: string; cadence: string; enabled: boolean; always: boolean; dueDay: number; runHour: number; runMinute: number; timeZone: string; leadDays: number | null; channels: string[]; channelOptions: string[]; recipients: string; recipientOptions: string[]; email: boolean; canEmail: boolean; nextAt: string | null; targets: Targets | null };
type Overview = { automations: Automation[]; completedToday: number; handledToday: number; minutesSaved: number; failed: number; upcoming: { name: string; nextAt: string }[] };

const GROUPS: [string, RegExp][] = [
  ["Money", /invoice|payment|receipt|fee|refund|collection|finance|expense|electricity|settlement/],
  ["Residents and bookings", /booking|check-in|checkout|onboarding|document|vacan|waitlist|agreement|registration|transfer|notice-|moves|reservation|visitor/],
  ["Maintenance and staff", /maintenance|service|housekeeping|complaint|task|warranty|amc/],
  ["Kitchen, stock and laundry", /meal|kitchen|stock|laundry|purchase/],
];
const groupOf = (key: string) => GROUPS.find(([, match]) => match.test(key))?.[0] ?? "Summaries";
const CHANNELS: Record<string, string> = { InApp: "In the app", Push: "Browser notification" };
const AUDIENCES: Record<string, string> = { OwnersAndResidents: "Owners and residents" };
const choices = (values: string[], names: Record<string, string>) => values.map((value) => ({ value, label: names[value] ?? value }));
const clock = (a: Automation) => `${String(a.runHour).padStart(2, "0")}:${String(a.runMinute).padStart(2, "0")}`;
const rhythm = (a: Automation) => a.cadence === "Frequent" ? "Checks every 15 minutes" : `${a.cadence === "Daily" ? "Every day" : a.cadence === "Weekly" ? "Every Monday" : "On the 1st of each month"} at ${clock(a)}`;

export function AutomationsPage() {
  const { propertyId, properties, revision, changed, entry } = useWorkspace();
  const state = useResource<Overview>("automations" + query({ propertyId }));
  useReloadOn(revision, state.reload);
  const [tab, setTab] = useState<"Automations" | "History">(entry.status ? "History" : "Automations");
  const [find, setFind] = useState(""), [show, setShow] = useState("");
  const [edit, setEdit] = useState<Automation>();
  const toast = useToast();
  const names = new Map(state.data?.automations.map((a) => [a.key, a.name]));
  const run = async (a: Automation) => { await send("POST", `automations/${a.key}/run` + query({ propertyId })); toast(`${a.name} has run. Its result is in the history.`); changed(); };
  return <><PageHeader title="Autopilot" sub={`Routine work that NestStay does for ${propertyId ? properties.find((p) => p.id === propertyId)?.name : "the whole workspace"}. Choose a property above for its own settings.`} />
    <Remote resource={state}>{(d) => {
      const on = d.automations.filter((a) => a.enabled).length, next = d.upcoming[0];
      const shown = d.automations.filter((a) => (!show || (show === "On") === a.enabled) && (a.name + a.description).toLowerCase().includes(find.trim().toLowerCase()));
      return <>
        <Stats label="Autopilot activity">
          <Stat label="Turned on" value={`${on} of ${d.automations.length}`} />
          <Stat label="Done automatically today" value={d.completedToday} note={plural(d.handledToday, "item") + " handled"} />
          <Stat label="Next" value={next ? moment(next.nextAt) : "—"} note={next?.name} />
          <Stat label="Failed" value={d.failed} tone={d.failed ? "warn" : undefined} note={d.failed ? "See the history" : "Nothing to fix"} />
          <Stat label="Time saved today (estimate)" value={d.minutesSaved < 60 ? `${d.minutesSaved} min` : `${Math.floor(d.minutesSaved / 60)} h ${d.minutesSaved % 60} min`} note="A guess: a fixed time for each item" />
        </Stats>
        <Tabs label="Autopilot sections" options={["Automations", "History"]} value={tab} onChange={setTab} />
        {tab === "Automations" ? <>
          <div className="filters" role="group" aria-label="Filter automations"><input type="search" aria-label="Find an automation" placeholder="Find an automation" value={find} onChange={(e) => setFind(e.target.value)} />
            <select aria-label="Automation state" value={show} onChange={(e) => setShow(e.target.value)}><option value="">On and off</option><option>On</option><option>Off</option></select></div>
          {[...GROUPS.map(([g]) => g), "Summaries"].map((group) => { const items = shown.filter((a) => groupOf(a.key) === group); return !!items.length && <section key={group} className="autopilot" aria-label={group}><h2>{group}</h2><div className="grid two">{items.map((a) =>
            <Card key={a.key} title={a.name} level={3} action={<Badge tone={a.enabled ? "good" : "neutral"}>{a.always ? "Always on" : a.enabled ? "On" : "Off"}</Badge>}>
              <p>{a.description}</p>
              <p className="quiet">{rhythm(a)}{a.enabled && a.nextAt && ` · next ${moment(a.nextAt)}`}{a.enabled && !!a.channelOptions.length && ` · ${a.channels.map((c) => CHANNELS[c] ?? c).join(", ")} to ${(AUDIENCES[a.recipients] ?? a.recipients).toLowerCase()}`}</p>
              <div className="tools">{!a.always && <Button variant={a.enabled ? "secondary" : "primary"} aria-label={`${a.enabled ? "Settings" : "Turn on"}: ${a.name}`} onClick={() => setEdit(a)}>{a.enabled ? "Settings" : "Turn on"}</Button>}
                {a.enabled && <RunNow name={a.name} run={() => run(a)} />}</div>
            </Card>)}</div></section>; })}
          {!shown.length && <EmptyState icon="bolt" title="No automation matches" />}
        </> : <DataTable path="automations/runs" label="Execution history" params={{ propertyId }} revision={revision} search="Search executions" initial={{ status: entry.status ?? "Did something" }} icon="bolt" empty={{ title: "Nothing has run yet" }}
          filters={[{ key: "status", label: "Execution status", all: "Every run", options: ["Did something", { value: "Problem", label: "Needs attention" }, "Succeeded", "Failed", { value: "DeadLetter", label: "Stopped after retries" }, "Running", "Skipped"] }]}
          columns={[{ key: "key", label: "Automation", render: (r) => <div><strong>{names.get(String(r.key)) ?? String(r.key)}</strong><small className="under">{r.manual ? "Run by a person" : "Scheduled"}</small></div> }, { key: "periodKey", label: "For" }, { key: "status", label: "Status", render: (r) => <Badge tone={r.status === "DeadLetter" ? "danger" : undefined}>{r.status === "DeadLetter" ? "Stopped" : String(r.status)}</Badge> }, { key: "attempts", label: "Attempts", numeric: true }, { key: "summary", label: "Result" }, { key: "completedAt", label: "Finished", render: (r) => r.completedAt ? moment(r.completedAt) : r.nextAttemptAt ? `Tries again ${moment(r.nextAttemptAt)}` : "—" }]}
          actions={(r, reload) => ["Failed", "DeadLetter"].includes(String(r.status)) && <Button variant="link" aria-label={`Try ${names.get(String(r.key)) ?? r.key} again`} onClick={() => void send("POST", `automations/runs/${r.id}/retry`).then(() => { toast("It will run again within a few minutes"); reload(); changed(); }, (e: Error) => toast(e.message))}>Try again</Button>} />}
      </>;
    }}</Remote>
    {edit && <Settings item={edit} propertyId={propertyId} close={() => setEdit(undefined)} done={() => { setEdit(undefined); changed(); }} />}
  </>;
}

function RunNow({ name, run }: { name: string; run: () => Promise<unknown> }) {
  const [busy, setBusy] = useState(false), [error, setError] = useState("");
  return <><Button busy={busy} aria-label={`Run now: ${name}`} onClick={() => { setBusy(true); setError(""); run().catch((e: Error) => setError(e.message)).finally(() => setBusy(false)); }}>Run now</Button>{error && <Alert>{error}</Alert>}</>;
}

function Settings({ item: a, propertyId, close, done }: { item: Automation; propertyId?: number; close: () => void; done: () => void }) {
  const toast = useToast();
  const save = async (enabled: boolean, v?: Record<string, string>, f?: FormData) => {
    const [hour, minute] = (v?.time || clock(a)).split(":").map(Number);
    await send("PUT", `automations/${a.key}` + query({ propertyId }), {
      enabled, dueDay: Number(v?.dueDay || a.dueDay), runHour: hour, runMinute: minute, timeZone: v?.timeZone || a.timeZone, leadDays: v?.leadDays ? Number(v.leadDays) : a.leadDays,
      email: v ? !!v.email : a.email, channels: a.channelOptions.length ? (f ? f.getAll("channels") : a.channels) : null, recipients: a.recipientOptions.length ? v?.recipients || a.recipients : null,
      targets: a.targets && (v ? { emergency: Number(v.emergency), high: Number(v.high), medium: Number(v.medium), low: Number(v.low) } : a.targets),
    });
    toast(enabled ? (a.enabled ? "Settings saved" : `${a.name} is on`) : `${a.name} is off`); done();
  };
  return <Dialog title={a.name} eyebrow="Autopilot" onClose={close}>
    <p>{a.description}</p>
    <Form submit={a.enabled ? "Save settings" : "Turn on"} onCancel={close} onSubmit={(v, f) => save(true, v, f)} footer={a.enabled && <Button variant="danger" onClick={() => void save(false).catch((e: Error) => toast(e.message))}>Turn off</Button>}>
      {a.cadence !== "Frequent" && <TextField label="Time" name="time" type="time" defaultValue={clock(a)} />}
      <TextField label="Time zone" name="timeZone" defaultValue={a.timeZone} suggestions={["Asia/Kolkata", "Asia/Dubai", "Asia/Singapore", "Europe/London", "UTC"]} />
      {a.key === "rent-invoices" && <TextField label="Rent is due on day" name="dueDay" type="number" min={1} max={28} defaultValue={a.dueDay} />}
      {a.leadDays != null && <TextField label="Days ahead" name="leadDays" type="number" min={0} max={90} defaultValue={a.leadDays} />}
      {a.targets && (["emergency", "high", "medium", "low"] as const).map((p) => <TextField key={p} label={`${p[0].toUpperCase() + p.slice(1)} target in hours`} name={p} type="number" min={1} max={720} defaultValue={a.targets![p]} />)}
      {!!a.recipientOptions.length && <SelectField label="Send to" name="recipients" defaultValue={a.recipients} options={choices(a.recipientOptions, AUDIENCES)} />}
      {!!a.channelOptions.length && <fieldset className="checks wide"><legend>Send by</legend>{choices(a.channelOptions, CHANNELS).map((c) => <CheckField key={c.value} label={c.label} name="channels" value={c.value} defaultChecked={a.channels.includes(c.value)} />)}
        <p className="quiet">Each person also decides which messages they accept. A service that is not connected is skipped and listed under Communications.</p></fieldset>}
      {a.canEmail && !a.channelOptions.length && <div className="wide"><CheckField label="Email it too" name="email" defaultChecked={a.email} /></div>}
    </Form>
  </Dialog>;
}

const PERIODS = ["Daily", "Weekly", "Monthly"] as const;
type Summary = { from: string; to: string; rows: { label: string; value: string; page: string }[] };
export function SummaryPage() {
  const { propertyId, properties, go, revision } = useWorkspace();
  const [period, setPeriod] = useState<(typeof PERIODS)[number]>("Daily");
  const [error, setError] = useState("");
  const path = "reports/business-summary", params = { propertyId, period };
  const state = useResource<Summary>(path + query(params));
  useReloadOn(revision, state.reload);
  const save = (format: string) => { setError(""); download(path + query({ ...params, format }), `NestStay-${period.toLowerCase()}-summary.${format}`).catch((e) => setError(e.message)); };
  return <>
    <PageHeader title="Daily Summary" sub={`${propertyId ? properties.find((p) => p.id === propertyId)?.name : "All properties"} · money and movements for the period, beds and work as they are now`}><Button onClick={() => save("csv")}>Export CSV</Button><Button variant="primary" onClick={() => save("pdf")}>Download PDF</Button></PageHeader>
    <Tabs label="Summary period" options={PERIODS} value={period} onChange={setPeriod} />
    {error && <Alert>{error}</Alert>}
    <Remote resource={state}>{(s) => <Card title={s.from === s.to ? day(s.to) : `${day(s.from)} to ${day(s.to)}`}>
      <div className="table-scroll"><table><caption className="sr-only">Business summary</caption><thead><tr><th scope="col">Metric</th><th scope="col" className="numeric">Value</th><th scope="col"><span className="sr-only">Open</span></th></tr></thead>
        <tbody>{s.rows.map((r) => <tr key={r.label}><td data-label="Metric">{r.label}</td><td data-label="Value" className="numeric">{r.value.replaceAll("INR ", "₹")}</td><td><Button variant="link" aria-label={`Open ${r.label.toLowerCase()}`} onClick={() => go(r.page)}>Open</Button></td></tr>)}</tbody></table></div>
    </Card>}</Remote>
  </>;
}
