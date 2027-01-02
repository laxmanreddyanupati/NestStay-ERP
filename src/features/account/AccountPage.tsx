import { useState } from "react";
import { download, send } from "../../lib/api";
import { day, moment } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Form, Notice, PageHeader, Remote, SelectField, TextField, useToast } from "../../ui";
import { CopyLink } from "../stays/common";
import { useAccount } from "./state";

type Account = {
  id: string; name: string; status: string; verification: string; ownerName: string; email: string; phone: string; billingName: string; billingEmail: string; billingPhone: string; gstin: string; address: string; city: string; state: string; pincode: string;
  emailVerified: boolean; phoneVerified: boolean; supportAccess: { id: number; reason: string; expiresAt: string } | null; referralCode: string; referrals: { id: number; status: string; createdAt: string }[];
};

// Also the first step of the setup guide.
export function BusinessForm({ account: a, submit = "Save", saved }: { account: Account; submit?: string; saved: () => void }) {
  return <Form submit={submit} onSubmit={async (v) => { await send("PUT", "account", v); saved(); }}>
    <TextField label="Business name" name="name" maxLength={100} defaultValue={a.name} autoComplete="organization" /><TextField label="Owner's name" name="ownerName" maxLength={100} defaultValue={a.ownerName} autoComplete="name" />
    <TextField label="Email" name="email" type="email" maxLength={256} defaultValue={a.email} autoComplete="email" hint="Where NestStay writes to you" /><TextField label="Mobile number" name="phone" type="tel" maxLength={30} defaultValue={a.phone} autoComplete="tel" />
    <TextField label="Address" name="address" maxLength={300} defaultValue={a.address} autoComplete="street-address" optional wide /><TextField label="City" name="city" maxLength={80} defaultValue={a.city} /><TextField label="State" name="state" maxLength={80} defaultValue={a.state} optional /><TextField label="PIN code" name="pincode" maxLength={12} inputMode="numeric" defaultValue={a.pincode} optional />
    <TextField label="Name on invoices" name="billingName" maxLength={150} defaultValue={a.billingName} hint="If it differs from the business name" optional /><TextField label="Billing email" name="billingEmail" type="email" maxLength={256} defaultValue={a.billingEmail} optional /><TextField label="Billing phone" name="billingPhone" type="tel" maxLength={30} defaultValue={a.billingPhone} optional /><TextField label="GSTIN" name="gstin" maxLength={15} defaultValue={a.gstin} autoComplete="off" optional />
  </Form>;
}

type Contact = { email: string; phone: string; emailVerified: boolean; phoneVerified: boolean; canEmail: boolean; canText: boolean };
export function VerifyContact({ contact: c, done }: { contact: Contact; done: () => void }) {
  const [sent, setSent] = useState<{ channel: "Email" | "Phone"; message: string; developmentCode: string | null }>();
  const [busy, setBusy] = useState(""), [error, setError] = useState("");
  async function ask(channel: "Email" | "Phone") {
    setBusy(channel); setError("");
    try { setSent({ channel, ...(await send<{ message: string; developmentCode: string | null }>("POST", "setup/contact/code", { channel })) }); } catch (e) { setError((e as Error).message); } finally { setBusy(""); }
  }
  const way = (channel: "Email" | "Phone", value: string, verified: boolean, can: boolean) => <li><span>{value || (channel === "Email" ? "No email address" : "No mobile number")}</span>{verified ? <Badge tone="good">Confirmed</Badge> : can && value ? <Button busy={busy === channel} onClick={() => void ask(channel)}>{channel === "Email" ? "Email me a code" : "Text me a code"}</Button> : <small>{can ? "Add it above first" : "Codes cannot be sent this way yet"}</small>}</li>;
  return <>
    <ul className="queue">{way("Email", c.email, c.emailVerified, c.canEmail)}{way("Phone", c.phone, c.phoneVerified, c.canText)}</ul>
    {error && <Alert>{error}</Alert>}
    {sent && <><Notice>{sent.message}</Notice>{sent.developmentCode && <p className="dev-code">Development mode, no SMS is sent. Code: <strong>{sent.developmentCode}</strong></p>}
      <Form submit="Confirm" onSubmit={async (v) => { await send("POST", "setup/contact/confirm", { channel: sent.channel, code: v.code }); setSent(undefined); done(); }}><TextField label="6 digit code" name="code" inputMode="numeric" autoComplete="one-time-code" pattern="[0-9]{6}" maxLength={6} autoFocus /></Form></>}
  </>;
}

export default function AccountPage() {
  const account = useResource<Account>("account"), setup = useResource<{ contact: Contact }>("setup");
  const { reload: reloadState } = useAccount();
  const [failed, setFailed] = useState(""), [busy, setBusy] = useState(false);
  const toast = useToast();
  return <>
    <PageHeader title="Account" sub="Your business details, contact checks and your own copy of the records." />
    <Remote resource={account} rows={6}>{(a) => <>
      <Card title="Business details" action={<span><Badge tone={a.verification === "Verified" ? "good" : "neutral"}>{a.verification === "Verified" ? "Verified business" : "Not verified"}</Badge><small className="quiet">{a.id}</small></span>}>
        <BusinessForm key={a.email + a.name} account={a} saved={() => { toast("Business details saved"); account.reload(); setup.reload(); reloadState(); }} /></Card>
      <div className="grid two">
        <Card title="Confirm your contact details"><Remote resource={setup} rows={2}>{(s) => <VerifyContact contact={s.contact} done={() => { toast("Confirmed"); setup.reload(); }} />}</Remote></Card>
        <Card title="Let NestStay support look at your records">
          {a.supportAccess ? <><Notice>{`Support can read your records until ${moment(a.supportAccess.expiresAt)}. Reason: ${a.supportAccess.reason}`}</Notice><Button variant="danger" onClick={async () => { await send("DELETE", "account/support-access"); toast("Access ended"); account.reload(); }}>End access now</Button></> : <>
            <p>Nobody at NestStay can open your residents, rent or imports unless you allow it here. Each look is written in your audit log, and access ends by itself. They cannot change anything or sign in as you.</p>
            <Form submit="Allow access" plain onSubmit={async (v) => { await send("POST", "account/support-access", { hours: Number(v.hours), reason: v.reason }); toast("Access allowed"); account.reload(); }}><SelectField label="For" name="hours" defaultValue="24" options={[{ value: 4, label: "4 hours" }, { value: 24, label: "1 day" }, { value: 72, label: "3 days" }]} /><TextField label="Reason" name="reason" maxLength={300} placeholder="Ticket number or what to look at" /></Form></>}
        </Card>
        <Card title="Your own copy"><p>Properties, residents, invoices, receipts and the rest as spreadsheets in one file. You can download it whatever the state of your plan.</p>{failed && <Alert>{failed}</Alert>}<Button busy={busy} onClick={() => { setBusy(true); setFailed(""); download("account/export", "NestStay-records.zip").catch((e) => setFailed(e.message)).finally(() => setBusy(false)); }}>Download my records</Button></Card>
        <Card title="Recommend NestStay"><p>Share this link with another property owner. It tells us who sent them. There is no reward at the moment.</p><div className="result-link"><code>{`${location.origin}/#start&ref=${a.referralCode}`}</code><CopyLink url={`${location.origin}/#start&ref=${a.referralCode}`} /></div>
          {a.referrals.length ? <ul className="queue">{a.referrals.map((r) => <li key={r.id}><span>Registered {day(r.createdAt)}</span><Badge tone={r.status === "Qualified" ? "good" : "neutral"}>{r.status === "Qualified" ? "Became a customer" : "Registered"}</Badge></li>)}</ul> : <p className="quiet">Nobody has registered with your link yet.</p>}</Card>
      </div>
    </>}</Remote>
  </>;
}
