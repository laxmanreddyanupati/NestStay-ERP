import { useEffect, useState } from "react";
import { ApiError, clearSession, open, storeSession, type Session, type SessionUser } from "../../lib/api";
import { Button, Form, Notice, TextField } from "../../ui";

type Mode = "login" | "signup" | "signupConfirm" | "forgot" | "reset" | "activate" | "otp";
const DEMO = import.meta.env.DEV ? { Owner: ["owner@neststay.local", "NestStay@123"], Resident: ["resident@neststay.local", "Resident@123"] } : { Owner: ["", ""], Resident: ["", ""] };
const headings: Record<Mode, string> = {
  login: "Welcome to NestStay", signup: "Create your workspace", signupConfirm: "Confirm your workspace", forgot: "Forgot password?", reset: "Choose a new password", activate: "Request resident access", otp: "Sign in with your mobile",
};
const RULES = "At least 12 characters, with upper and lower case letters, a number and a symbol.";

// A reset or activation link carries its token in the address fragment. Read it once and remove it from the address bar.
const link = new URLSearchParams(location.hash.slice(1));
if (link.has("reset") || link.has("signup")) {
  clearSession();
  history.replaceState(null, "", location.pathname + location.search);
}

// From the website or a referral link: open the sign-up form and remember the plan and the code.
function starting() {
  const incoming = new URLSearchParams(location.hash.slice(1));
  if (incoming.has("start")) incoming.forEach((value, key) => link.set(key, value));
  if (incoming.has("start") || incoming.has("login")) history.replaceState(null, "", location.pathname + location.search);
  return link.has("start");
}

export default function Login({ onSignedIn, notice: initialNotice }: { onSignedIn: (user: SessionUser) => void; notice?: string }) {
  const [mode, setMode] = useState<Mode>(() => link.has("signup") ? "signupConfirm" : link.has("reset") ? "reset" : starting() ? "signup" : "login");
  const [kind, setKind] = useState<"Owner" | "Resident">("Owner");
  const [notice, setNotice] = useState(initialNotice ?? "");
  const [email, setEmail] = useState(DEMO.Owner[0]);
  const [password, setPassword] = useState(DEMO.Owner[1]);
  const [needsCode, setNeedsCode] = useState(false);
  const [otp, setOtp] = useState(false);
  const [byMobile, setByMobile] = useState(false);
  useEffect(() => { open<{ enabled: boolean }>("auth/otp/status").then((s) => { setOtp(s.enabled); setByMobile(s.enabled); }).catch(() => {}); }, []);
  useEffect(() => {
    // A confirmation link opened in the same tab changes only the fragment. Handle that
    // navigation too; links opened in a new tab are handled by the initial state above.
    const onHashChange = () => {
      const incoming = new URLSearchParams(location.hash.slice(1));
      if (incoming.has("start")) { starting(); setMode("signup"); setNotice(""); return; }
      if (!incoming.has("reset") && !incoming.has("signup")) return;
      incoming.forEach((value, key) => link.set(key, value));
      clearSession();
      history.replaceState(null, "", location.pathname + location.search);
      setMode(incoming.has("signup") ? "signupConfirm" : "reset");
      setNotice("");
    };
    window.addEventListener("hashchange", onHashChange);
    return () => window.removeEventListener("hashchange", onHashChange);
  }, []);

  function go(next: Mode, message = "") { setMode(next); setNotice(message); setNeedsCode(false); link.delete("reset"); link.delete("start"); if (next !== "signupConfirm") link.delete("signup"); }
  function choose(next: "Owner" | "Resident") { setKind(next); go("login"); [setEmail, setPassword].forEach((set, i) => set(DEMO[next][i])); }
  const matching = (values: Record<string, string>) => { if (values.password !== values.confirm) throw new Error("Passwords must match."); };

  async function signIn(values: Record<string, string>) {
    try {
      const session = await open<Session>("auth/login", { email: values.email, password: values.password, code: values.code || undefined });
      if ((kind === "Resident") !== (session.user.role === "Resident")) throw new Error(`This account uses the ${session.user.role === "Resident" ? "resident" : "owner and staff"} sign-in. Choose the matching option above.`);
      storeSession(session);
      onSignedIn(session.user);
    } catch (e) {
      if (e instanceof ApiError && e.mfaRequired) setNeedsCode(true);
      else if (e instanceof ApiError && e.status === 401 && e.message === "Invalid credentials") throw new Error("Check your email and password. If you changed your temporary password, use your new password.");
      throw e;
    }
  }

  return (
    <main className="login">
      <div className="login-card">
        <span className="brand-mark" aria-hidden="true">N</span>
        <h1>{headings[mode]}</h1>
        {["login", "otp", "activate"].includes(mode) && (
          <div className="segmented" role="group" aria-label="Login type">
            <button type="button" aria-pressed={kind === "Owner"} onClick={() => choose("Owner")}>PG Owner / Staff Login</button>
            <button type="button" aria-pressed={kind === "Resident"} onClick={() => choose("Resident")}>Resident Login</button>
          </div>
        )}
        {notice && <Notice>{notice}</Notice>}

        {mode === "login" && <>
          {kind === "Resident" && otp && <><Button variant="primary" className="wide-btn" onClick={() => go("otp")}>Sign in with mobile OTP</Button><p>Use the mobile number your property has for you. No email or password is needed.</p><h2>Or use email</h2></>}
          <p>{kind === "Resident" ? "Your PG owner will email your login details. You choose a new password on your first visit." : "Sign in to manage your properties."}</p>
          <Form key={kind} submit="Sign in" onSubmit={signIn}>
            <TextField label="Email" name="email" type="email" autoComplete="username" value={email} onChange={(e) => { setEmail(e.target.value); setNeedsCode(false); }} wide />
            <TextField label="Password" name="password" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} wide />
            {needsCode && <TextField label="Authenticator or recovery code" name="code" autoComplete="one-time-code" maxLength={40} autoFocus wide />}
          </Form>
        </>}

        {mode === "otp" && <MobileCode onSignedIn={onSignedIn} />}

        {mode === "signup" && (
          <Form submit="Sign up" onSubmit={async (v) => {
            matching(v);
            const response = await open<{ message?: string }>("auth/signup", { name: v.name, workspace: v.workspace, email: v.email, password: v.password, phone: v.phone || undefined, plan: link.get("plan") || undefined, referral: v.referral?.trim() || undefined });
            setEmail(v.email);
            setPassword("");
            go("login", response?.message ?? "Workspace created. Sign in with your new password.");
          }}>
            {link.get("plan") && link.get("plan") !== "trial" && <p className="wide">Your free trial starts first. We remember the plan you chose, and you can confirm it during setup.</p>}
            <TextField label="Full name" name="name" autoComplete="name" maxLength={100} wide />
            <TextField label="PG or business name" name="workspace" autoComplete="organization" maxLength={100} wide />
            <TextField label="Email" name="email" type="email" autoComplete="email" wide />
            <TextField label="Mobile number" name="phone" type="tel" autoComplete="tel" maxLength={30} optional wide />
            <TextField label="Password" name="password" type="password" autoComplete="new-password" hint={RULES} minLength={12} wide />
            <TextField label="Confirm password" name="confirm" type="password" autoComplete="new-password" wide />
            <details className="wide" open={link.has("ref")}><summary>I have a referral code</summary><TextField label="Referral code" name="referral" maxLength={16} autoComplete="off" defaultValue={link.get("ref") ?? ""} optional /></details>
          </Form>
        )}

        {mode === "signupConfirm" && (
          <Form submit="Confirm workspace" onSubmit={async (v) => {
            matching(v);
            await open("auth/signup/confirm", { token: link.get("signup"), password: v.password });
            setPassword("");
            go("login", "Workspace created. Sign in with your new password.");
          }}>
            <p>Confirm your email address to open the workspace requested from NestStay.</p>
            <TextField label="Password" name="password" type="password" autoComplete="new-password" hint={RULES} minLength={12} wide />
            <TextField label="Confirm password" name="confirm" type="password" autoComplete="new-password" wide />
          </Form>
        )}

        {mode === "forgot" && <>
          <p>Enter your account email to request a password reset link.</p>
          <Form submit="Send reset link" onSubmit={async (v) => {
            await open("auth/forgot-password", { email: v.email });
            setNotice("If an account matches, check your inbox and spam folder for a link valid for 30 minutes.");
          }}><TextField label="Email" name="email" type="email" autoComplete="email" wide /></Form>
        </>}

        {mode === "activate" && <>
          <p>{byMobile ? "Enter the mobile number your property has on record. Once the owner approves, sign in with a code sent to it." : "Enter the email address your property has on record. The owner approves your request, then you receive a link to choose a password."}</p>
          <Form key={String(byMobile)} submit="Request access" onSubmit={async (v) => { const r = await open<{ message: string }>("auth/resident-activation/request", byMobile ? { phone: v.phone } : { email: v.email }); go("login", r.message); }}>
            {byMobile ? <TextField label="Mobile number" name="phone" type="tel" inputMode="tel" autoComplete="tel" maxLength={20} wide /> : <TextField label="Email" name="email" type="email" autoComplete="email" wide />}
          </Form>
          {otp && <Button variant="link" onClick={() => setByMobile(!byMobile)}>{byMobile ? "Use my email instead" : "Use my mobile number instead"}</Button>}
        </>}

        {mode === "reset" && (
          <Form submit="Save password" onSubmit={async (v) => {
            matching(v);
            const account = await open<{ email: string; role: string }>("auth/reset-password", { id: Number(link.get("id")), token: link.get("reset"), password: v.password });
            setKind(account.role === "Resident" ? "Resident" : "Owner");
            setEmail(account.email);
            setPassword("");
            go("login", "Password saved. Sign in with your new password.");
          }}>
            <TextField label="New password" name="password" type="password" autoComplete="new-password" hint={RULES} minLength={12} wide />
            <TextField label="Confirm password" name="confirm" type="password" autoComplete="new-password" wide />
          </Form>
        )}

        <div className="login-links">
          {mode !== "login" && <Button variant="link" onClick={() => go("login")}>Back to sign in</Button>}
          {mode === "login" && kind === "Owner" && <Button variant="link" onClick={() => go("signup")}>Sign up as PG owner</Button>}
          {mode === "login" && kind === "Resident" && <Button variant="link" onClick={() => go("activate")}>Request access</Button>}
          {mode === "login" && <Button variant="link" onClick={() => go("forgot")}>Forgot password?</Button>}
          {kind === "Owner" && (mode === "login" || mode === "signup") && <a href="#/welcome">About NestStay and plans</a>}
        </div>
        {import.meta.env.DEV && mode === "login" && <small className="demo">Demo: {DEMO[kind].join(" / ")}</small>}
      </div>
    </main>
  );
}

function MobileCode({ onSignedIn }: { onSignedIn: (user: SessionUser) => void }) {
  const [sent, setSent] = useState<{ phone: string; message: string; developmentCode: string | null }>();
  if (!sent) return (
    <Form submit="Send code" onSubmit={async (v) => setSent({ phone: v.phone, ...(await open<{ message: string; developmentCode: string | null }>("auth/otp/request", { phone: v.phone })) })}>
      <TextField label="Mobile number" name="phone" type="tel" inputMode="tel" autoComplete="tel" maxLength={20} wide />
    </Form>
  );
  return <>
    <Notice>{sent.message}</Notice>
    {sent.developmentCode && <p className="dev-code">Development mode, no SMS is sent. Code: <strong>{sent.developmentCode}</strong></p>}
    <Form key={sent.phone} submit="Verify and sign in" cancel="Change number" onCancel={() => setSent(undefined)} onSubmit={async (v) => {
      const session = await open<Session>("auth/otp/verify", { phone: sent.phone, code: v.code });
      storeSession(session);
      onSignedIn(session.user);
    }}><TextField label="6 digit code" name="code" inputMode="numeric" autoComplete="one-time-code" pattern="[0-9]{6}" maxLength={6} autoFocus wide /></Form>
  </>;
}
