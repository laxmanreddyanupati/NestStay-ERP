import { useEffect, useState } from "react";
import { request } from "./api";

type Manager = { id: number; name: string; email: string; role: string; enabled: boolean; propertyIds: number[] };
type Property = { id: number; name: string; isArchived: boolean };
export default function StaffAccess() {
  const [managers, setManagers] = useState<Manager[]>([]);
  const [properties, setProperties] = useState<Property[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const [saving, setSaving] = useState<number>();
  const [creating, setCreating] = useState(false);
  const [permissions, setPermissions] = useState<Record<string, string[]>>({});
  useEffect(() => { request<Record<string,string[]>>("staff-access/permissions").then(setPermissions).catch(e=>setError(e.message)); }, []);
  useEffect(() => {
    Promise.all([request<Manager[]>("staff-access"), request<Property[]>("properties")])
      .then(([people, branches]) => { setManagers(people); setProperties(branches.filter(p => !p.isArchived)); })
      .catch(e => setError(e.message)).finally(() => setLoading(false));
  }, []);
  async function save(manager: Manager) {
    setSaving(manager.id); setError(""); setMessage("");
    try {
      await request(`staff-access/${manager.id}/properties`, "PUT", manager.propertyIds);
      await request(`staff-access/${manager.id}/access`, "PUT", { role: manager.role, enabled: manager.enabled });
      setMessage(`Property access updated for ${manager.name || manager.email}.`);
    } catch (e) { setError(e instanceof Error ? e.message : "Unable to save access."); }
    finally { setSaving(undefined); }
  }
  return <section className="card panel">
    <h1>Staff property access</h1>
    <p>Staff can access only their assigned properties. Removing all assignments removes property access immediately.</p>
    {loading && <p role="status">Loading assignments…</p>}
    {error && <p role="alert">{error}</p>}
    {message && <p role="status">{message}</p>}
    {!loading && !error && managers.length === 0 && <p>No staff accounts are registered in this workspace.</p>}
    <form onSubmit={async event => {
      event.preventDefault(); const form = event.currentTarget; const values = new FormData(form);
      setCreating(true); setError(""); setMessage("");
      try {
        const manager = await request<Manager>("staff-access", "POST", Object.fromEntries(values));
        setManagers(current => [...current, manager]); form.reset();
        setMessage("Staff account created. Assign properties below and share the temporary password privately.");
      } catch (e) { setError(e instanceof Error ? e.message : "Unable to create manager."); }
      finally { setCreating(false); }
    }}>
      <h2>Add staff account</h2>
      <label>Name<input name="name" required maxLength={100} /></label>
      <label>Email<input name="email" type="email" required maxLength={256} /></label>
      <label>Role<select name="role" defaultValue="Manager">{Object.keys(permissions).map(role=><option key={role}>{role}</option>)}</select></label>
      <label>Temporary password<input name="temporaryPassword" type="password" autoComplete="new-password" required minLength={12} maxLength={256} /></label>
      <button disabled={creating}>{creating ? "Creating…" : "Create staff account"}</button>
    </form>
    {managers.map(manager => <fieldset key={manager.id} disabled={saving !== undefined}>
      <legend>{manager.name || manager.email}</legend>
      <p>{manager.email}</p>
      <label>Role<select value={manager.role} onChange={e=>setManagers(current=>current.map(p=>p.id===manager.id?{...p,role:e.target.value}:p))}>{Object.keys(permissions).map(role=><option key={role}>{role}</option>)}</select></label>
      <p>Can manage {permissions[manager.role]?.join(", ")}. Other operational modules are denied. Staff can read published notices.</p>
      <label><input type="checkbox" checked={manager.enabled} onChange={e=>setManagers(current=>current.map(p=>p.id===manager.id?{...p,enabled:e.target.checked}:p))} />Account enabled</label>
      {properties.map(property => <label key={property.id}>
        <input type="checkbox" checked={manager.propertyIds.includes(property.id)} onChange={event => {
          setManagers(current => current.map(person => person.id !== manager.id ? person : {
            ...person, propertyIds: event.target.checked ? [...person.propertyIds, property.id] : person.propertyIds.filter(id => id !== property.id),
          }));
        }} /> {property.name}
      </label>)}
      <button onClick={() => save(manager)}>{saving === manager.id ? "Saving…" : "Save property access"}</button>
    </fieldset>)}
  </section>;
}
