import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { get, send } from "../../lib/api";
import { day, moment, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Details, Dialog, Form, PageHeader, SelectField, Tabs, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";
import { CodeEntry, RulesButton, usePlace } from "./common";

type Visit = { id: number; status: string; name: string; phone: string; host: string; room: string | null; property: string | null; recordDate: string; purpose: string; validFrom: string | null; validUntil: string | null; needsHost: boolean; hostApproved: boolean; checkedInAt: string | null; checkedOutAt: string | null; overstay: boolean; problem: string };
const VIEWS = ["Inside now", "Expected", "Waiting", "Overstayed", "All visits"] as const;
const VIEW: Record<(typeof VIEWS)[number], string> = { "Inside now": "inside", Expected: "expected", Waiting: "waiting", Overstayed: "overstay", "All visits": "history" };
const NEXT: Record<string, [string, string][]> = { Requested: [["Approved", "Approve"], ["Rejected", "Reject"]], Approved: [["Checked in", "Check in"]], "Checked in": [["Checked out", "Check out"]] };
const people = ["Owner", "Manager", "Receptionist", "Warden"];

// Made for a phone at the door: check a pass, then let the visitor in or out with one button.
export default function GatePage() {
  const { propertyId, revision, changed, entry, user } = useWorkspace();
  const [view, setView] = useState<(typeof VIEWS)[number]>(VIEWS.find((v) => VIEW[v] === entry.status) ?? "Inside now");
  const [pass, setPass] = useState<Visit & { code?: string }>();
  const [adding, setAdding] = useState(!!entry.add);
  const toast = useToast();
  // Anyone at the gate can let an approved visitor in. Saying yes to a request is for the people in charge.
  const steps = (v: Visit) => (v.status === "Requested" && !people.includes(user.role) ? [] : NEXT[v.status] ?? []);
  const move = async (v: Visit, status: string) => { await send("PATCH", `records/visitors/${v.id}`, { status }); toast(`${v.name}: ${status.toLowerCase()}`); changed(); if (pass) setPass(await get<Visit>(`gate/pass?code=${encodeURIComponent(pass.code!)}`)); };
  return <>
    <PageHeader title="Visitors & security" sub="Check passes, and see who is inside."><RulesButton part="visits" /><Button variant="primary" icon="plus" onClick={() => setAdding(true)}>Add new</Button></PageHeader>
    <Card title="Check a pass"><CodeEntry label="Pass code" submit="Check pass" hint="Scan the visitor's QR code, or type the letters below it." onCode={async (code) => { setPass(undefined); setPass({ ...(await get<Visit>(`gate/pass?code=${encodeURIComponent(code)}`)), code }); }} />
      {pass && <div className="pass" aria-live="polite">{pass.problem ? <Alert>{pass.problem}</Alert> : null}<h3>{pass.name} <Badge>{pass.status}</Badge></h3>
        <Details items={[["Visiting", [pass.host, pass.room && `room ${pass.room}`].filter(Boolean).join(", ")], ["Property", pass.property], ["Purpose", pass.purpose], ["Valid", pass.validFrom && `${moment(pass.validFrom)} to ${moment(pass.validUntil)}`]]} />
        <div className="actions">{!pass.problem || pass.status === "Checked in" ? steps(pass).map(([status, label], i) => <Form key={status} className="bare" submit={label} plain={i > 0} onSubmit={() => move(pass, status)} />) : null}<Button onClick={() => setPass(undefined)}>Done</Button></div></div>}</Card>
    <Tabs label="Visitors shown" options={VIEWS} value={view} onChange={setView} />
    <DataTable<Visit> key={view} path="gate" label="Visitors & security" icon="users" params={{ propertyId, view: VIEW[view] }} revision={revision} dates={view === "All visits"} search="Search visitors" empty={{ title: view === "Inside now" ? "No visitors are inside" : view === "Overstayed" ? "Nobody has stayed too long" : "No visitors here" }}
      columns={[{ key: "name", label: "Visitor", render: (v) => <><strong>{v.name}</strong>{v.purpose && <small className="under">{v.purpose}</small>}</> }, { key: "phone", label: "Phone" }, { key: "host", label: "Visiting", render: (v) => [v.host, v.room && `room ${v.room}`].filter(Boolean).join(", ") || "—" }, { key: "property", label: "Property" },
        { key: "recordDate", label: "Visit", render: (v) => v.checkedInAt ? <>{moment(v.checkedInAt)}{v.checkedOutAt && <small className="under">left {moment(v.checkedOutAt)}</small>}</> : day(v.recordDate) }, { key: "status", label: "Status", render: (v) => v.overstay ? <Badge tone="danger">Overstayed</Badge> : <><Badge>{v.status}</Badge>{v.status === "Requested" && v.needsHost && !v.hostApproved && <small className="under">Waiting for the resident</small>}</> }]}
      actions={(v) => steps(v).map(([status, label]) => <Button key={status} variant="link" aria-label={`${label} ${v.name}`} onClick={() => void move(v, status).catch((e: Error) => toast(e.message))}>{label}</Button>)} />
    {adding && <NewVisit close={() => setAdding(false)} done={(status) => { setAdding(false); setView(status === "Requested" ? "Waiting" : "Inside now"); toast(status === "Requested" ? "Saved. The resident has been asked." : "Saved successfully"); changed(); }} />}
  </>;
}

function NewVisit({ close, done }: { close: () => void; done: (status: string) => void }) {
  const [place, field] = usePlace();
  const hosts = useResource<{ id: number; name: string; room: string }[]>(place ? `gate/hosts?propertyId=${place}` : null).data ?? [];
  const [host, setHost] = useState("");
  return <Dialog id="editor" title="New visitor" onClose={close}><p>For somebody at the door without a pass. Write down only what is needed.</p>
    <Form submit="Save" onCancel={close} onSubmit={async (v) => { const made = await send<{ status: string }>("POST", "records/visitors", { propertyId: host ? null : place, residentId: host ? Number(host) : null, data: { name: v.name, resident: host ? hosts.find((h) => String(h.id) === host)!.name : v.resident, phone: v.phone, date: today(), ...(v.purpose ? { purpose: v.purpose } : {}) } }); done(made?.status ?? "Checked in"); }}>
      {field}<TextField label="Visitor name" name="name" maxLength={120} /><TextField label="Phone" name="phone" type="tel" maxLength={30} />
      <SelectField label="Resident" name="host" optional placeholder="Somebody else" value={host} onChange={(e) => setHost(e.target.value)} options={hosts.map((h) => ({ value: h.id, label: `${h.name}, room ${h.room}` }))} />{!host && <TextField label="Visiting" name="resident" maxLength={120} hint="The person or office being visited." />}<TextField label="Purpose" name="purpose" maxLength={200} optional /></Form></Dialog>;
}
