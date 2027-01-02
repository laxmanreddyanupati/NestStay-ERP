import { useState, type ReactNode } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send, type Paged } from "../../lib/api";
import { day, moment, roleName, title } from "../../lib/format";
import { useDebounced, useReloadOn, useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, Confirm, EmptyState, Form, PageHeader, Remote, SelectField, Stat, Stats, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";

type Staff = { id: number; name: string; email: string; role: string; enabled: boolean; twoFactorEnabled: boolean; propertyIds: number[]; limits: { propertyId: number; modules: string }[] };

export function StaffAccessPage() {
  const [text, setText] = useState("");
  const [page, setPage] = useState(1);
  const search = useDebounced(text.trim());
  const staff = useResource<Paged<Staff>>("staff-access" + query({ page, pageSize: 10, search }));
  const permissions = useResource<Record<string, string[]>>("staff-access/permissions");
  const toast = useToast();
  const roles = Object.keys(permissions.data ?? {}).map((r) => ({ value: r, label: roleName(r) }));
  return (
    <>
      <PageHeader title="Staff access" sub="Each account sees only its assigned properties and the modules for its role." />
      <Card title="Add staff account">
        <Remote resource={permissions} rows={2}>{() => <Form submit="Create staff account" onSubmit={async (v) => { await send("POST", "staff-access", v); toast("Staff account created. Assign properties below and share the temporary password privately."); staff.reload(); }}>
          <TextField label="Name" name="name" maxLength={100} autoComplete="off" />
          <TextField label="Email" name="email" type="email" maxLength={256} autoComplete="off" />
          <SelectField label="Role" name="role" options={roles} />
          <TextField label="Temporary password" name="temporaryPassword" type="password" autoComplete="new-password" minLength={12} hint="They must replace it at first sign-in" />
        </Form>}</Remote>
      </Card>
      <div className="filters"><input type="search" aria-label="Search staff" placeholder="Search staff" value={text} onChange={(e) => { setText(e.target.value); setPage(1); }} /></div>
      <Remote resource={staff}>{(list) => <>
        {!list.total && <EmptyState icon="users" title={search ? "Nobody matches this search" : "No staff accounts yet"} />}
        <div className="grid two">{list.items.map((s) => <StaffCard key={s.id + s.role + s.enabled + s.twoFactorEnabled} staff={s} roles={roles} modules={permissions.data ?? {}} reload={staff.reload} />)}</div>
        {list.total > list.pageSize && <div className="pager"><span>{`Page ${page} of ${Math.ceil(list.total / list.pageSize)}`}</span><Button disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button><Button disabled={page * list.pageSize >= list.total} onClick={() => setPage(page + 1)}>Next</Button></div>}
      </>}</Remote>
    </>
  );
}

function StaffCard({ staff, roles, modules, reload }: { staff: Staff; roles: { value: string; label: string }[]; modules: Record<string, string[]>; reload: () => void }) {
  const { properties } = useWorkspace();
  const [role, setRole] = useState(staff.role);
  const [enabled, setEnabled] = useState(staff.enabled);
  const [resetting, setResetting] = useState(false);
  const toast = useToast();
  return (
    <Card title={staff.name || staff.email} action={<Badge>{staff.enabled ? "Enabled" : "Disabled"}</Badge>}>
      <p className="quiet">{staff.email}</p>
      <Form submit="Save property access" onSubmit={async (_, form) => {
        await send("PUT", `staff-access/${staff.id}/properties`, form.getAll("property").map(Number));
        // Changing the role or switching the account off signs the person out, so only do it when it changed.
        if (role !== staff.role || enabled !== staff.enabled) await send("PUT", `staff-access/${staff.id}/access`, { role, enabled });
        toast(`Property access updated for ${staff.name || staff.email}.`);
        reload();
      }}>
        <SelectField label="Role" name="role" options={roles} value={role} onChange={(e) => setRole(e.target.value)} hint={`Manages ${modules[role]?.map(title).join(", ").toLowerCase() ?? "nothing"}`} wide />
        <CheckField label="Account enabled" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} hint="Turning this off signs them out at once" />
        <fieldset className="checks wide"><legend>Assigned properties</legend>{properties.length ? properties.map((p) => <CheckField key={p.id} label={p.name} name="property" value={p.id} defaultChecked={staff.propertyIds.includes(p.id)} />) : <p className="quiet">Add a property first.</p>}</fieldset>
      </Form>
      {staff.propertyIds.length > 0 && <ModuleLimits staff={staff} modules={modules[staff.role] ?? []} reload={reload} />}
      {staff.twoFactorEnabled && <Button variant="link" onClick={() => setResetting(true)}>Reset two-step verification</Button>}
      {resetting && <Confirm title={`Reset two-step verification for ${staff.name}?`} submit="Reset" onClose={() => setResetting(false)} onConfirm={async () => { await send("POST", `staff-access/${staff.id}/reset-mfa`); setResetting(false); toast("Two-step verification reset. They have been signed out."); reload(); }}>Do this only if you have confirmed who is asking. They will be able to sign in with just their password.</Confirm>}
    </Card>
  );
}

// What this person may use at each property. Everything for their role, unless some modules are unticked.
function ModuleLimits({ staff, modules, reload }: { staff: Staff; modules: string[]; reload: () => void }) {
  const { properties } = useWorkspace();
  const toast = useToast();
  return <details><summary>Limit modules at a property{staff.limits.length > 0 && ` (${staff.limits.length} limited)`}</summary>{properties.filter((p) => staff.propertyIds.includes(p.id)).map((p) => {
    const limit = staff.limits.find((l) => l.propertyId === p.id)?.modules.split(",");
    return <Form key={p.id + (limit?.join() ?? "")} submit={`Save for ${p.name}`} onSubmit={async (_, form) => { const chosen = form.getAll("module").map(String); if (!chosen.length) throw new Error("Keep at least one module, or remove the property."); await send("PUT", `staff-access/${staff.id}/properties/${p.id}/modules`, chosen); toast(`Modules saved for ${p.name}`); reload(); }}>
      <fieldset className="checks wide"><legend>{p.name}</legend>{modules.map((m) => <CheckField key={m} label={title(m)} name="module" value={m} defaultChecked={!limit || limit.includes(m)} />)}</fieldset></Form>;
  })}</details>;
}

type Approval = { method: string; email: string; emailSent: boolean; activationLink: string | null; expiresInMinutes: number };
export function ActivationPage() {
  const { revision, changed } = useWorkspace();
  const [approved, setApproved] = useState<Approval>();
  const [task, setTask] = useState<{ kind: "approve" | "reject"; row: Row }>();
  const toast = useToast();
  return (
    <>
      <PageHeader title="Account activation" sub="Residents who asked for portal access with the mobile number or email address you hold for them." />
      {approved?.activationLink && (
        <Card title="Share this link with the resident" className="highlight">
          <p>Email is not configured, so send this link to {approved.email} yourself. Anyone with it can set the password. It works once, for {approved.expiresInMinutes} minutes.</p>
          <code className="setup-key">{approved.activationLink}</code>
          <div className="actions"><Button onClick={() => navigator.clipboard.writeText(approved.activationLink!).then(() => toast("Link copied")).catch(() => {})}>Copy link</Button><Button onClick={() => setApproved(undefined)}>Hide</Button></div>
        </Card>
      )}
      <DataTable path="auth/resident-activation/requests" label="Activation requests" icon="users" search="Search requests" revision={revision} columns={[{ key: "resident", label: "Resident" }, { key: "method", label: "Signs in with", render: (r) => (r.method === "Mobile" ? `Mobile ${r.phone}` : `Email ${r.email ?? ""}`) }, { key: "recordDate", label: "Requested", render: (r) => day(r.recordDate) }]} empty={{ title: "No requests waiting" }}
        actions={(row) => <><Button variant="link" onClick={() => setTask({ kind: "approve", row })}>Approve</Button><Button variant="link" onClick={() => setTask({ kind: "reject", row })}>Reject</Button></>} />
      {task && <Confirm title={task.kind === "approve" ? `Approve ${task.row.resident}?` : `Reject ${task.row.resident}?`} submit={task.kind === "approve" ? "Approve" : "Reject"} danger={task.kind === "reject"} onClose={() => setTask(undefined)} onConfirm={async () => {
        const result = await send<Approval>("POST", `auth/resident-activation/${task.row.id}/${task.kind}`);
        setTask(undefined);
        if (task.kind === "approve" && result.method === "Mobile") toast("Approved. They can now sign in with their mobile number."); else if (task.kind === "approve") { setApproved(result); toast(result.emailSent ? `Activation link emailed to ${result.email}` : "Approved. Share the link shown."); } else toast("Request rejected");
        changed();
      }}>{task.kind === "approve" ? `This creates a portal account for ${task.row.method === "Mobile" ? task.row.phone : task.row.email}. Check that it is really theirs.` : "They can ask again later."}</Confirm>}
    </>
  );
}

export function AuditPage() {
  return (
    <>
      <PageHeader title="Audit" sub="Who changed what, and when. Entries cannot be edited or removed." />
      <DataTable path="admin/audit" label="Audit" icon="book" search="Search audit" textFilters={[{ key: "action", label: "Action" }, { key: "module", label: "Module" }]} dates
        columns={[{ key: "createdAt", label: "When", render: (r) => moment(r.createdAt) }, { key: "user", label: "Who" }, { key: "action", label: "Action" }, { key: "entity", label: "Module" }, { key: "entityId", label: "Record", render: (r) => (r.entityId ? `#${r.entityId}` : "—") }, { key: "details", label: "Details" }]} empty={{ title: "No activity yet" }} />
    </>
  );
}

type Work = { role: string; modules: { name: string }[]; totals: { module: string; status: string; count: number }[]; assignedToMe: number; properties: { id: number; name: string }[] };
// The first page for staff. What they have to do comes first.
export function StaffHome({ children }: { children?: ReactNode }) {
  const { user, go, revision } = useWorkspace();
  const work = useResource<Work>("staff-work");
  useReloadOn(revision, work.reload);
  return (
    <>
      <PageHeader title={`${roleName(user.role)} workspace`} sub={`Welcome, ${user.name}`} />
      {children}
      <Remote resource={work}>{(w) => <>
        {w.modules.some((m) => m.name === "complaints") && <Stats label="My work"><Stat label="Maintenance assigned to me" value={w.assignedToMe} tone={w.assignedToMe ? "warn" : undefined} /></Stats>}
        <Card title="Assigned properties">{w.properties.length ? <ul className="tags">{w.properties.map((p) => <li key={p.id}>{p.name}</li>)}</ul> : <EmptyState icon="building" title="No properties assigned yet">Ask the owner to assign you to a property.</EmptyState>}</Card>
        <Card title="Work by status">{w.totals.length ? <div className="table-scroll"><table><caption className="sr-only">Work by status</caption><thead><tr><th scope="col">Module</th><th scope="col">Status</th><th scope="col" className="numeric">Count</th></tr></thead><tbody>{w.totals.map((t) => <tr key={t.module + t.status}><td data-label="Module">{title(t.module)}</td><td data-label="Status"><Badge>{t.status}</Badge></td><td data-label="Count" className="numeric">{t.count}</td></tr>)}</tbody></table></div> : <EmptyState title="No records yet">Use the menu to add the first one.</EmptyState>}</Card>
        {user.role === "Accountant" && <div className="actions"><Button variant="primary" onClick={() => go("Payments", { status: "Due" })}>Collect rent</Button><Button onClick={() => go("Expenses", { add: true })}>Add expense</Button></div>}
      </>}</Remote>
    </>
  );
}
