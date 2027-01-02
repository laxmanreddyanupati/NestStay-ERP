import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { moment, plural } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";

const CHANNELS = [{ value: "InApp", label: "In the app" }, { value: "Email", label: "Email" }, { value: "WhatsApp", label: "WhatsApp" }, { value: "SMS", label: "SMS" }, { value: "Push", label: "Browser notification" }];
const channelName = (value: string) => CHANNELS.find((c) => c.value === value)?.label ?? value;
// What each template is for, in the order an owner meets them.
const ABOUT: Record<string, string> = {
  "rent-due": "Rent due soon", overdue: "Overdue rent", invoice: "New invoice", receipt: "Payment received", booking: "Booking confirmed", invitation: "Invitation to register", registered: "Resident registered",
  "check-in": "Arriving soon", maintenance: "Complaint update", food: "Food menu", announcement: "Announcement", checkout: "Leaving soon", summary: "Business summary", agreement: "Rental agreement", settlement: "Final settlement", report: "Financial report", alert: "Other updates",
};
type Template = { key: string; subject: string; body: string; channels: string[]; fallback: string };
type Prefs = { email: boolean; push: boolean; whatsApp: boolean; sms: boolean; quietStart: number | null; quietEnd: number | null; timeZone: string };
const hours = Array.from({ length: 24 }, (_, h) => ({ value: h, label: `${String(h).padStart(2, "0")}:00` }));

export function PreferencesPanel() {
  const state = useResource<Prefs>("communications/preferences");
  const toast = useToast();
  return <Card title="What may reach you" level={3}><Remote resource={state}>{(p) => <Form key={JSON.stringify(p)} submit="Save preferences" onSubmit={async (v) => {
    await send("PUT", "communications/preferences", { email: !!v.email, push: !!v.push, whatsApp: !!v.whatsApp, sms: !!v.sms, quietStart: v.quietStart ? Number(v.quietStart) : null, quietEnd: v.quietEnd ? Number(v.quietEnd) : null, timeZone: v.timeZone });
    toast("Preferences saved"); state.reload();
  }}>
    <fieldset className="checks wide"><legend>Send me</legend>
      <CheckField label="Emails" name="email" defaultChecked={p.email} /><CheckField label="Browser notifications" name="push" defaultChecked={p.push} />
      <CheckField label="WhatsApp messages" name="whatsApp" defaultChecked={p.whatsApp} hint="I agree to receive these on my verified mobile number. Untick to stop them." />
      <CheckField label="SMS messages" name="sms" defaultChecked={p.sms} hint="I agree to receive these on my verified mobile number. Untick to stop them." /></fieldset>
    <SelectField label="Quiet from" name="quietStart" optional defaultValue={p.quietStart ?? ""} options={[{ value: "", label: "No quiet hours" }, ...hours]} />
    <SelectField label="Quiet until" name="quietEnd" optional defaultValue={p.quietEnd ?? ""} options={[{ value: "", label: "No quiet hours" }, ...hours]} />
    <TextField label="Time zone" name="timeZone" defaultValue={p.timeZone} suggestions={["Asia/Kolkata", "Asia/Dubai", "Asia/Singapore", "Europe/London", "UTC"]} />
    <p className="quiet wide">Sign-in codes and password links always arrive at once.</p>
  </Form>}</Remote></Card>;
}

const SECTIONS = ["History", "New message", "Templates", "My preferences"] as const;
export function CommunicationsPage() {
  const { propertyId, properties, revision, changed, entry } = useWorkspace();
  const [tab, setTab] = useState<(typeof SECTIONS)[number]>("History");
  const toast = useToast();
  return <><PageHeader title="Communications" sub="Messages sent to residents and staff, and the words they use.">
    {tab === "History" && <Button onClick={() => void send<{ queued: number }>("POST", "automations/deliveries/retry").then((r) => { toast(r.queued ? `${plural(r.queued, "message")} will be tried again` : "There is nothing to try again"); changed(); }, (e: Error) => toast(e.message))}>Try failed messages again</Button>}</PageHeader>
    <Tabs label="Communication sections" options={SECTIONS} value={tab} onChange={setTab} />
    {tab === "History" && <DataTable path="automations/deliveries" label="Message history" params={{ propertyId }} revision={revision} search="Search recipient or subject" initial={entry.status ? { status: entry.status } : {}} icon="megaphone" empty={{ title: "No messages yet" }}
      filters={[{ key: "status", label: "Delivery status", options: ["Queued", "Sent", "Delivered", "Read", "Blocked", "Suppressed", ...["Email", "WhatsApp", "SMS", "Push"].map((c) => ({ value: `${c} problems`, label: `${channelName(c)}: not delivered` }))] }]}
      columns={[{ key: "createdAt", label: "Created", render: (r) => moment(r.createdAt) }, { key: "subject", label: "Message", render: (r) => <div><strong>{String(r.subject)}</strong><small className="under">{ABOUT[String(r.template)] ?? "Automation"}</small></div> }, { key: "channel", label: "By", render: (r) => channelName(String(r.channel)) }, { key: "recipient", label: "To", render: (r) => { const address = /^User \d+$/.test(String(r.recipient)) ? "" : String(r.recipient); return <div>{String(r.person ?? address)}{!!r.person && address && <small className="under">{address}</small>}</div>; } },
        { key: "status", label: "Status", render: (r) => <div><Badge tone={["DeadLetter", "Bounced"].includes(String(r.status)) ? "danger" : r.status === "Read" ? "good" : undefined}>{r.status === "DeadLetter" ? "Gave up" : String(r.status)}</Badge>{r.error && <small className="under">{String(r.error)}</small>}</div> }]} />}
    {tab === "New message" && (properties.length ? <Card title="Write to residents"><Form submit="Send message" onSubmit={async (v, f, key) => {
      const result = await send<{ queued: number }>("POST", "communications/broadcast", { propertyId: Number(v.propertyId), template: v.template, detail: v.detail, channels: f.getAll("channels"), requestId: key, scheduled: v.scheduled ? new Date(v.scheduled).toISOString() : null });
      toast(result.queued ? `${plural(result.queued, "message")} ${v.scheduled ? "scheduled" : "on the way"}` : "No resident there can receive this yet"); changed(); setTab("History");
    }}>
      <SelectField label="Residents of" name="propertyId" defaultValue={propertyId ?? properties[0]?.id} options={properties.map((p) => ({ value: p.id, label: p.name }))} />
      <SelectField label="About" name="template" options={[{ value: "announcement", label: "Announcement" }, { value: "food", label: "Food menu" }]} />
      <TextAreaField label="Message" name="detail" maxLength={600} />
      <TextField label="Send later" name="scheduled" type="datetime-local" optional hint="Your local time" />
      <fieldset className="checks wide"><legend>Send by</legend>{CHANNELS.map((c) => <CheckField key={c.value} label={c.label} name="channels" value={c.value} defaultChecked={c.value === "InApp"} />)}<p className="quiet">WhatsApp and SMS go only to people who agreed to them.</p></fieldset>
    </Form></Card> : <EmptyState icon="building" title="Add a property first" />)}
    {tab === "Templates" && <Templates key={propertyId} propertyId={propertyId} place={propertyId ? properties.find((p) => p.id === propertyId)?.name : undefined} />}
    {tab === "My preferences" && <PreferencesPanel />}
  </>;
}

function Templates({ propertyId, place }: { propertyId?: number; place?: string }) {
  const templates = useResource<Template[]>("communications/templates" + query({ propertyId }));
  const [open, setOpen] = useState<Template>();
  const [words, setWords] = useState("");
  const toast = useToast();
  const sample: Record<string, string> = { name: "Asha Rao", workspace: "Your workspace", property: place ?? "Your property", detail: "The details of this message appear here.", link: location.origin };
  return <><p className="quiet">{place ? `These words are used for ${place} only.` : "These words are used for every property without its own. Choose a property above to give it different ones."}</p>
    <Remote resource={templates}>{(items) => <div className="table-scroll" role="region" aria-label="Message templates" tabIndex={0}><table><thead><tr><th scope="col">Used for</th><th scope="col">Subject</th><th scope="col">Allowed by</th><th scope="col"><span className="sr-only">Change</span></th></tr></thead>
      <tbody>{items.map((t) => <tr key={t.key}><td data-label="Used for"><strong>{ABOUT[t.key] ?? t.key}</strong></td><td data-label="Subject">{t.subject}</td><td data-label="Allowed by">{t.channels.map(channelName).join(", ")}{t.fallback && <small className="under">Then {channelName(t.fallback)} if those fail</small>}</td><td><Button variant="link" aria-label={`Change ${ABOUT[t.key] ?? t.key}`} onClick={() => { setOpen(t); setWords(t.body); }}>Change</Button></td></tr>)}</tbody></table></div>}</Remote>
    {open && <Dialog title={ABOUT[open.key] ?? open.key} eyebrow={place ?? "Every property"} onClose={() => setOpen(undefined)} wide><Form submit="Save template" onCancel={() => setOpen(undefined)} onSubmit={async (v, f) => {
      await send("PUT", `communications/templates/${open.key}` + query({ propertyId }), { subject: v.subject, body: v.body, channels: f.getAll("channels"), fallback: v.fallback ?? "" });
      toast("Template saved"); setOpen(undefined); templates.reload();
    }}>
      <div className="wide"><TextField label="Subject" name="subject" defaultValue={open.subject} maxLength={120} /></div>
      <TextAreaField label="Message" name="body" rows={6} value={words} onChange={(e) => setWords(e.target.value)} maxLength={800} hint="You can use {name}, {property}, {workspace}, {detail} and {link}. WhatsApp uses the wording that Meta approved instead." />
      <div className="wide"><span className="eyebrow">How it will look</span><p className="total prose">{words.replace(/\{(\w+)\}/g, (all, key: string) => sample[key] ?? all)}</p></div>
      <fieldset className="checks wide"><legend>May be sent by</legend>{CHANNELS.map((c) => <CheckField key={c.value} label={c.label} name="channels" value={c.value} defaultChecked={open.channels.includes(c.value)} />)}</fieldset>
      <SelectField label="If those fail, use" name="fallback" defaultValue={open.fallback} optional options={[{ value: "", label: "Nothing else" }, ...CHANNELS]} />
    </Form></Dialog>}</>;
}
