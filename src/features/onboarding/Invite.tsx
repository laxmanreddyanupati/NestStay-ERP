import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { moment, today } from "../../lib/format";
import { Button, CheckField, Dialog, Form, Notice, SelectField, TextField } from "../../ui";
import Qr from "../../ui/Qr";
import { CopyLink } from "../stays/common";

export type Link = { id: number; link: string; expiresAt: string; emailSent: boolean; whatsAppSent?: boolean };
const DAYS = [{ value: 2, label: "2 days" }, { value: 7, label: "7 days" }, { value: 14, label: "14 days" }, { value: 30, label: "30 days" }];

export function LinkResult({ result, name, close }: { result: Link; name: string; close: () => void }) {
  return (
    <div className="result-link">
      <Notice>{result.emailSent || result.whatsAppSent ? `The link was sent to ${name} by ${[result.emailSent && "email", result.whatsAppSent && "WhatsApp"].filter(Boolean).join(" and ")}.` : `Share this link or code with ${name}.`} It works until {moment(result.expiresAt)}.</Notice>
      <Qr value={result.link} label={`QR code that opens the registration form for ${name}`} />
      <code>{result.link}</code>
      <div className="actions"><CopyLink url={result.link} /><Button onClick={close}>Done</Button></div>
      <p className="quiet">Anyone with this link can fill in the form, so send it only to {name}. It is not shown again, but you can create a new one.</p>
    </div>
  );
}

// Starts an online registration. Used from Onboarding, and from a booking with its details filled in.
export function Invite({ from = {}, close }: { from?: { bookingId?: number; propertyId?: number | null; name?: string; phone?: string; email?: string | null; joiningOn?: string | null }; close: () => void }) {
  const { properties, propertyId, changed } = useWorkspace();
  const [result, setResult] = useState<Link & { name: string }>();
  return (
    <Dialog id="invite" title={result ? "Registration link ready" : "Invite someone to register"} onClose={close}>
      {result ? <LinkResult result={result} name={result.name} close={close} /> : <>
        <p>They fill in their details and add their documents on their own phone. You review everything before they get a bed.</p>
        <Form submit="Create link" onCancel={close} onSubmit={async (v) => { setResult({ ...(await send<Link>("POST", "onboarding", { propertyId: Number(v.propertyId), name: v.name, phone: v.phone || null, email: v.email || null, joiningOn: v.joiningOn || null, bookingId: from.bookingId ?? null, days: Number(v.days), whatsAppConsent: !!v.whatsApp })), name: v.name }); changed(); }}>
          <TextField label="Name" name="name" maxLength={150} defaultValue={from.name} />
          <SelectField label="Property" name="propertyId" placeholder="Select…" defaultValue={from.propertyId ?? propertyId ?? (properties.length === 1 ? properties[0].id : "")} options={properties.map((p) => ({ value: p.id, label: p.name }))} />
          <TextField label="Phone" name="phone" type="tel" maxLength={30} defaultValue={from.phone} optional />
          <TextField label="Email" name="email" type="email" defaultValue={from.email ?? ""} hint="The link is emailed when email is set up" optional />
          <TextField label="Expected joining date" name="joiningOn" type="date" min={today()} defaultValue={from.joiningOn && from.joiningOn >= today() ? from.joiningOn : ""} optional />
          <SelectField label="Link works for" name="days" options={DAYS} defaultValue={7} />
          <div className="wide"><CheckField label="Send it by WhatsApp too" name="whatsApp" hint="Only if they have agreed to this. Used when WhatsApp is connected" /></div>
        </Form>
      </>}
    </Dialog>
  );
}
