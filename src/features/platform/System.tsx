import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { moment, plural, roleName } from "../../lib/format";
import { useRefreshOnReturn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Details, Dialog, EmptyState, Form, Notice, PageHeader, Remote, Stat, Stats, TextAreaField, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";
import type { Item } from "../account/plans";

type Health = {
  checkedAt: string; state: string; rows: { key: string; name: string; state: string; detail: string; ms: number | null }[]; queue: { status: string; count: number }[]; runs: { status: string; count: number }[];
  failed: { id: number; business: string; key: string; periodKey: string; status: string; attempts: number; createdAt: string }[]; undelivered: { id: number; business: string; channel: string; status: string; reason: string; createdAt: string }[];
  requests: { total: number; errors: number; errorRate: number; slowest: { path: string; count: number; errors: number; averageMs: number; maxMs: number }[] }; errors: { at: string; failure: string; method: string; route: string; correlationId: string }[];
  version: string; environment: string; release: string; framework: string; memoryMb: number; migrations: string | null;
};
const STATE: Record<string, [string, "good" | "warn" | "danger" | "neutral"]> = { Good: ["Working", "good"], Slow: ["Slow", "warn"], Late: ["Late", "warn"], Down: ["Not working", "danger"], Off: ["Off", "neutral"], Unknown: ["Not known", "neutral"] };
export function HealthPage() {
  const health = useResource<Health>("super-admin/health"), toast = useToast();
  const [busy, setBusy] = useState(""), [result, setResult] = useState<{ ok: boolean; message: string }>();
  useRefreshOnReturn(health.reload);
  async function run(path: string, message?: string) {
    setBusy(path); setResult(undefined);
    try { const answer = await send<{ ok: boolean; message: string } | undefined>("POST", `super-admin/health/${path}`); if (answer) setResult(answer); else { toast(message!); health.reload(); } } catch (e) { setResult({ ok: false, message: (e as Error).message }); } finally { setBusy(""); }
  }
  return <><PageHeader title="System health" sub="Whether each part answers, and what failed. Keys, addresses and customers' content are never shown here."><Button onClick={health.reload}>Check again</Button><Button busy={busy === "test-email"} onClick={() => void run("test-email")}>Test email</Button></PageHeader>
    {result && (result.ok ? <Notice>{result.message}</Notice> : <Alert>{result.message}</Alert>)}
    <Remote resource={health} rows={8}>{(h) => <>
      {h.state === "Good" ? <Notice>{`Everything that is connected works. Checked ${moment(h.checkedAt)}.`}</Notice> : <Alert>{h.state === "Down" ? "A part of the system is not working." : "Something needs attention."}</Alert>}
      <Card title="Parts"><div className="table-scroll" role="region" aria-label="Parts of the system" tabIndex={0}><table><thead><tr><th scope="col">Part</th><th scope="col">State</th><th scope="col">Details</th><th scope="col" className="numeric">Answer time</th></tr></thead><tbody>{h.rows.map((r) => <tr key={r.key}><td data-label="Part">{r.name}</td><td data-label="State"><Badge tone={(STATE[r.state] ?? ["", "neutral"])[1]}>{STATE[r.state]?.[0] ?? r.state}</Badge></td><td data-label="Details">{r.detail}</td><td data-label="Answer time" className="numeric">{r.ms === null ? "—" : `${r.ms} ms`}</td></tr>)}</tbody></table></div></Card>
      <Stats label="Since the server started"><Stat label="Requests" value={h.requests.total.toLocaleString("en-IN")} /><Stat label="Errors" value={h.requests.errors.toLocaleString("en-IN")} note={`${h.requests.errorRate}% of requests`} tone={h.requests.errorRate > 1 ? "warn" : undefined} /><Stat label="Memory" value={`${h.memoryMb} MB`} /></Stats>
      <div className="grid two">
        <Card title="Automations that failed">{h.failed.length ? <ul className="queue">{h.failed.map((f) => <li key={f.id}><span>{f.key}<small className="under">{f.business}, {f.periodKey}, {plural(f.attempts, "try", "tries")}</small></span>{f.status === "DeadLetter" ? <Button busy={busy === `runs/${f.id}/retry`} aria-label={`Retry ${f.key} for ${f.business}`} onClick={() => void run(`runs/${f.id}/retry`, "It will run again with the next pass")}>Retry</Button> : <small>Tries again by itself</small>}</li>)}</ul> : <EmptyState icon="check" title="Nothing failed" />}</Card>
        <Card title="Messages not delivered">{h.undelivered.length ? <ul className="queue">{h.undelivered.map((d) => <li key={d.id}><span>{d.channel} for {d.business}<small className="under">{d.reason || d.status}, {moment(d.createdAt)}</small></span><Button busy={busy === `deliveries/${d.id}/retry`} aria-label={`Send again: message ${d.id}`} onClick={() => void run(`deliveries/${d.id}/retry`, "It will be sent with the next pass")}>Send again</Button></li>)}</ul> : <EmptyState icon="check" title="Every message was delivered" />}</Card>
        <Card title="Slowest requests">{h.requests.slowest.length ? <div className="table-scroll" role="region" aria-label="Slowest requests" tabIndex={0}><table><thead><tr><th scope="col">Request</th><th scope="col" className="numeric">Count</th><th scope="col" className="numeric">Average</th><th scope="col" className="numeric">Longest</th></tr></thead><tbody>{h.requests.slowest.map((e) => <tr key={e.path}><td data-label="Request"><code>{e.path}</code></td><td data-label="Count" className="numeric">{e.count}</td><td data-label="Average" className="numeric">{e.averageMs} ms</td><td data-label="Longest" className="numeric">{e.maxMs} ms</td></tr>)}</tbody></table></div> : <EmptyState title="No requests yet" />}</Card>
        <Card title="Recent errors">{h.errors.length ? <ul className="queue">{h.errors.map((e) => <li key={e.correlationId + e.at}><span>{e.failure}<small className="under">{e.method} {e.route}, {moment(e.at)}. Reference {e.correlationId}</small></span></li>)}</ul> : <EmptyState icon="check" title="No errors since the server started" />}</Card>
      </div>
      <Card title="This server"><Details items={[["Version", h.version], ["Release", h.release || "Not reported"], ["Environment", h.environment], ["Runtime", h.framework], ["Database version", h.migrations]]} /></Card>
    </>}</Remote></>;
}

export const PlatformAuditPage = () => <><PageHeader title="Platform audit" sub="What platform administrators did, and to which business. Entries cannot be edited or removed." />
  <DataTable path="super-admin/audit" label="Platform audit" icon="book" search="Search audit" dates columns={[{ key: "createdAt", label: "When", render: (r) => moment(r.createdAt) }, { key: "user", label: "Who" }, { key: "action", label: "Action" }, { key: "business", label: "Business" }, { key: "details", label: "Details" }]} empty={{ title: "No activity yet" }} /></>;

type Person = { id: number; name: string; email: string; role: string; enabled: boolean; twoFactorEnabled: boolean; permissions: string[] | null };
export function TeamPage() {
  const { user } = useWorkspace(), toast = useToast();
  const team = useResource<{ people: Person[]; permissions: Item[] }>("super-admin/team");
  const [editing, setEditing] = useState<Person | "new">(), p = editing === "new" ? undefined : editing;
  return <><PageHeader title="Team" sub="People who run NestStay. Give each only what their work needs. Everyone signs in with two-step verification."><Button variant="primary" icon="plus" onClick={() => setEditing("new")}>Add team member</Button></PageHeader>
    <Remote resource={team} rows={4}>{(t) => <>
      <div className="grid two">{t.people.map((m) => <Card key={m.id} title={m.name} action={<Badge tone={m.enabled ? "good" : "danger"}>{m.enabled ? "Enabled" : "Disabled"}</Badge>}><p className="quiet">{m.email} · {roleName(m.role)}</p>{!m.twoFactorEnabled && <p className="quiet">Two-step verification is not set up yet, so nothing opens for them.</p>}
        {m.permissions === null ? <p>Can do everything.</p> : <ul className="tags">{t.permissions.filter((x) => m.permissions!.includes(x.key)).map((x) => <li key={x.key}>{x.name}</li>)}</ul>}{m.role !== "SuperAdmin" && m.id !== user.id && <Button aria-label={`Change ${m.name}`} onClick={() => setEditing(m)}>Change</Button>}</Card>)}</div>
      {editing && <Dialog title={p ? p.name : "Add team member"} onClose={() => setEditing(undefined)}><Form submit="Save" onCancel={() => setEditing(undefined)} onSubmit={async (v, form) => {
        const permissions = form.getAll("permissions");
        if (p) await send("PUT", `super-admin/team/${p.id}`, { permissions, enabled: !!v.enabled }); else await send("POST", "super-admin/team", { name: v.name, email: v.email, temporaryPassword: v.temporaryPassword, permissions });
        setEditing(undefined); toast(p ? "Saved. They sign in again with the new permissions." : "Added. Share the temporary password privately."); team.reload();
      }}>
        {!p && <><TextField label="Name" name="name" maxLength={100} autoComplete="off" /><TextField label="Email" name="email" type="email" maxLength={256} autoComplete="off" /><TextField label="Temporary password" name="temporaryPassword" type="password" minLength={12} autoComplete="new-password" hint="They replace it at first sign-in" wide /></>}
        <fieldset className="checks wide"><legend>May use</legend>{t.permissions.map((x) => <CheckField key={x.key} label={x.name} hint={x.help} name="permissions" value={x.key} defaultChecked={p?.permissions?.includes(x.key)} />)}</fieldset>{p && <CheckField label="Account enabled" name="enabled" value="yes" defaultChecked={p.enabled} hint="Turning this off signs them out at once" />}
      </Form></Dialog>}
    </>}</Remote>
    <ResetTwoStep /></>;
}
function ResetTwoStep() {
  const toast = useToast();
  return <Card title="Restore a locked-out account"><Notice>Confirm the person's identity first. This removes two-step verification and signs the account out everywhere. It is recorded in their audit history.</Notice>
    <Form className="inline" submit="Reset two-step verification" danger onSubmit={async (v) => { await send("POST", "super-admin/reset-mfa", v); toast("Two-step verification reset"); }}><TextField label="Account email" name="email" type="email" autoComplete="off" /></Form></Card>;
}

type Rules = { approvalRequired: boolean; graceDays: number; renewalDays: number; reminderDays: number[]; taxPercent: number; usageWarningPercent: number; sellerName: string; sellerAddress: string; sellerGstin: string; supportEmail: string; paymentInstructions: string; urgentHours: number; highHours: number; normalHours: number; lowHours: number; ticketCloseDays: number };
export function PlatformSettingsPage() {
  const rules = useResource<Rules>("super-admin/settings"), toast = useToast();
  return <><PageHeader title="Platform settings" sub="Rules for every business. Payment keys are set on the server and are never shown or entered here." />
    <Remote resource={rules} rows={8}>{(r) => <Card><Form key={JSON.stringify(r)} submit="Save settings" onSubmit={async (v) => {
      const n = (key: string) => Number(v[key]);
      await send("PUT", "super-admin/settings", { approvalRequired: !!v.approvalRequired, graceDays: n("graceDays"), renewalDays: n("renewalDays"), reminderDays: v.reminderDays.split(",").map((d: string) => Number(d.trim())).filter(Boolean), taxPercent: n("taxPercent"), usageWarningPercent: n("usageWarningPercent"), sellerName: v.sellerName, sellerAddress: v.sellerAddress, sellerGstin: v.sellerGstin, supportEmail: v.supportEmail, paymentInstructions: v.paymentInstructions, urgentHours: n("urgentHours"), highHours: n("highHours"), normalHours: n("normalHours"), lowHours: n("lowHours"), ticketCloseDays: n("ticketCloseDays") });
      toast("Settings saved"); rules.reload();
    }}>
      <h2 className="wide">New businesses</h2><CheckField label="Approve each new business before it can start" name="approvalRequired" value="yes" defaultChecked={r.approvalRequired} hint="Off: they start at once" />
      <h2 className="wide">Renewals</h2><TextField label="Days of grace after a period ends" name="graceDays" type="number" min={0} max={60} defaultValue={r.graceDays} /><TextField label="Make the renewal invoice, days before" name="renewalDays" type="number" min={1} max={30} defaultValue={r.renewalDays} /><TextField label="Remind, days before" name="reminderDays" defaultValue={r.reminderDays.join(", ")} hint="Up to six numbers with commas" /><TextField label="Tax on subscriptions, percent" name="taxPercent" type="number" min={0} max={50} step="0.01" defaultValue={r.taxPercent} /><TextField label="Warn about a limit at, percent" name="usageWarningPercent" type="number" min={50} max={99} defaultValue={r.usageWarningPercent} />
      <h2 className="wide">On invoices</h2><TextField label="Seller" name="sellerName" maxLength={150} defaultValue={r.sellerName} /><TextField label="GSTIN" name="sellerGstin" maxLength={15} defaultValue={r.sellerGstin} optional /><TextField label="Support email" name="supportEmail" type="email" maxLength={256} defaultValue={r.supportEmail} optional /><TextField label="Address" name="sellerAddress" maxLength={300} defaultValue={r.sellerAddress} optional wide /><TextAreaField label="How to pay by bank transfer" name="paymentInstructions" maxLength={600} rows={3} defaultValue={r.paymentInstructions} optional wide />
      <h2 className="wide">Support targets, in hours</h2><TextField label="Urgent" name="urgentHours" type="number" min={1} max={720} defaultValue={r.urgentHours} /><TextField label="High" name="highHours" type="number" min={1} max={720} defaultValue={r.highHours} /><TextField label="Normal" name="normalHours" type="number" min={1} max={720} defaultValue={r.normalHours} /><TextField label="Low" name="lowHours" type="number" min={1} max={720} defaultValue={r.lowHours} /><TextField label="Close solved tickets after, days" name="ticketCloseDays" type="number" min={1} max={60} defaultValue={r.ticketCloseDays} />
    </Form></Card>}</Remote></>;
}
