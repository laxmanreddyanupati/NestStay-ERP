import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, moment, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Tabs, TextAreaField, TextField, useToast } from "../../ui";
import DataTable from "../../ui/DataTable";
import { AccountField, useSave } from "../finance/common";
import { AgreementStatus, Version, type Agreement, type IdentityCheck } from "./Version";

const sections = ["Versions", "Property templates", "Identity checks"] as const;
type Template = { revision: number; terms: string; rules: string; noticeDays: number };
type Preparation = { residentId: number; propertyId: number; details: string; template: Template; joinedOn: string; previousVersion: number; previousStatus: string | null };

export function AgreementsPage() {
  const { propertyId, revision, entry, changed } = useWorkspace();
  const [tab, setTab] = useState<(typeof sections)[number]>(entry.status === "Identity" ? "Identity checks" : "Versions");
  const [creating, setCreating] = useState<number>();
  const [open, setOpen] = useState<Agreement>();
  const [templateId, setTemplateId] = useState<number>();
  const templates = (id?: number) => { setCreating(undefined); setTemplateId(id); setTab("Property templates"); };
  return <>
    <PageHeader title="Agreements" sub="Issue terms for each stay, review acknowledgements and manage renewals.">
      <Button icon="plus" variant="primary" onClick={() => setCreating(0)}>New agreement</Button>
    </PageHeader>
    <Tabs label="Agreement sections" options={sections} value={tab} onChange={setTab} />
    {tab === "Versions" && <DataTable<Agreement> path="agreements" label="Agreement versions" search="Search residents" params={{ propertyId }} revision={revision}
      initial={entry.status ? { status: entry.status } : {}}
      filters={[{ key: "status", label: "Agreement status", options: ["Awaiting resident", "Awaiting owner", "Approved", "Renewal requested", { value: "Expiring", label: "Expiring within 30 days" }, "Expired", "Superseded"] }]}
      icon="file" empty={{ title: "No agreements issued", hint: <Button variant="link" onClick={() => templates()}>Set up your property template</Button> }}
      columns={[
        { key: "resident", label: "Resident", render: a => <div><strong>{a.resident}</strong><small className="under">{a.property}</small></div> },
        { key: "version", label: "Version", render: a => `v${a.version}` },
        { key: "startsOn", label: "Starts", render: a => day(a.startsOn) },
        { key: "endsOn", label: "Ends", render: a => day(a.endsOn) },
        { key: "status", label: "Status", render: a => <AgreementStatus item={a} /> },
      ]} actions={a => <>
        <Button variant="link" onClick={() => setOpen(a)}>{a.status === "Awaiting owner" ? "Review" : "View"}</Button>
        {a.status !== "Superseded" && <Button variant="link" onClick={() => setCreating(a.residentId)}>New version</Button>}
      </>} />}
    {tab === "Property templates" && <Templates key={propertyId} initial={templateId} />}
    {tab === "Identity checks" && <Checks />}
    {creating !== undefined && <Issue initial={creating} close={() => setCreating(undefined)} templates={templates} done={() => { setCreating(undefined); setTab("Versions"); changed(); }} />}
    {open && <Version item={open} close={() => setOpen(undefined)} refresh={changed} owner />}
  </>;
}

function Templates({ initial }: { initial?: number }) {
  const { properties, propertyId } = useWorkspace();
  const [selected, setSelected] = useState(propertyId ?? initial ?? properties[0]?.id);
  if (!properties.length) return <EmptyState title="Add a property before setting its terms" icon="building" />;
  return <Card title="Rental agreement template">
    <p className="quiet">Changes apply to future versions only. NestStay adds the resident, room, bed, rent, deposit and dates for each stay.</p>
    <SelectField label="Property for these terms" options={properties.map(p => ({ value: p.id, label: p.name }))} value={selected} disabled={!!propertyId} onChange={e => setSelected(Number(e.target.value))} />
    {selected && <TemplateFields key={selected} id={selected} />}
  </Card>;
}

function TemplateFields({ id }: { id: number }) {
  const resource = useResource<Template>(`agreements/templates/${id}`);
  const toast = useToast();
  return <Remote resource={resource}>{t => <Form key={t.revision} submit="Save template" disabled={resource.loading} onSubmit={async v => {
    await send("PUT", `agreements/templates/${id}`, { revision: t.revision, terms: v.terms, rules: v.rules, noticeDays: Number(v.noticeDays) });
    toast("Template saved"); resource.reload();
  }}>
    <TextAreaField label="Property terms" name="terms" rows={7} maxLength={6000} defaultValue={t.terms} hint="Use Latin text for generated PDFs. Keep personal details out of shared terms." />
    <TextAreaField label="House rules" name="rules" rows={5} maxLength={3000} defaultValue={t.rules} />
    <TextField label="Notice period in days" name="noticeDays" type="number" min={0} max={365} defaultValue={t.noticeDays} />
  </Form>}</Remote>;
}

function Issue({ initial, close, done, templates }: { initial: number; close: () => void; done: () => void; templates: (id: number) => void }) {
  const [person, setPerson] = useState(initial);
  const toast = useToast();
  const record = useResource<Preparation>(person ? `agreements/prepare/${person}` : null);
  const a = record.data, ready = !!(person && a?.residentId === person && !record.error && !record.loading && a.template.revision);
  return <Dialog title={initial ? "New version" : "New agreement"} onClose={close} wide>
    {!initial && <div className="fields"><AccountField value={person} onChange={setPerson} /></div>}
    {!!person && <Remote resource={record}>{r => r.residentId !== person ? null : !r.template.revision ?
      <EmptyState icon="file" title="Save this property’s terms first"><Button onClick={() => templates(r.propertyId)}>Set up template</Button></EmptyState> :
      <Form key={r.residentId} submit="Issue for acknowledgement" onCancel={close} disabled={!ready} onSubmit={async v => {
        await send("POST", "agreements", { residentId: r.residentId, propertyId: r.propertyId, previousVersion: r.previousVersion, revision: r.template.revision, startsOn: v.start, endsOn: v.end });
        toast("Agreement issued in My Documents"); done();
      }}>
        <div className="wide"><span className="eyebrow">Version {r.previousVersion + 1} · {r.template.noticeDays} days of notice</span><p className="total prose">{r.details}</p></div>
        <TextField label="Start date" name="start" type="date" min={r.joinedOn} defaultValue={r.joinedOn > today() ? r.joinedOn : today()} />
        <TextField label="End date" name="end" type="date" min={today()} />
        <div className="wide stack"><h3>Property terms</h3><p className="prose">{r.template.terms}</p><h3>House rules</h3><p className="prose">{r.template.rules}</p>
          <CheckField required name="confirm" label={r.previousStatus?.startsWith("Awaiting") ? "I have checked the details and want to replace the pending version." : "I have checked the terms and stay details."} hint="The resident needs portal access to acknowledge this version." /></div>
      </Form>}</Remote>}
  </Dialog>;
}

function Checks() {
  const { propertyId, revision, changed } = useWorkspace();
  const [open, setOpen] = useState<IdentityCheck>();
  const [save, error] = useSave();
  const toast = useToast();
  return <>
    <p className="quiet">Residents opt in under My Documents. Manual review records your decision only. It provides no government verification.</p>
    <DataTable<IdentityCheck> path="kyc" label="Identity checks" search="Search residents" params={{ propertyId }} revision={revision}
      icon="shield" empty={{ title: "No identity checks requested" }} filters={[{ key: "status", label: "Review status", options: ["Manual review", "Manually accepted", "Manually declined", "Withdrawn", "Pending", "Provider failed", "Provider match", "Provider mismatch"] }]}
      columns={[{ key: "resident", label: "Resident" }, { key: "property", label: "Property" }, { key: "method", label: "Method" }, { key: "createdAt", label: "Consent given", render: r => moment(r.createdAt) }, { key: "status", label: "Outcome", render: r => <Badge>{r.status}</Badge> }]}
      actions={r => <Button variant="link" onClick={() => setOpen(r)}>{r.documentId ? "Review" : "Details"}</Button>} />
    {open && <Dialog title={open.resident} eyebrow={open.property} onClose={() => setOpen(undefined)}>
      <Badge>{open.status}</Badge><p>{open.consent}</p><p className="quiet">Consent given {moment(open.createdAt)}{open.completedAt && ` · Closed ${moment(open.completedAt)}`}</p>
      {open.documentId && <>
        <Button icon="file" onClick={() => save(`resident-documents/${open.documentId}/download`, "identity-document")}>Download private document</Button>{error}
        <Form submit="Record manual decision" onSubmit={async v => {
          await send("POST", `kyc/${open.id}/review`, { documentId: open.documentId, decision: v.decision });
          toast("Manual review recorded"); setOpen(undefined); changed();
        }}>
          <SelectField label="Decision" name="decision" options={[{ value: "accept", label: "Accept document" }, { value: "decline", label: "Decline document" }]} placeholder="Choose…" defaultValue="" />
          <div className="wide"><CheckField required label="I have checked the document and understand this is a manual review." /></div>
        </Form>
      </>}
    </Dialog>}
  </>;
}
