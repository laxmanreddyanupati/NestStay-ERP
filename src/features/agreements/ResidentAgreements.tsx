import { useState } from "react";
import { send, type Paged } from "../../lib/api";
import { day, moment } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, EmptyState, Form, Notice, Remote, SelectField, useToast } from "../../ui";
import { AgreementStatus, Version, type Agreement } from "./Version";

type Check = { id: number; method: string; status: string; consent: string; createdAt: string; completedAt: string | null };
type Mine = { agreements: Paged<Agreement>; identity: { documentId: number | null; manualConsent: string; provider: string | null; providerConsent: string | null; history: Check[] } };

// A resident's agreements, and their own choice about an identity check.
export default function ResidentAgreements({ refresh }: { refresh: () => void }) {
  const [page, setPage] = useState(1);
  const mine = useResource<Mine>(`resident/agreements?page=${page}`);
  const [open, setOpen] = useState<Agreement>();
  const reload = () => { mine.reload(); refresh(); };
  return <Remote resource={mine} rows={3}>{({ agreements: a, identity }) => <>
    <Card title="Rental agreement">
      {a.items.some((x) => x.status === "Awaiting resident") && <Notice>An agreement is waiting for you to read and acknowledge.</Notice>}
      {a.items.length ? <ul className="doc-list">{a.items.map((x) => <li key={x.id}><span className="doc-kind" aria-hidden="true">v{x.version}</span><div><strong>{x.property}</strong><AgreementStatus item={x} /><span>{day(x.startsOn)} to {day(x.endsOn)}</span></div>
        <div className="row-actions"><Button variant={x.status === "Awaiting resident" ? "primary" : "link"} aria-label={`${x.status === "Awaiting resident" ? "Read and acknowledge" : "View"} version ${x.version}`} onClick={() => setOpen(x)}>{x.status === "Awaiting resident" ? "Read" : "View"}</Button></div></li>)}</ul>
        : <EmptyState icon="file" title="No agreement yet">Your property will add it here.</EmptyState>}
      {a.total > a.pageSize && <div className="tools"><Button disabled={page === 1} onClick={() => setPage(page - 1)}>Newer</Button><Button disabled={page * a.pageSize >= a.total} onClick={() => setPage(page + 1)}>Older</Button></div>}
    </Card>
    <Identity {...identity} reload={reload} />
    {open && <Version item={open} close={() => setOpen(undefined)} refresh={reload} />}
  </>}</Remote>;
}

function Identity({ documentId, manualConsent, provider, providerConsent, history, reload }: Mine["identity"] & { reload: () => void }) {
  const [method, setMethod] = useState("Manual");
  const [busy, setBusy] = useState(false);
  const toast = useToast();
  const running = history.find((c) => !c.completedAt);
  const act = async (id: number, what: "withdraw" | "refresh") => { setBusy(true); try { await send("POST", `resident/kyc/${id}/${what}`); toast(what === "withdraw" ? "Consent withdrawn" : "Asked again"); reload(); } catch (e) { toast((e as Error).message); } finally { setBusy(false); } };
  return <Card title="Identity check">
    <p className="quiet">This is your choice. Your property looks at the identity document you uploaded and records a decision. NestStay never asks for your Aadhaar number.</p>
    {running ? <><p><Badge>{running.status}</Badge></p><p className="prose">{running.consent}</p><p className="quiet">You agreed on {moment(running.createdAt)}.</p>
      <div className="tools">{running.method !== "Manual" && <Button busy={busy} onClick={() => void act(running.id, "refresh")}>Check the result</Button>}<Button busy={busy} onClick={() => void act(running.id, "withdraw")}>Withdraw consent</Button></div></>
      : !documentId && !provider ? <p>Upload an identity proof below to ask for a check.</p>
      : <Form submit="Ask for a check" disabled={method === "Manual" && !documentId} onSubmit={async (v) => { await send("POST", "resident/kyc", { consent: !!v.consent, method, documentId: method === "Manual" ? documentId : null }); toast("Your property has been asked to check it"); reload(); }}>
        {provider && <SelectField label="How" value={method} onChange={(e) => setMethod(e.target.value)} options={[{ value: "Manual", label: "My property looks at my document" }, provider]} />}
        <div className="wide"><CheckField required name="consent" label={method === "Manual" ? manualConsent : providerConsent ?? ""} /></div>
      </Form>}
    {history.some((c) => c.completedAt) && <details><summary>Earlier checks</summary><ul className="timeline">{history.filter((c) => c.completedAt).map((c) => <li key={c.id}><strong>{c.status}</strong><small>{moment(c.completedAt)}</small></li>)}</ul></details>}
  </Card>;
}
