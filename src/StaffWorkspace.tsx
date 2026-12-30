import { useEffect, useState, type FormEvent } from "react";
import { request } from "./api";

type WorkModule = { name: string; writable: boolean; spec: { fields: string[]; statuses: string[] } };
type Dashboard = { role: string; modules: WorkModule[]; properties: { id: number; name: string }[]; totals: { module: string; status: string; count: number }[] };
type WorkRecord = { id: number; propertyId: number | null; residentId: number | null; dataJson: string; status: string; recordDate: string };
const title = (text: string) => text.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/^./, c => c.toUpperCase());
const roleTitle = (role: string) => role === "Manager" ? "Management" : role === "Receptionist" ? "Front desk" : role === "SecurityStaff" ? "Security" : role === "HousekeepingStaff" ? "Housekeeping" : role === "KitchenManager" ? "Kitchen manager" : role === "MaintenanceStaff" ? "Maintenance" : role;
export default function StaffWorkspace({ logout }: { logout: () => void }) {
  const [dashboard, setDashboard] = useState<Dashboard>();
  const [module, setModule] = useState("");
  const [records, setRecords] = useState<WorkRecord[]>([]);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const [revision, refresh] = useState(0);
  const [editing, setEditing] = useState<WorkRecord>();
  const selected = dashboard?.modules.find(m => m.name === module);
  useEffect(() => {
    let active = true;
    request<Dashboard>("staff-work").then(d => { if(active) setDashboard(d); }).catch(e => setError(e.message));
    return () => { active = false; };
  }, [revision]);
  useEffect(() => {
    let active = true; setRecords([]); setEditing(undefined); setError("");
    if(module && module !== "payments") request<WorkRecord[]>(`records/${module}`).then(rows => {if(active)setRecords(rows);}).catch(e=>setError(e.message));
    return () => { active = false; };
  }, [module, revision]);
  async function status(record: WorkRecord, next: string) {
    setBusy(true); setError("");
    try { await request(`records/${module}/${record.id}`, "PATCH", { status: next }); refresh(v=>v+1); setNotice("Status updated."); }
    catch(e) {setError(e instanceof Error ? e.message : "Unable to update status.");} finally {setBusy(false);}
  }
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); const form=event.currentTarget; const values=new FormData(form);
    const data=Object.fromEntries(selected!.spec.fields.map(field=>[field,String(values.get(field)??"")]));
    if(module==="complaints" && values.get("assignee")) data.assignee=String(values.get("assignee"));
    setBusy(true); setError("");
    try {
      await request(`records/${module}${editing?`/${editing.id}`:""}`, editing?"PUT":"POST", {
        data, propertyId:Number(values.get("propertyId")), residentId:editing?.residentId??null,
      });
      form.reset(); setEditing(undefined); refresh(v=>v+1); setNotice("Record saved.");
    } catch(e) {setError(e instanceof Error ? e.message : "Unable to save record.");} finally {setBusy(false);}
  }
  return <main className="content">
    <header className="page-head"><div><span>NestStay</span><h1>{dashboard ? roleTitle(dashboard.role) : "Staff workspace"}</h1></div><button onClick={logout}>Sign out</button></header>
    {error && <p role="alert">{error}</p>}{notice && <p role="status">{notice}</p>}
    {!dashboard && !error && <p role="status">Loading workspace…</p>}
    {dashboard && <>
      <nav className="tools" aria-label="Staff modules"><button onClick={()=>setModule("")}>My dashboard</button>
        {dashboard.modules.map(m=><button key={m.name} aria-pressed={module===m.name} onClick={()=>setModule(m.name)}>{title(m.name)}</button>)}
        {dashboard.role==="Accountant" && <button onClick={()=>setModule("payments")}>Rent payments</button>}
      </nav>
      {!module && <section className="card panel"><h2>Assigned properties</h2><p>{dashboard.properties.map(p=>p.name).join(", ") || "No properties assigned. Contact your owner."}</p>
        <h2>Work by status</h2>{dashboard.totals.length===0?<p>No operational records yet.</p>:<table><thead><tr><th>Module</th><th>Status</th><th>Count</th></tr></thead><tbody>{dashboard.totals.map(t=><tr key={t.module+t.status}><td>{title(t.module)}</td><td>{t.status}</td><td>{t.count}</td></tr>)}</tbody></table>}
      </section>}
      {module==="payments" && dashboard.role==="Accountant" && <StaffPayments />}
      {selected && <section className="card panel"><h2>{title(module)}</h2>
        {selected.writable && dashboard.properties.length>0 && <form key={module+":"+(editing?.id??"new")} onSubmit={save} className="fields">
          <h3>{editing?"Edit record":"Create record"}</h3>
          <label>Property<select name="propertyId" required defaultValue={editing?.propertyId??""}><option value="">Select property</option>{dashboard.properties.map(p=><option key={p.id} value={p.id}>{p.name}</option>)}</select></label>
          {selected.spec.fields.map(field=><label key={field}>{title(field)}<input name={field} required maxLength={500} type={field==="date"?"date":"text"} defaultValue={editing?JSON.parse(editing.dataJson)[field]??"":""} /></label>)}
          {module==="complaints" && <label>Assignee<input name="assignee" maxLength={500} defaultValue={editing?JSON.parse(editing.dataJson).assignee??"":""} /></label>}
          <button disabled={busy}>{busy?"Saving…":"Save record"}</button>{editing && <button type="button" onClick={()=>setEditing(undefined)}>Cancel edit</button>}
        </form>}
        {records.length===0?<p>No records available.</p>:records.map(record=><article key={record.id} className="card panel"><h3>{title(module)} #{record.id} · {record.status}</h3>
          <p>{dashboard.properties.find(p=>p.id===record.propertyId)?.name??"Resident property"}</p>
          <dl>{Object.entries(JSON.parse(record.dataJson) as Record<string,string>).map(([key,value])=><div key={key}><dt>{title(key)}</dt><dd>{value}</dd></div>)}</dl>
          {selected.writable && <div className="tools"><button disabled={busy} onClick={()=>setEditing(record)}>Edit record {record.id}</button>
            {selected.spec.statuses.filter(s=>selected.spec.statuses.indexOf(s)>selected.spec.statuses.indexOf(record.status)).map(s=><button disabled={busy} key={s} onClick={()=>status(record,s)}>Mark {s}</button>)}
          </div>}
        </article>)}
      </section>}
    </>}
  </main>;
}

function StaffPayments() {
  const [invoices,setInvoices]=useState<{id:number;resident:string;month:string;balance:number}[]>([]);
  const [error,setError]=useState(""); const [message,setMessage]=useState(""); const [busy,setBusy]=useState(false);
  const load=()=>request<typeof invoices>("invoices").then(setInvoices).catch(e=>setError(e.message));
  useEffect(()=>{void load();},[]);
  return <section className="card panel"><h2>Rent payment tracking</h2>{error&&<p role="alert">{error}</p>}{message&&<p role="status">{message}</p>}
    <form className="fields" onSubmit={async e=>{e.preventDefault();const form=e.currentTarget;const data=Object.fromEntries(new FormData(form));setBusy(true);setError("");try{await request("payments","POST",{...data,invoiceId:Number(data.invoiceId),amount:Number(data.amount)});form.reset();setMessage("Payment recorded.");await load();}catch(err){setError(err instanceof Error?err.message:"Payment failed.");}finally{setBusy(false);}}}>
      <label>Invoice<select name="invoiceId" required><option value="">Select invoice</option>{invoices.filter(i=>i.balance>0).map(i=><option key={i.id} value={i.id}>{i.resident} · {i.month} · ₹{i.balance.toLocaleString("en-IN")}</option>)}</select></label>
      <label>Amount<input name="amount" type="number" min="0.01" step="0.01" required /></label>
      <label>Method<select name="method">{["Cash","UPI","Bank transfer","Card"].map(m=><option key={m}>{m}</option>)}</select></label>
      <label>Paid on<input name="paidOn" type="date" required /></label><label>Reference<input name="reference" maxLength={200} /></label><button disabled={busy}>{busy?"Recording…":"Record verified payment"}</button>
    </form><p>Record only payments verified by authorized staff. This screen does not initiate or verify gateway transactions.</p>
  </section>;
}
