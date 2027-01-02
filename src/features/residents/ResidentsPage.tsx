import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, inr, paise, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Details, Dialog, Form, PageHeader, Remote, SelectField, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import { BedPicker, DepositMethod, loginNews, PortalFields, type Admitted } from "../stays/common";
import Profile from "./Profile";

export type Resident = Row & {
  name: string; phone: string; email: string | null; property: string; propertyId: number; room: string; bed: number; joinedOn: string; expectedVacating: string | null; rent: number; deposit: number; balance: number; status: string;
  organization: string; emergencyContact: string; checkoutDate: string | null; damage: number; applyRent: number; refund: number; portalEnabled: boolean;
};
type Kind = "add" | "Details" | "Edit" | "Transfer" | "Deposit" | "Checkout" | "Manage login";

export default function ResidentsPage() {
  const { owner, propertyId, entry, revision, changed } = useWorkspace();
  const [task, setTask] = useState<{ kind: Kind; row?: Resident } | undefined>(entry.add ? { kind: "add" } : undefined);
  const toast = useToast();
  const close = () => setTask(undefined);
  const done = (message: string) => { close(); toast(message); changed(); };
  const [rows, setRows] = useState<Resident[]>([]);
  const current = rows.find((r) => r.id === task?.row?.id) ?? task?.row;
  const props = current && { row: current, close, done };
  return (
    <>
      <PageHeader title="Residents" sub="Admission, room moves, deposits and settlement."><Button variant="primary" icon="plus" onClick={() => setTask({ kind: "add" })}>Add resident</Button></PageHeader>
      <DataTable<Resident> path="residents" label="Residents" icon="users" exportName="Residents" search="Search residents" revision={revision} onRows={setRows} params={{ propertyId }} initial={entry.status ? { status: entry.status } : {}}
        filters={[{ key: "status", label: "Filter status", options: ["Active", "Checked out"] }]} empty={{ title: "No residents yet", hint: <Button onClick={() => setTask({ kind: "add" })}>Admit your first resident</Button> }}
        columns={[{ key: "name", label: "Name", sort: true }, { key: "phone", label: "Phone", render: (r) => <span className="nowrap">{r.phone}</span> }, { key: "property", label: "Property", sort: true }, { key: "room", label: "Room / bed", sort: true, render: (r) => `${r.room ?? "—"} / ${r.bed ?? "—"}` }, { key: "joinedOn", label: "Joined", sort: true, render: (r) => <span className="nowrap">{day(r.joinedOn)}</span> },
          { key: "rent", label: "Rent", sort: true, numeric: true, render: (r) => inr(r.rent) }, { key: "balance", label: "Dues", sort: true, numeric: true, render: (r) => inr(r.balance) }, { key: "deposit", label: "Deposit", sort: true, numeric: true, render: (r) => inr(r.deposit) }, { key: "status", label: "Status", sort: true, render: (r) => <Badge>{r.status}</Badge> }]}
        actions={(r) => (["Details", ...(r.status === "Active" ? ["Edit", "Transfer", "Deposit", "Checkout", ...(owner ? ["Manage login"] : [])] : [])] as Kind[]).map((kind) => <Button key={kind} variant="link" onClick={() => setTask({ kind, row: r })}>{kind}</Button>)} />
      {task?.kind === "add" && <Admission close={close} done={done} />}
      {props && task?.kind === "Details" && <Profile row={props.row} close={close} />}
      {props && task?.kind === "Edit" && <EditProfile {...props} />}
      {props && task?.kind === "Transfer" && <Transfer {...props} />}
      {props && task?.kind === "Deposit" && <Deposit {...props} />}
      {props && task?.kind === "Checkout" && <Checkout {...props} />}
      {props && task?.kind === "Manage login" && <Login {...props} />}
    </>
  );
}
type Props = { row: Resident; close: () => void; done: (message: string) => void };

function Admission({ close, done }: { close: () => void; done: (message: string) => void }) {
  const { owner } = useWorkspace();
  const [portal, setPortal] = useState(false);
  return (
    <Dialog id="editor" title="Admit a resident" onClose={close} wide>
      <Form submit="Save" onCancel={close} onSubmit={async (v) => {
        const result = await send<Admitted>("POST", "residents", {
          name: v.name, phone: v.phone, email: v.email || null, organization: v.organization, emergencyContact: v.emergencyContact, roomId: Number(v.roomId), bed: Number(v.bed), rent: Number(v.rent), joinedOn: v.joinedOn, deposit: Number(v.deposit), expectedVacating: v.expectedVacating || null, portalEnabled: portal, portalMethod: v.portalMethod || null, depositMethod: v.depositMethod || null,
        });
        done(loginNews(result) || "Resident admitted. Their first invoice has been created.");
      }}>
        <h3 className="wide">Resident</h3>
        <TextField label="Full name" name="name" maxLength={150} />
        <TextField label="Phone" name="phone" type="tel" maxLength={30} />
        <TextField label="Email" name="email" type="email" optional />
        <TextField label="Organization" name="organization" maxLength={200} optional />
        <TextField label="Emergency contact" name="emergencyContact" maxLength={200} optional />
        <h3 className="wide">Stay</h3>
        <BedPicker />
        <TextField label="Joining date" name="joinedOn" type="date" max={today()} defaultValue={today()} />
        <TextField label="Security deposit" name="deposit" type="number" min={0} step="0.01" defaultValue="0" />
        <DepositMethod />
        <TextField label="Expected vacating date" name="expectedVacating" type="date" min={today()} optional />
        {owner && <PortalFields on={portal} onChange={setPortal} />}
      </Form>
    </Dialog>
  );
}

type More = { profile: { dateOfBirth: string | null; address: string; occupation: string; guardianName: string; guardianPhone: string } };
function EditProfile({ row, close, done }: Props) {
  const more = useResource<More>(`residents/${row.id}/profile`);
  return (
    <Dialog id="editor" title={`Edit ${row.name}`} onClose={close} wide>
      <Remote resource={more} rows={3}>{({ profile: p }) => <Form submit="Save" onCancel={close} onSubmit={async (v) => { await send("PATCH", `admin/residents/${row.id}`, { ...v, email: v.email || null, dateOfBirth: v.dateOfBirth || null }); done("Saved successfully"); }}>
        <TextField label="Full name" name="name" maxLength={150} defaultValue={row.name} />
        <TextField label="Phone" name="phone" type="tel" maxLength={30} defaultValue={row.phone} />
        <TextField label="Email" name="email" type="email" defaultValue={row.email ?? ""} optional />
        <TextField label="Organization" name="organization" maxLength={200} defaultValue={row.organization} optional />
        <TextField label="Emergency contact" name="emergencyContact" maxLength={200} defaultValue={row.emergencyContact} optional />
        <TextField label="Occupation" name="occupation" maxLength={60} defaultValue={p.occupation} optional />
        <TextField label="Date of birth" name="dateOfBirth" type="date" max={today()} defaultValue={p.dateOfBirth ?? ""} optional />
        <TextField label="Guardian" name="guardianName" maxLength={150} defaultValue={p.guardianName} optional />
        <TextField label="Guardian's phone" name="guardianPhone" type="tel" maxLength={30} defaultValue={p.guardianPhone} optional />
        <TextField label="Permanent address" name="address" maxLength={500} defaultValue={p.address} optional wide />
      </Form>}</Remote>
    </Dialog>
  );
}

function Transfer({ row, close, done }: Props) {
  return (
    <Dialog id="editor" title={`Transfer ${row.name}`} onClose={close}>
      <p>Currently in {row.property}, room {row.room}, bed {row.bed}. The new rent applies from the next invoice.</p>
      <Form submit="Save" onCancel={close} onSubmit={async (v) => { await send("POST", `residents/${row.id}/transfer`, { roomId: Number(v.roomId), bed: Number(v.bed), rent: Number(v.rent) }); done("Resident transferred"); }}><BedPicker /></Form>
    </Dialog>
  );
}

function Deposit({ row, close, done }: Props) {
  return (
    <Dialog id="editor" title={`Collect deposit from ${row.name}`} onClose={close}>
      <p>Deposit held now: <strong>{inr(row.deposit)}</strong></p>
      <Form submit="Save" onCancel={close} onSubmit={async (v, _, key) => { await send("POST", `residents/${row.id}/deposit`, { amount: Number(v.amount) }, key); done("Deposit recorded"); }}>
        <TextField label="Amount (₹)" name="amount" type="number" min={0.01} step="0.01" wide />
      </Form>
    </Dialog>
  );
}

function Checkout({ row, close, done }: Props) {
  const { go } = useWorkspace();
  const due = paise(row.balance), deposit = paise(row.deposit), left = deposit - due;
  const [damage, setDamage] = useState("0");
  const refund = (left - paise(damage)) / 100;
  return (
    <Dialog id="editor" title={`Check out ${row.name}`} onClose={close}>
      <Details items={[["Deposit held", inr(row.deposit)], ["Outstanding rent", inr(row.balance)]]} />
      <p className="quiet">For electricity, unused days, notice charges or a refund to approve, <Button variant="link" onClick={() => go("Settlements", { add: true, id: row.id })}>prepare a final settlement</Button>.</p>
      {left < 0 ? <>
        <Alert>Rent due is {inr(-left / 100)} more than the deposit. Collect that amount before checkout.</Alert>
        <Button variant="primary" onClick={() => go("Payments", { status: "Due" })}>Go to payments</Button>
      </> : (
        <Form submit="Confirm checkout" danger onCancel={close} disabled={refund < 0} footer={<strong aria-live="polite" className="refund">Refund {inr(Math.max(0, refund))}</strong>}
          onSubmit={async (v) => { await send("POST", `residents/${row.id}/checkout`, { checkoutDate: v.checkoutDate, applyRent: due / 100, damage: Number(v.damage), refund }); done("Checked out. The bed is free and the deposit is settled."); }}>
          <TextField label="Checkout date" name="checkoutDate" type="date" min={row.joinedOn} max={today()} defaultValue={today()} />
          <TextField label="Apply to rent" name="applyRent" type="number" value={due / 100} readOnly hint="Clears every unpaid invoice" />
          <TextField label="Damage" name="damage" type="number" min={0} max={left / 100} step="0.01" value={damage} onChange={(e) => setDamage(e.target.value)} />
          <TextField label="Refund" name="refund" type="number" value={refund} readOnly hint="What is left of the deposit" />
        </Form>
      )}
    </Dialog>
  );
}

function Login({ row, close, done }: Props) {
  const [action, setAction] = useState("");
  const [method, setMethod] = useState(row.email ? "Email" : "Mobile");
  return (
    <Dialog id="editor" title={`Portal access for ${row.name}`} onClose={close}>
      <p>Portal access is <strong>{row.portalEnabled ? "on" : "off"}</strong>. Activating or resetting signs the resident out everywhere.</p>
      <Form submit="Save" onCancel={close} onSubmit={async (v) => { const enabled = v.loginAction === "Activate or reset"; const result = await send<Admitted | undefined>("POST", `residents/${row.id}/portal`, { enabled, method: enabled ? v.method : null }); done(enabled ? loginNews(result!) : "Resident login turned off"); }}>
        <SelectField label="Account action" name="loginAction" placeholder="Select…" options={["Activate or reset", "Deactivate"]} value={action} onChange={(e) => setAction(e.target.value)} wide />
        {action === "Activate or reset" && <SelectField label="They sign in with" name="method" value={method} onChange={(e) => setMethod(e.target.value)} options={[{ value: "Mobile", label: "Mobile number and a code" }, ...(row.email ? [{ value: "Email", label: "Email and password" }] : [])]}
          hint={method === "Mobile" ? `Uses ${row.phone}. A password they have already chosen still works.` : `Emails a new temporary password to ${row.email}.`} wide />}
      </Form>
    </Dialog>
  );
}
