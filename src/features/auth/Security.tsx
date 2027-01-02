import qrcode from "qrcode-generator";
import { useMemo, useState } from "react";
import { send, type SessionUser } from "../../lib/api";
import { useResource } from "../../lib/hooks";
import { Badge, Button, Card, Form, PageHeader, Remote, TextField, useToast } from "../../ui";

export default function Security({ mfa = true }: { mfa?: boolean }) {
  const me = useResource<SessionUser>("auth/me");
  const toast = useToast();
  return (
    <>
      <PageHeader title="Security" sub="Your password, sign-in verification and signed-in devices." />
      <div className="grid two">
        <Card title="Password">{me.data?.hasPassword === false ? <p>You sign in with a code sent to your mobile number, so there is no password to remember. Change the number under My Profile.</p> :
          <Form submit="Change password" onSubmit={async (v) => {
            if (v.next !== v.confirm) throw new Error("Passwords do not match.");
            await send("POST", "auth/change-password", { currentPassword: v.current, newPassword: v.next });
            toast("Password changed. Other devices have been signed out.");
          }}>
            <TextField label="Current password" name="current" type="password" autoComplete="current-password" wide />
            <TextField label="New password" name="next" type="password" autoComplete="new-password" minLength={12} hint="At least 12 characters, with upper and lower case letters, a number and a symbol." wide />
            <TextField label="Confirm new password" name="confirm" type="password" autoComplete="new-password" wide />
          </Form>}
        </Card>
        {mfa && <Remote resource={me} rows={2}>{(user) => <TwoStep key={String(user.twoFactorEnabled)} on={!!user.twoFactorEnabled} email={user.email ?? ""} changed={me.reload} />}</Remote>}
        <Card title="Signed-in devices">
          <p>Sign out everywhere except this device. Use this if you lost a phone or used a shared computer.</p>
          <Form submit="Sign out other devices" onSubmit={async () => { const r = await send<{ ended: number }>("POST", "auth/logout-others"); toast(r.ended ? "Other devices have been signed out." : "No other devices were signed in."); }} />
        </Card>
      </div>
    </>
  );
}

export function TwoStep({ on, email, changed }: { on: boolean; email: string; changed: () => void }) {
  const [setup, setSetup] = useState<{ key: string; uri: string }>();
  const [codes, setCodes] = useState<string[]>();
  const [mode, setMode] = useState<"codes" | "off">();
  const image = useMemo(() => {
    if (!setup) return "";
    const code = qrcode(0, "M");
    code.addData(setup.uri);
    code.make();
    return code.createDataURL(5, 8);
  }, [setup]);
  const password = <TextField label="Your password" name="password" type="password" autoComplete="current-password" wide />;

  if (codes) return (
    <Card title="Save your recovery codes" className="highlight">
      <p>Each code signs you in once if you lose your authenticator. They are not shown again.</p>
      <ul className="codes">{codes.map((c) => <li key={c}><code>{c}</code></li>)}</ul>
      <Button variant="primary" onClick={() => { setCodes(undefined); changed(); }}>I have saved them</Button>
    </Card>
  );
  return (
    <Card title="Two-step verification" action={<Badge tone={on ? "good" : "warn"}>{on ? "On" : "Off"}</Badge>}>
      <p>Asks for a code from an authenticator app each time you sign in, so a stolen password is not enough.</p>
      {!on && !setup && <Form submit="Set up authenticator" onSubmit={async (v) => setSetup(await send("POST", "auth/mfa/setup", v))}>{password}</Form>}
      {!on && setup && <>
        <p>Scan this with your authenticator app, or enter the key by hand.</p>
        <img className="qr" src={image} alt={`QR code to add ${email} to an authenticator app`} />
        <code className="setup-key">{setup.key}</code>
        <Form submit="Turn on" onCancel={() => setSetup(undefined)} onSubmit={async (v) => setCodes((await send<{ recoveryCodes: string[] }>("POST", "auth/mfa/enable", v)).recoveryCodes)}>
          <TextField label="6 digit code" name="code" inputMode="numeric" autoComplete="one-time-code" maxLength={7} wide />
        </Form>
      </>}
      {on && !mode && <div className="actions"><Button onClick={() => setMode("codes")}>New recovery codes</Button><Button variant="danger" onClick={() => setMode("off")}>Turn off</Button></div>}
      {on && mode === "codes" && <Form submit="Create new codes" onCancel={() => setMode(undefined)} onSubmit={async (v) => setCodes((await send<{ recoveryCodes: string[] }>("POST", "auth/mfa/recovery-codes", v)).recoveryCodes)}>{password}</Form>}
      {on && mode === "off" && <Form submit="Turn off two-step verification" danger onCancel={() => setMode(undefined)} onSubmit={async (v) => { await send("POST", "auth/mfa/disable", v); changed(); }}>{password}</Form>}
    </Card>
  );
}
