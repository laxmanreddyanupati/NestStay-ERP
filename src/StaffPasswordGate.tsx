import { useEffect, useState, type ReactNode, type FormEvent } from "react";
import { request, changePassword } from "./api";

export default function StaffPasswordGate({ children, initialRequired }: { children: ReactNode; initialRequired?: boolean }) {
  const [required, setRequired] = useState<boolean | undefined>(initialRequired);
  const [current, setCurrent] = useState("");
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [error, setError] = useState("");
  const [saving, setSaving] = useState(false);
  useEffect(() => { if (initialRequired === undefined) request<{ mustChangePassword: boolean }>("auth/me").then(u => setRequired(u.mustChangePassword)).catch(e => setError(e.message)); }, [initialRequired]);
  async function submit(event: FormEvent) {
    event.preventDefault(); setError("");
    if (password !== confirm) { setError("Passwords do not match."); return; }
    setSaving(true);
    try { await changePassword(current, password); setRequired(false); }
    catch (e) { setError(e instanceof Error ? e.message : "Unable to change password."); }
    finally { setSaving(false); }
  }
  if (required === false) return children;
  return <main className="content"><section className="card panel">
    <h1>{required ? "Choose your password" : "Loading account"}</h1>
    {error && <p role="alert">{error}</p>}
    {required && <form onSubmit={submit}>
      <label>Temporary password<input required type="password" autoComplete="current-password" value={current} onChange={e => setCurrent(e.target.value)} /></label>
      <label>New password<input required minLength={12} type="password" autoComplete="new-password" value={password} onChange={e => setPassword(e.target.value)} /></label>
      <label>Confirm password<input required type="password" autoComplete="new-password" value={confirm} onChange={e => setConfirm(e.target.value)} /></label>
      <button disabled={saving}>{saving ? "Saving…" : "Save password"}</button>
    </form>}
  </section></main>;
}
