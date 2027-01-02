import { useEffect, useState } from "react";
import { openSecret } from "../../lib/api";
import { day, moment, today } from "../../lib/format";
import { Alert, Badge, Card, CheckField, Details, Form, Notice, SelectField, Skeleton, TextField } from "../../ui";

type Info = {
  property: { name: string; location: string; gender: string; checkInTime: string; checkOutTime: string; noticeDays: number; depositPolicy: string; visitorPolicy: string; houseRules: string; phone: string };
  status: string; editable: boolean; reviewNote: string; expiresAt: string; submittedAt: string | null;
  details: Record<"name" | "phone" | "email" | "address" | "occupation" | "organization" | "emergencyName" | "emergencyPhone" | "guardianName" | "guardianPhone" | "roomPreference", string> & { dateOfBirth: string | null; joiningOn: string | null } | null;
  roomOptions: string[]; kinds: { type: string; label: string; required: boolean }[] | null; documents: { documentType: string; fileName: string; status: string; note: string }[];
};
const FLOW: [string, string][] = [["Submitted", "Sent in"], ["Under review", "Documents checked"], ["Approved", "Approved"], ["Bed allocated", "Bed ready"], ["Checked in", "Moved in"]];

export default function JoinPage({ value: token }: { value: string }) {
  const secret = { header: "X-Registration-Token", token };
  const [info, setInfo] = useState<Info>();
  const [error, setError] = useState("");
  const [step, setStep] = useState(0), [begun, setBegun] = useState(false);
  useEffect(() => { openSecret<Info>("public/registration", { header: "X-Registration-Token", token }).then(setInfo).catch((e) => setError(e.message)); }, [token]);
  if (error) return <main className="join"><h1>This link cannot be opened</h1><Alert>{error}</Alert></main>;
  if (!info) return <main className="join"><Skeleton label="Opening your registration…" /></main>;
  const { property: p, details: d } = info;
  const missing = (info.kinds ?? []).filter((k) => k.required && !info.documents.some((x) => x.documentType === k.type && x.status !== "Rejected"));
  const replace = info.documents.some((x) => x.status === "Rejected");
  return (
    <main className="join">
      <header><span className="brand-mark" aria-hidden="true">{p.name[0]}</span><div><h1>{info.editable ? `Register at ${p.name}` : p.name}</h1><p className="quiet">{p.location}</p></div></header>
      {!info.editable ? <Progress info={info} /> : <>
        {info.reviewNote && <Alert>{p.name} asked for a change: {info.reviewNote}</Alert>}
        <ol className="steps" aria-label="Progress">{["Your documents", "Your details"].map((s, i) => <li key={s} data-done={i <= step} aria-current={i === step ? "step" : undefined}>{s}</li>)}</ol>
        {step === 0 && <Card title="Your documents">
          <p>Take a clear photo, or choose a file. JPG, PNG or PDF, up to 10 MB each. Only the property's managers can open them.</p>
          <ul className="uploads">{(info.kinds ?? []).map((k) => <Upload key={k.type} kind={k} done={info.documents.find((x) => x.documentType === k.type)} send={async (file) => { const form = new FormData(); form.append("documentType", k.type); form.append("file", file); setInfo(await openSecret<Info>("public/registration/documents", secret, form)); }} />)}</ul>
          <button type="button" className="btn primary" disabled={missing.length > 0 || replace} onClick={() => { setStep(1); setBegun(true); window.scrollTo(0, 0); }}>Continue</button>
          {(missing.length > 0 || replace) && <p className="quiet" aria-live="polite">{missing.length ? `Still needed: ${missing.map((k) => k.label.toLowerCase()).join(", ")}.` : "Replace the document that was turned down."}</p>}
        </Card>}
        {/* Hidden and not removed, so that going back to the documents keeps what was typed. */}
        {begun && <div hidden={step === 0}><Card title="Your details">
          <Form submit="Send registration" cancel="Back" onCancel={() => setStep(0)} onSubmit={async (v) => { setInfo(await openSecret<Info>("public/registration", secret, { ...v, dateOfBirth: v.dateOfBirth || null, policyAccepted: v.policyAccepted === "on" })); window.scrollTo(0, 0); }}>
            <TextField label="Full name" name="name" autoComplete="name" maxLength={150} defaultValue={d?.name} />
            <TextField label="Mobile number" name="phone" type="tel" autoComplete="tel" maxLength={30} defaultValue={d?.phone} />
            <TextField label="Email" name="email" type="email" autoComplete="email" defaultValue={d?.email} optional />
            <TextField label="Date of birth" name="dateOfBirth" type="date" max={today()} autoComplete="bday" defaultValue={d?.dateOfBirth ?? ""} hint="Needed only if you are under 18" optional />
            <TextField label="Permanent address" name="address" autoComplete="street-address" maxLength={500} defaultValue={d?.address} wide />
            <TextField label="Occupation" name="occupation" maxLength={60} defaultValue={d?.occupation} placeholder="Student, engineer…" optional />
            <TextField label="College or employer" name="organization" autoComplete="organization" maxLength={200} defaultValue={d?.organization} optional />
            <TextField label="Emergency contact name" name="emergencyName" maxLength={150} defaultValue={d?.emergencyName} />
            <TextField label="Emergency contact number" name="emergencyPhone" type="tel" maxLength={30} defaultValue={d?.emergencyPhone} />
            <TextField label="Parent or guardian" name="guardianName" maxLength={150} defaultValue={d?.guardianName} hint="Needed if you are under 18" optional />
            <TextField label="Guardian's number" name="guardianPhone" type="tel" maxLength={30} defaultValue={d?.guardianPhone} optional />
            <TextField label="Joining date" name="joiningOn" type="date" min={today()} defaultValue={d?.joiningOn ?? ""} />
            <SelectField label="Room type" name="roomPreference" placeholder="No preference" options={info.roomOptions} defaultValue={d?.roomPreference ?? ""} optional />
            <div className="wide stack"><h3>{p.name}'s policies</h3><Details items={[["Notice period", `${p.noticeDays} days`], ["Deposit", p.depositPolicy], ["Visitors", p.visitorPolicy], ["Check-in and check-out", p.checkInTime && p.checkOutTime ? `${p.checkInTime} and ${p.checkOutTime}` : ""]]} />{p.houseRules && <p className="prose">{p.houseRules}</p>}</div>
            <CheckField label="I have read and accept these policies" name="policyAccepted" required />
          </Form>
        </Card></div>}
        <p className="quiet">This link is only for you and works until {moment(info.expiresAt)}.</p>
      </>}
    </main>
  );
}

function Upload({ kind, done, send }: { kind: { type: string; label: string; required: boolean }; done?: { fileName: string; status: string; note: string }; send: (file: File) => Promise<void> }) {
  const [state, setState] = useState({ busy: false, error: "" });
  return <li>
    <div><strong>{kind.label}</strong>{!kind.required && <span className="optional"> (optional)</span>}<br /><small>{done ? done.status === "Rejected" ? <span className="late">Needs replacing: {done.note}</span> : <>{done.fileName} <Badge tone="good">Added</Badge></> : "Not added yet"}</small>{state.error && <p className="late" role="alert">{state.error}</p>}</div>
    <label className="btn upload-btn">{state.busy ? "Uploading…" : done ? "Replace" : "Add"}<span className="sr-only"> {kind.label}</span><input type="file" accept={kind.type === "Photo" ? "image/jpeg,image/png" : "image/jpeg,image/png,application/pdf"} disabled={state.busy} onChange={async (e) => {
      const input = e.currentTarget, file = input.files?.[0];
      if (!file) return;
      setState({ busy: true, error: "" });
      try { await send(file); setState({ busy: false, error: "" }); } catch (x) { setState({ busy: false, error: (x as Error).message }); } finally { input.value = ""; }
    }} /></label>
  </li>;
}

function Progress({ info }: { info: Info }) {
  const at = FLOW.findIndex(([s]) => s === info.status);
  if (at < 0) return <Card title="Registration closed"><p>{info.reviewNote || "This registration is no longer active."}</p><p>Questions? Call {info.property.phone || "your property"}.</p></Card>;
  return <Card title={info.status === "Submitted" ? "Thank you. Your registration has been sent." : "Your registration"}>
    <ol className="steps" aria-label="Progress">{FLOW.map(([s, label], i) => <li key={s} data-done={i <= at} aria-current={i === at ? "step" : undefined}>{label}</li>)}</ol>
    <Notice>{at >= 2 ? "You have been approved. The property will confirm your bed and joining date." : "The property is checking your details and documents. You can come back to this link to see progress."}</Notice>
    {info.submittedAt && <p className="quiet">Sent on {day(info.submittedAt)}.</p>}
  </Card>;
}
