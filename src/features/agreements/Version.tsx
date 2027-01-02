import { send } from "../../lib/api";
import { day, moment, today } from "../../lib/format";
import { Badge, Button, CheckField, Dialog, Form, useToast } from "../../ui";
import { useSave } from "../finance/common";

export type Agreement = {
  id: number; documentId: number; residentId: number; resident: string; property: string; version: number;
  startsOn: string; endsOn: string; isCurrent: boolean; status: string; text: string;
  createdAt: string; acknowledgedAt: string | null; approvedAt: string | null; renewalRequestedAt: string | null;
};
export type IdentityCheck = { id: number; documentId?: number; resident: string; property: string; method: string; status: string; createdAt: string; consent: string; completedAt: string | null };

export function AgreementStatus({ item }: { item: Agreement }) {
  const expired = item.endsOn < today() && item.status !== "Superseded";
  return <span className="actions"><Badge tone={item.status.startsWith("Awaiting") || item.status === "Renewal requested" ? "warn" : undefined}>{item.status}</Badge>{expired && <Badge>Expired</Badge>}</span>;
}

export function Version({ item: a, owner, close, refresh }: { item: Agreement; owner?: boolean; close: () => void; refresh: () => void }) {
  const [save, error] = useSave();
  const toast = useToast();
  const renewal = !owner && a.isCurrent && a.status === "Approved";
  const allowed = renewal || (a.endsOn >= today() && a.status === (owner ? "Awaiting owner" : "Awaiting resident"));
  const action = renewal ? "renew" : owner ? "approve" : "acknowledge";
  return <Dialog title={owner ? a.resident : "Rental agreement"} eyebrow={`${a.property} · Version ${a.version}`} onClose={close} wide>
    <div className="card-head"><AgreementStatus item={a} /><Button icon="file" onClick={() => save(`resident-documents/${a.documentId}/download`, `agreement-v${a.version}.pdf`)}>Download PDF</Button></div>
    {error}
    <p className="prose total">{a.text}</p>
    <ol className="timeline">
      <li><strong>Issued</strong><small>{moment(a.createdAt)}</small></li>
      {a.acknowledgedAt && <li><strong>Resident acknowledged</strong><small>{moment(a.acknowledgedAt)}</small></li>}
      {a.approvedAt && <li><strong>Owner approved</strong><small>{moment(a.approvedAt)}</small></li>}
      {a.renewalRequestedAt && <li><strong>Renewal requested</strong><small>{moment(a.renewalRequestedAt)}</small></li>}
    </ol>
    <p className="quiet">This records an acknowledgement only. No verified electronic signature is collected.</p>
    {allowed && <Form submit={renewal ? "Request renewal" : owner ? "Approve agreement" : "Acknowledge agreement"} onCancel={close} onSubmit={async v => {
      await send("POST", `${owner ? "" : "resident/"}agreements/${a.id}/${action}`, { confirmed: !!v.confirm });
      toast(renewal ? "Renewal requested" : owner ? "Agreement approved" : "Acknowledgement recorded");
      close(); refresh();
    }}>
      <div className="wide"><CheckField required name="confirm" label={renewal ? `Ask the owner for a new agreement after ${day(a.endsOn)}.` : owner ? "I approve this version and its replacement of the current agreement." : "I have read and acknowledge this version of the agreement."} /></div>
    </Form>}
  </Dialog>;
}
