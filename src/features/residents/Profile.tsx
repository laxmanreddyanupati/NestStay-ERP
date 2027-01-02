import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, send } from "../../lib/api";
import { day, inr, rentLabel, moment, month, title } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, CheckField, Details, Dialog, EmptyState, Form, Notice, Remote, Tabs, TextAreaField, useToast } from "../../ui";
import { CopyLink } from "../stays/common";
import { MoveOutDialog, PlanTransfer } from "../stays/MovesPages";
import Documents from "./Documents";
import type { Resident } from "./ResidentsPage";

type Full = {
  code: string; portal: string; signsInWith: string; loginNumberDiffers: boolean; verification: string; agreement: { status: string; expiresOn: string | null; createdAt: string } | null;
  profile: { id: number; name: string; phone: string; email: string | null; status: string; joinedOn: string; expectedVacating: string | null; checkoutDate: string | null; rent: number; rentPlan: string; deposit: number; damage: number; applyRent: number; refund: number; organization: string; emergencyContact: string; dateOfBirth: string | null; address: string; occupation: string; guardianName: string; guardianPhone: string; room: string | null; bed: number | null; property: string | null; receiptTokenExpiresAt: string | null };
  stays: { id: number; fromDate: string; toDate: string | null; room: string; property: string; bed: number; rent: number; reason: string }[];
  invoices: { id: number; month: string; dueDate: string; amount: number; paid: number; payments: { id: number; amount: number; method: string; paidOn: string }[] }[];
  requests: { id: number; module: string; status: string; recordDate: string; subject: string }[]; notes: { id: number; text: string; ownerOnly: boolean; createdAt: string; author: string }[];
};
const TABS = ["Overview", "Stays", "Payments", "Requests", "Notes"] as const;
const MODULES: Record<string, string> = { complaints: "Maintenance", vacating: "Move-out notice", transfers: "Transfer", foodRatings: "Food rating" };

export default function Profile({ row, close }: { row: Resident; close: () => void }) {
  const { owner, changed, revision } = useWorkspace();
  const [tab, setTab] = useState<(typeof TABS)[number]>("Overview");
  const full = useResource<Full>(`residents/${row.id}/profile`);
  useReloadOn(revision, full.reload);
  const [acting, setActing] = useState<"move" | "notice">();
  const [link, setLink] = useState<{ link: string; expiresAt: string; emailSent: boolean }>();
  const [error, setError] = useState("");
  const toast = useToast();
  const attempt = (work: Promise<unknown>) => { setError(""); void work.catch((e) => setError(e.message)); };
  if (acting === "move") return <PlanTransfer residentId={row.id} name={row.name} close={() => setActing(undefined)} />;
  if (acting === "notice") return <MoveOutDialog residentId={row.id} name={row.name} close={() => setActing(undefined)} />;
  return (
    <Dialog id="editor" title={row.name} eyebrow={`${full.data?.code ?? ""} · ${row.property ?? "No property"} · Room ${row.room ?? "—"} · Bed ${row.bed ?? "—"}`} onClose={close} wide>
      <Tabs label="Resident details" options={TABS} value={tab} onChange={setTab} />
      {error && <Alert>{error}</Alert>}
      <Remote resource={full} rows={5}>{({ profile: r, ...x }) => <>
        {tab === "Overview" && <>
          <Details items={[["Status", <Badge key="s">{r.status}</Badge>], ["Documents", <Badge key="d" tone={x.verification === "No documents" ? "neutral" : undefined}>{x.verification}</Badge>], ["Resident login", x.signsInWith ? `${x.portal} (${x.signsInWith.toLowerCase()})` : x.portal], ["Phone", r.phone], ["Email", r.email], ["Joined", day(r.joinedOn)], ["Expected vacating", r.expectedVacating && day(r.expectedVacating)], [rentLabel(r.rentPlan), inr(r.rent)], ["Outstanding dues", inr(row.balance)], ["Deposit", inr(r.deposit)],
            ["Occupation", r.occupation], ["Organization", r.organization], ["Date of birth", r.dateOfBirth && day(r.dateOfBirth)], ["Emergency contact", r.emergencyContact], ["Guardian", [r.guardianName, r.guardianPhone].filter(Boolean).join(" · ")], ["Permanent address", r.address], ["Agreement", x.agreement ? `${x.agreement.status}${x.agreement.expiresOn ? `, expires ${day(x.agreement.expiresOn)}` : ""}` : "None"],
            ...(r.checkoutDate ? [["Checked out", day(r.checkoutDate)], ["Damage deducted", inr(r.damage)], ["Applied to rent", inr(r.applyRent)], ["Refunded", inr(r.refund)]] as [string, string][] : [])]} />
          {x.loginNumberDiffers && <Alert>Their phone number was changed here, so mobile sign-in is paused. The owner can turn it on for the new number under Manage login.</Alert>}
          {r.status === "Active" ? <div className="actions"><Button onClick={() => setActing("move")}>Plan a move</Button>{!r.expectedVacating && <Button onClick={() => setActing("notice")}>Record notice</Button>}</div> : <>
            {link ? <div className="result-link"><Notice>{link.emailSent ? "The link was emailed." : "Share this link with them."} It works until {day(link.expiresAt)} and shows only their receipts.</Notice><code>{link.link}</code><CopyLink url={link.link} /></div> : <div className="actions"><Button onClick={() => attempt(send<typeof link>("POST", `residents/${row.id}/receipt-link`).then((l) => { setLink(l); full.reload(); }))}>Share their receipts</Button>{r.receiptTokenExpiresAt && new Date(r.receiptTokenExpiresAt) > new Date() && <Button onClick={() => attempt(send("DELETE", `residents/${row.id}/receipt-link`).then(() => { toast("The link no longer works"); full.reload(); }))}>Stop sharing</Button>}</div>}</>}
          <Documents residentId={row.id} name={row.name} onChanged={changed} />
        </>}
        {tab === "Stays" && (x.stays.length ? <ol className="timeline">{x.stays.map((s) => <li key={s.id}><strong>{s.property} · Room {s.room}, bed {s.bed}</strong><span>{day(s.fromDate)} to {s.toDate ? day(s.toDate) : "now"} · {inr(s.rent)} a month</span><small>{s.reason}</small></li>)}</ol> : <EmptyState icon="bed" title="No stays recorded" />)}
        {tab === "Payments" && (x.invoices.length ? <ul className="queue">{x.invoices.map((i) => <li key={i.id}><div><strong>{month(i.month)}</strong><small>Due {day(i.dueDate)} · {i.paid >= i.amount ? `${inr(i.amount)} paid` : `${inr(i.amount - i.paid)} of ${inr(i.amount)} unpaid`}</small>{i.payments.map((p) => <small key={p.id}>{inr(p.amount)} by {p.method} on {day(p.paidOn)} <Button variant="link" aria-label={`Receipt ${p.id}`} onClick={() => attempt(download(`payments/${p.id}/receipt`, `receipt-${p.id}.pdf`))}>Receipt</Button></small>)}</div><Badge>{i.paid >= i.amount ? "Paid" : i.paid ? "Partial" : "Unpaid"}</Badge></li>)}</ul> : <EmptyState icon="card" title="No invoices yet" />)}
        {tab === "Requests" && (x.requests.length ? <ul className="queue">{x.requests.map((q) => <li key={q.id}><div><strong>{MODULES[q.module] ?? title(q.module)}</strong><small>{day(q.recordDate)}{q.subject && ` · ${q.subject}`}</small></div><Badge>{q.status}</Badge></li>)}</ul> : <EmptyState icon="wrench" title="No requests from this resident" />)}
        {tab === "Notes" && <>
          <p className="quiet">Residents never see notes. Owner-only notes are hidden from managers too.</p>
          <Form submit="Add note" onSubmit={async (v) => { await send("POST", `residents/${row.id}/notes`, { text: v.text, ownerOnly: v.ownerOnly === "on" }); toast("Note added"); full.reload(); }}><TextAreaField label="Note" name="text" maxLength={1000} />{owner && <CheckField label="Only the owner can see this" name="ownerOnly" />}</Form>
          {x.notes.length ? <ul className="notes">{x.notes.map((n) => <li key={n.id}><p className="prose">{n.text}</p><small>{n.author} · {moment(n.createdAt)}{n.ownerOnly && " · owner only"}</small></li>)}</ul> : <EmptyState icon="file" title="No notes yet" />}
        </>}
      </>}</Remote>
    </Dialog>
  );
}
