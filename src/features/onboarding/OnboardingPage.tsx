import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, moment, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Confirm, Details, Dialog, EmptyState, Form, Notice, PageHeader, Remote, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import { DepositMethod, BedPicker, PortalFields, preview, Timeline, type Event, type HeldBed } from "../stays/common";
import { Invite, LinkResult, type Link } from "./Invite";
import RejectDocument, { type Kind } from "./RejectDocument";

type Registration = Row & { name: string; phone: string; email: string; property: string; joiningOn: string | null; roomPreference: string; status: string; expiresAt: string; submittedAt: string | null; createdAt: string; pendingDocuments: number };
type Doc = { id: number; documentType: string; fileName: string; contentType: string; sizeBytes: number; status: string; note: string };
type Full = Omit<Registration, "room"> & {
  propertyId: number; dateOfBirth: string | null; address: string; occupation: string; organization: string; emergencyName: string; emergencyPhone: string; guardianName: string; guardianPhone: string; policyAcceptedAt: string | null; reviewNote: string; roomId: number | null; bed: number | null; room: string | null; held: HeldBed | null; residentId: number | null;
  documents: Doc[]; required: { type: string; label: string }[]; missing: string[]; possibleDuplicates: { id: number; name: string; room: string }[]; events: Event[];
};
const FLOW = ["Invited", "Submitted", "Under review", "Approved", "Bed allocated", "Checked in"];

export default function OnboardingPage() {
  const { owner, propertyId, entry, revision } = useWorkspace();
  const views = owner ? ["Registrations", "Documents to check", "Required documents"] : ["Registrations", "Documents to check"];
  const [view, setView] = useState(entry.status === "Documents" ? "Documents to check" : "Registrations");
  const [inviting, setInviting] = useState(!!entry.add);
  const [id, setId] = useState<number>();
  return (
    <>
      <PageHeader title="Resident onboarding" sub="People register on their own phone. You check, approve and give them a bed.">
        <Tabs label="View" options={views} value={view} onChange={setView} />
        <Button variant="primary" icon="plus" onClick={() => setInviting(true)}>Invite someone</Button>
      </PageHeader>
      {view === "Registrations" && <DataTable<Registration> path="onboarding" label="Registrations" icon="users" search="Search registrations" params={{ propertyId }} revision={revision} initial={entry.status && entry.status !== "Documents" ? { status: entry.status } : {}}
        filters={[{ key: "status", label: "Filter status", all: "All registrations", options: ["To review", "Invited", "Changes requested", "Expired", "Approved", "Bed allocated", "Checked in", "Rejected", "Cancelled"] }]} empty={{ title: "No registrations yet", hint: "Invite someone to register and their progress appears here." }}
        columns={[{ key: "name", label: "Name", sort: true }, { key: "phone", label: "Phone" }, { key: "property", label: "Property" }, { key: "joiningOn", label: "Joining", sort: true, render: (r) => day(r.joiningOn) }, { key: "submittedAt", label: "Sent in", render: (r) => (r.submittedAt ? moment(r.submittedAt) : "Not yet") }, { key: "pendingDocuments", label: "Documents to check", numeric: true }, { key: "status", label: "Status", sort: true, render: (r) => <Badge>{r.status}</Badge> }]}
        actions={(r) => <Button variant="link" aria-label={`Open ${r.name}`} onClick={() => setId(r.id)}>Open</Button>} />}
      {view === "Documents to check" && <PendingDocuments />}
      {view === "Required documents" && <Rules />}
      {inviting && <Invite close={() => setInviting(false)} />}
      {id && <Review id={id} close={() => setId(undefined)} />}
    </>
  );
}

type Step = "changes" | "reject" | "cancel" | "bed" | "checkin" | { reject: Doc };
function Review({ id, close }: { id: number; close: () => void }) {
  const { owner, changed } = useWorkspace();
  const full = useResource<Full>(`onboarding/${id}`);
  const [step, setStep] = useState<Step>();
  const [portal, setPortal] = useState(false);
  const [link, setLink] = useState<Link>();
  const [error, setError] = useState("");
  const toast = useToast();
  const refresh = (message: string) => { setError(""); toast(message); full.reload(); changed(); };
  // For a form or dialog, which then closes. A button on the page must not close something opened while it was working.
  const act = (path: string, body: unknown, message: string) => send("POST", `onboarding/${id}/${path}`, body).then(() => { setStep(undefined); refresh(message); });
  const press = (path: string, body: unknown, message: string) => attempt(send("POST", `onboarding/${id}/${path}`, body).then(() => refresh(message)));
  const attempt = (work: Promise<unknown>) => void work.catch((e) => setError(e.message));
  return (
    <Dialog id="editor" title={full.data?.name ?? "Registration"} eyebrow={full.data?.property} onClose={close} wide>
      <Remote resource={full}>{(r) => {
        const reviewing = r.status === "Submitted" || r.status === "Under review", waiting = ["Invited", "Changes requested", "Expired"].includes(r.status), at = FLOW.indexOf(r.status === "Changes requested" || r.status === "Expired" ? "Invited" : r.status);
        return <>
          {at >= 0 && <ol className="steps" aria-label="Progress">{FLOW.map((s, i) => <li key={s} data-done={i <= at} aria-current={i === at ? "step" : undefined}>{s}</li>)}</ol>}
          {at < 0 && <p><Badge>{r.status}</Badge> {r.reviewNote}</p>}
          {r.possibleDuplicates.length > 0 && r.status !== "Checked in" && <Alert>These details match a current resident: {r.possibleDuplicates.map((d) => `${d.name}, room ${d.room}`).join("; ")}.</Alert>}
          {error && <Alert>{error}</Alert>}
          {waiting && !link && <Notice>{r.status === "Expired" ? "The link has expired. Create a new one to continue." : r.status === "Changes requested" ? `Waiting for changes: ${r.reviewNote}` : `Waiting for ${r.name} to fill in the form. The link works until ${moment(r.expiresAt)}.`}</Notice>}
          {link && <LinkResult result={link} name={r.name} close={() => setLink(undefined)} />}
          <Details items={[["Status", <Badge key="s">{r.status}</Badge>], ["Phone", r.phone], ["Email", r.email], ["Joining", day(r.joiningOn)], ["Room preference", r.roomPreference], ...(r.submittedAt ? [["Date of birth", day(r.dateOfBirth)], ["Occupation", r.occupation], ["College or employer", r.organization], ["Emergency contact", `${r.emergencyName} · ${r.emergencyPhone}`], ["Guardian", [r.guardianName, r.guardianPhone].filter(Boolean).join(" · ")], ["Permanent address", r.address], ["Policies accepted", moment(r.policyAcceptedAt)]] as [string, string][] : []), ...(r.room ? [["Bed", `Room ${r.room}, bed ${r.bed}`] as [string, string]] : [])]} />
          {r.documents.length > 0 && <Card title="Documents" level={3}>{r.status === "Checked in" && <p className="quiet">These are now in the resident's profile.</p>}<ul className="doc-list">{r.documents.map((d) => (
            <li key={d.id}><span className="doc-kind" aria-hidden="true">{d.contentType === "application/pdf" ? "PDF" : "IMG"}</span><div><strong>{d.documentType}</strong> <Badge>{d.status}</Badge>{d.fileName && <span>{d.fileName}</span>}{d.note && <span>Reason: {d.note}</span>}</div>
              <div className="row-actions">{d.sizeBytes > 0 && <Button variant="link" aria-label={`Preview ${d.documentType}`} onClick={() => attempt(preview(`onboarding/${id}/documents/${d.id}`))}>Preview</Button>}{reviewing && d.status !== "Verified" && <Button variant="link" aria-label={`Verify ${d.documentType}`} onClick={() => press(`documents/${d.id}/verify`, { status: "Verified" }, "Document verified")}>Verify</Button>}{reviewing && d.status !== "Rejected" && <Button variant="link" aria-label={`Reject ${d.documentType}`} onClick={() => setStep({ reject: d })}>Reject</Button>}</div></li>
          ))}</ul></Card>}
          {!step && !link && <div className="actions">
            {reviewing && <><Button variant="primary" disabled={r.missing.length > 0 || r.documents.some((d) => d.status === "Rejected")} onClick={() => press("review", { decision: "approve" }, "Approved. Choose a bed next.")}>Approve</Button><Button onClick={() => setStep("changes")}>Ask for changes</Button><Button variant="danger" onClick={() => setStep("reject")}>Reject</Button></>}
            {(r.status === "Approved" || r.status === "Bed allocated") && <Button variant={r.status === "Approved" ? "primary" : "secondary"} onClick={() => setStep("bed")}>{r.room ? "Change bed" : "Give a bed"}</Button>}
            {r.status === "Bed allocated" && <Button variant="primary" onClick={() => setStep("checkin")}>Check in</Button>}
            {waiting && <Button variant="primary" onClick={() => attempt(send<Link>("POST", `onboarding/${id}/link`, { days: 7 }).then((l) => { setLink(l); full.reload(); changed(); }))}>Create a new link</Button>}
            {!["Checked in", "Rejected", "Cancelled"].includes(r.status) && <Button onClick={() => setStep("cancel")}>Cancel registration</Button>}
          </div>}
          {reviewing && r.missing.length > 0 && <p className="quiet">Verify {r.missing.join(", ").toLowerCase()} before approving.</p>}
          {(step === "changes" || step === "reject") && <Card title={step === "changes" ? "Ask for changes" : "Reject this registration"} level={3}><Form submit={step === "changes" ? "Send back" : "Reject"} danger={step === "reject"} onCancel={() => setStep(undefined)} onSubmit={(v) => act("review", { decision: step, note: v.note }, step === "changes" ? "Sent back for changes" : "Registration rejected")}><TextAreaField label="What they need to know" name="note" maxLength={500} /></Form></Card>}
          {step === "bed" && <Card title="Give a bed" level={3}><Form submit="Hold this bed" onCancel={() => setStep(undefined)} onSubmit={(v) => act("allocate", { roomId: Number(v.roomId), bed: Number(v.bed) }, "Bed allocated")}><BedPicker rent={false} property={r.propertyId} held={r.held} /></Form></Card>}
          {step === "checkin" && <Card title="Check in" level={3}><Form submit="Confirm check-in" onCancel={() => setStep(undefined)} onSubmit={(v) => act("check-in", { joinedOn: v.joinedOn, rent: v.rent ? Number(v.rent) : null, deposit: Number(v.deposit), portalEnabled: portal, portalMethod: v.portalMethod || null, depositMethod: v.depositMethod || null }, "Checked in. Their profile and documents are ready.")}>
            <TextField label="Joining date" name="joinedOn" type="date" max={today()} defaultValue={today()} /><TextField label="Monthly rent" name="rent" type="number" min={0} step="0.01" hint="Blank uses the bed's rate" optional /><TextField label="Deposit (₹)" name="deposit" type="number" min={0} step="0.01" defaultValue="0" /><DepositMethod />{owner && <PortalFields on={portal} onChange={setPortal} />}
          </Form></Card>}
          {step === "cancel" && <Confirm title={`Cancel ${r.name}'s registration?`} submit="Cancel registration" onClose={() => setStep(undefined)} onConfirm={() => act("review", { decision: "cancel" }, "Registration cancelled")}>The link stops working and any held bed is released.</Confirm>}
          {typeof step === "object" && <RejectDocument name={step.reject.documentType} close={() => setStep(undefined)} reject={(notes) => act(`documents/${step.reject.id}/verify`, { status: "Rejected", notes }, "Document rejected")} />}
          <Card title="History" level={3}><Timeline events={r.events} /></Card>
        </>;
      }}</Remote>
    </Dialog>
  );
}

type Pending = Row & { residentId: number; resident: string; property: string; room: string; documentType: string; fileName: string; createdAt: string };
function PendingDocuments() {
  const { propertyId, revision, changed } = useWorkspace();
  const [rejecting, setRejecting] = useState<Pending>();
  const [error, setError] = useState("");
  const toast = useToast();
  const attempt = (work: Promise<unknown>) => { setError(""); void work.catch((e) => setError(e.message)); };
  return <>
    {error && <Alert>{error}</Alert>}
    <DataTable<Pending> path="resident-documents/pending" label="Documents to check" icon="file" search="Search documents" params={{ propertyId }} revision={revision} empty={{ title: "Every document has been checked" }}
      columns={[{ key: "resident", label: "Resident" }, { key: "room", label: "Room", render: (r) => `${r.property} · ${r.room}` }, { key: "documentType", label: "Document" }, { key: "createdAt", label: "Added", render: (r) => moment(r.createdAt) }]}
      actions={(r) => <><Button variant="link" onClick={() => attempt(preview(`resident-documents/${r.id}/download`))}>Preview</Button><Button variant="link" onClick={() => attempt(send("PATCH", `resident-documents/${r.id}/verify`, { status: "Verified" }).then(() => { toast("Document verified"); changed(); }))}>Verify</Button><Button variant="link" onClick={() => setRejecting(r)}>Reject</Button></>} />
    {rejecting && <RejectDocument name={rejecting.documentType} close={() => setRejecting(undefined)} reject={async (notes) => { await send("PATCH", `resident-documents/${rejecting.id}/verify`, { status: "Rejected", notes }); setRejecting(undefined); toast("Document rejected"); changed(); }} />}
  </>;
}

function Rules() {
  const kinds = useResource<Kind[]>("resident-documents/kinds");
  const { revision, changed } = useWorkspace();
  useReloadOn(revision, kinds.reload);
  const [added, setAdded] = useState<Kind[]>([]);
  const toast = useToast();
  return <Card title="Documents you ask for"><p className="quiet">Ask only for what you need. Required documents must be sent before someone can register, and verified before you can approve them.</p>
    <Remote resource={kinds}>{(list) => <>
      <Form submit="Save" onSubmit={async (_, form) => {
        await send("PUT", "resident-documents/kinds", [...list, ...added].map((k) => ({ type: k.type, enabled: form.get(`enabled-${k.type}`) === "on", required: form.get(`required-${k.type}`) === "on" })));
        setAdded([]); toast("Document rules saved"); changed();
      }}>
        <div className="table-scroll wide"><table><caption className="sr-only">Kinds of document</caption><thead><tr><th scope="col">Document</th><th scope="col">In use</th><th scope="col">Required to register</th></tr></thead><tbody>{[...list, ...added].map((k) => (
          <tr key={k.type + k.enabled + k.required}><td data-label="Document">{k.label}{!k.collected && <small className="quiet"> Added by staff</small>}</td><td data-label="In use"><input type="checkbox" name={`enabled-${k.type}`} aria-label={`${k.label} in use`} defaultChecked={k.enabled} /></td><td data-label="Required to register">{k.collected ? <input type="checkbox" name={`required-${k.type}`} aria-label={`${k.label} required`} defaultChecked={k.required} /> : "—"}</td></tr>
        ))}</tbody></table></div>
      </Form>
      <Form className="inline" submit="Add to the list" onSubmit={async (v) => { if ([...list, ...added].some((k) => k.type.toLowerCase() === v.type.toLowerCase())) throw new Error("That document is already in the list."); setAdded([...added, { type: v.type, label: v.type, enabled: true, required: false, builtIn: false, collected: true }]); toast("Added. Press Save to keep it."); }}><TextField label="Another document" name="type" maxLength={40} pattern="[A-Za-z][A-Za-z0-9 \-]+" hint="Letters, numbers, spaces and hyphens" /></Form>
      {!list.length && <EmptyState title="No documents set up" />}
    </>}</Remote></Card>;
}
