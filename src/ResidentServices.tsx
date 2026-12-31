import {useState, type FormEvent, type ReactNode} from "react";
import {request} from "./api";
import {ResidentPhoto} from "./PropertyMedia";
import "./residentServices.css";

type Entry = {id:number;status:string;recordDate:string;dataJson:string};
type Payment = {id:number;amount:number;paidOn:string;method:string;reference?:string};
type Invoice = {id:number;month:string;dueDate:string;amount:number;balance:number;paid:number;payments:Payment[]};
type Deposit = {collected:number;deductions:number;rentApplied:number;refund:number;ledger:{kind:string;amount:number;createdAt:string}[]};
type Snapshot = {profile:{name:string;status:string};room:{rent:number};deposit:Deposit;invoices:Invoice[];electricity:Entry[];laundry:Entry[];complaints:Entry[];housekeeping:Entry[];visitors:Entry[];parcels:Entry[];vacating:Entry[]};
type Module = "laundry"|"housekeeping"|"complaints"|"visitors"|"vacating"|"parcels";
const currency=new Intl.NumberFormat("en-IN",{style:"currency",currency:"INR",maximumFractionDigits:2});
const money=(v:number)=>currency.format(v);
function fields(entry:Entry):Record<string,string>{try{return JSON.parse(entry.dataJson)||{}}catch{return {}}}
function date(s:string){const d=new Date(s.length===10?s+"T12:00:00":s);return Number.isNaN(+d)?s:d.toLocaleDateString("en-IN",{day:"numeric",month:"short",year:"numeric"})}
function Empty({children}:{children:ReactNode}){return <p className="rs-empty">{children}</p>}
export function ResidentAmenities({amenities}:{amenities:Entry[]}) {
 return <div className="gallery-photos">{amenities.length?amenities.map(item=>{const d=fields(item);return <article className="rs-panel" key={item.id}><ResidentPhoto kind="Amenity" targetId={item.id} alt={d.name}/><h3>{d.name}</h3><p>{d.location} · {item.status}</p><p>{d.details}</p></article>}):<Empty>No amenities have been published for your property.</Empty>}</div>;
}
export function ResidentDining({menu,refresh}:{menu:Entry[];refresh:()=>void}) {
 const [busy,setBusy]=useState(false),[message,setMessage]=useState(""),[error,setError]=useState("");
 async function rate(event:FormEvent<HTMLFormElement>,menuId:number,meal:string){
  event.preventDefault();setBusy(true);setError("");setMessage("");
  try {await request("resident/ratings","POST",{menuId,meal,stars:Number(new FormData(event.currentTarget).get("stars"))});setMessage("Thank you. Your meal rating was recorded.");refresh()}catch(e){setError((e as Error).message)}finally{setBusy(false)}
 }
 return <div className="rs-layout">{message&&<p role="status">{message}</p>}{error&&<p role="alert">{error}</p>}{menu.length?menu.map(item=>{const d=fields(item);return <Panel key={item.id} title={d.day||date(item.recordDate)}><ResidentPhoto kind="Menu" targetId={item.id} alt="Meal menu" className="resident-room-photo"/>{["breakfast","lunch","dinner"].map(meal=><article key={meal} className="rs-ticket"><h3>{meal[0].toUpperCase()+meal.slice(1)} {d[meal+"Time"]}</h3><p>{d[meal]}</p><form className="rs-row" onSubmit={event=>void rate(event,item.id,meal)}><label>Rate {meal}<select name="stars" defaultValue="5">{[5,4,3,2,1].map(stars=><option key={stars} value={stars}>{stars} / 5</option>)}</select></label><button disabled={busy}>Submit rating</button></form></article>)}</Panel>}):<Empty>Your property has not published a food menu yet.</Empty>}</div>;
}
function Panel({title,children}:{title:string;children:ReactNode}){return <section className="rs-panel"><h2>{title}</h2>{children}</section>}
function Figures({items}:{items:[string,string][]}){return <dl className="rs-figures">{items.map(([label,value])=><div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>}
async function documentPdf(title:string,lines:string[],filename:string){
 const {default:Pdf}=await import("jspdf");const pdf=new Pdf();pdf.setFontSize(22);pdf.text(title,18,28);pdf.setFontSize(12);pdf.text(lines,18,45,{lineHeightFactor:1.75});pdf.save(filename+".pdf");
}
function DepositPanel({deposit:d}:{deposit:Deposit}){
 return <Panel title="Security deposit"><Figures items={[["Collected",money(d.collected)],["Deductions",money(d.deductions)],["Applied to rent",money(d.rentApplied)],["Recorded refund",money(d.refund)]]}/>
 {d.ledger.length>0&&<details><summary>Deposit transactions</summary>{d.ledger.map((e,i)=><div className="rs-row" key={i}><span>{date(e.createdAt)} · {e.kind}</span><b>{money(e.amount)}</b></div>)}</details>}</Panel>;
}
function Bars({items,unit}:{items:{key:string;value:number;detail:string}[];unit:(v:number)=>string}){
 const [choice,select]=useState("");const selected=items.find(x=>x.key===choice)||items[items.length-1];const max=Math.max(1,...items.map(x=>x.value));
 if(!selected)return null;
 return <div className="rs-chart"><div className="rs-bars" aria-label="Select a month">{items.map(x=><button type="button" key={x.key} aria-label={x.key+" "+unit(x.value)} aria-pressed={x.key===selected.key} onClick={()=>select(x.key)}><i style={{height:Math.max(3,85*x.value/max)+"px"}}/><small>{x.key}</small></button>)}</div><p aria-live="polite"><strong>{unit(selected.value)}</strong> · {selected.detail}</p></div>;
}
function Payments({data}:{data:Snapshot}){
 const [error,setError]=useState("");const invoices=data.invoices;const payments=invoices.flatMap(i=>i.payments.map(p=>({...p,month:i.month}))).sort((a,b)=>b.paidOn.localeCompare(a.paidOn));
 async function receipt(id:number){const p=await request<Payment&{resident:string;invoice:string}>("resident/receipts/"+id);await documentPdf("NestStay | Rent receipt",["Resident: "+p.resident,"Invoice: "+p.invoice,"Amount: INR "+p.amount,"Received: "+date(p.paidOn),"Method: "+p.method,"Reference: "+(p.reference||p.id)],"NestStay-receipt-"+id)}
 return <><Figures items={[["Monthly rent",money(data.room.rent)],["Outstanding dues",money(invoices.reduce((s,i)=>s+i.balance,0))],["Payments received",money(payments.reduce((s,p)=>s+p.amount,0))]]}/>
 {error&&<p role="alert">{error}</p>}<Panel title="Rent by month">{invoices.length?<Bars unit={money} items={[...invoices].sort((a,b)=>a.month.localeCompare(b.month)).map(i=>({key:i.month,value:i.amount,detail:money(i.paid)+" paid · "+money(i.balance)+" outstanding"}))}/>:<Empty>Your rent chart will appear after your first invoice.</Empty>}</Panel>
 <Panel title="Invoices">{invoices.length?invoices.map(i=><div key={i.id} className="rs-row"><div><strong>{i.month}</strong><small>Due {date(i.dueDate)} · {money(i.balance)} outstanding</small></div><button onClick={()=>documentPdf("NestStay | Rent invoice",["Resident: "+data.profile.name,"Invoice #"+i.id,"Month: "+i.month,"Due: "+date(i.dueDate),"Total: INR "+i.amount,"Paid: INR "+i.paid,"Balance: INR "+i.balance],"NestStay-invoice-"+i.id).catch(e=>setError(e.message))}>Download invoice</button></div>):<Empty>No invoices have been issued.</Empty>}</Panel>
 <Panel title="Payment timeline">{payments.length?payments.map(p=><div className="rs-row" key={p.id}><div><strong>{money(p.amount)} · {p.method}</strong><small>{date(p.paidOn)} · {p.month}</small></div><button onClick={()=>receipt(p.id).catch(e=>setError(e.message))}>Download receipt</button></div>):<Empty>Your receipts will appear here when payments are recorded.</Empty>}</Panel><DepositPanel deposit={data.deposit}/></>
}
function Electricity({records}:{records:Entry[]}){
 const readings=records.map(r=>{const d=fields(r);const units=Number(d.current)-Number(d.previous);return {r,d,units,charge:units*Number(d.rate),day:d.date||r.recordDate}}).sort((a,b)=>b.day.localeCompare(a.day));
 const totals=new Map<string,number>();for(const x of readings){const month=x.day.slice(0,7);totals.set(month,(totals.get(month)||0)+x.units)}
 return <><Panel title="Monthly consumption">{readings.length?<Bars unit={v=>v+" kWh"} items={[...totals.entries()].sort().map(([key,value])=>({key,value,detail:"Metered usage during "+key}))}/>:<Empty>No meter readings have been posted for your stay.</Empty>}</Panel><Panel title="Meter readings and charges">{readings.map(({r,d,units,charge,day})=><article className="rs-ticket" key={r.id}><header><strong>{date(day)}</strong><span>{r.status}</span></header><Figures items={[["Previous reading",d.previous+" kWh"],["Current reading",d.current+" kWh"],["Usage",units+" kWh"],["Charge",money(charge)]]}/><small>Tariff {money(Number(d.rate))} / kWh</small></article>)}{!readings.length&&<Empty>Charges appear with each reading.</Empty>}</Panel></>
}
const stages:Record<Module,string[]>={laundry:["Requested","Collected","Delivered"],housekeeping:["Scheduled","In progress","Completed"],complaints:["Open","Assigned","In progress","Resolved"],visitors:["Requested","Approved","Checked in","Checked out"],parcels:["Received","Collected"],vacating:["Requested","Approved"]};
const categories=[["⚡","Electrical"],["♨","Plumbing"],["▤","Furniture"],["❄","Cooling"],["⌁","Other"]];
function History({rows,module}:{rows:Entry[];module:Module}){
 if(!rows?.length)return <Empty>{module==="parcels"?"Parcel deliveries recorded by reception will appear here.":"There are no records for your stay yet."}</Empty>;
 return <div>{rows.map(row=>{const d=fields(row),steps=stages[module],index=steps.indexOf(row.status);return <article key={row.id} className="rs-ticket"><header><strong>{d.name||d.subject||d.courier||(module==="vacating"?"Checkout request":"Service request")}</strong><span>{row.status}</span></header><small>{date(d.date||row.recordDate)}{d.category?" · "+d.category:""}{d.priority?" · "+d.priority+" priority":""}</small>{d.details&&<p>{d.details}</p>}{d.receivedBy&&<p>Received by {d.receivedBy}</p>}{d.attachment&&["application/pdf","image/jpeg","image/png"].includes(d.attachmentType)&&<a download={d.attachmentName||"attachment"} href={"data:"+d.attachmentType+";base64,"+d.attachment}>Download attachment</a>}
 {index>=0&&<ol className="rs-stages" aria-label="Progress">{steps.map((s,i)=><li key={s} data-done={i<=index} aria-current={i===index?"step":undefined}>{s}</li>)}</ol>}</article>})}</div>
}
const config={
 laundry:["Schedule laundry pickup","Pickup history","Laundry service"],
 housekeeping:["Schedule cleaning","Cleaning history","Cleaning service"],
 complaints:["Report a maintenance issue","Complaint timeline","Issue title"],
 visitors:["Register a visitor","Visitor approvals","Visitor name"],
 vacating:["Request checkout","Checkout progress",""]
};
function fileData(file:File):Promise<string>{return new Promise((resolve,reject)=>{const reader=new FileReader();reader.onload=()=>resolve(String(reader.result).split(",")[1]);reader.onerror=()=>reject(Error("Could not read attachment."));reader.readAsDataURL(file)})}
function Requests({module,rows,refresh}:{module:keyof typeof config;rows:Entry[];refresh:()=>void}){
 const [busy,setBusy]=useState(false),[message,setMessage]=useState(""),[error,setError]=useState(""),[category,setCategory]=useState("Electrical");
 const [title,history,subject]=config[module];
 async function submit(event:FormEvent<HTMLFormElement>){
 event.preventDefault();if(busy)return;const form=event.currentTarget;const f=new FormData(form);setBusy(true);setError("");setMessage("");
 try{const payload:Record<string,string>={};for(const [key,v] of f.entries()){if(typeof v==="string")payload[key]=v.trim()}
 if(module==="complaints"){payload.category=category;const file=f.get("file");if(file instanceof File&&file.size){if(file.size>1048576||!["image/jpeg","image/png","application/pdf"].includes(file.type))throw Error("Choose a JPG, PNG or PDF up to 1 MB.");payload.attachment=await fileData(file);payload.attachmentType=file.type;payload.attachmentName=file.name}}
 await request("resident/requests/"+module,"POST",{data:payload});form.reset();setMessage("Request submitted.");refresh()
 }catch(e){setError(e instanceof Error?e.message:"Request failed. Please try again.")}finally{setBusy(false)}
 }
 return <><Panel title={title}><form className="rs-form" onSubmit={submit}>
 {module==="complaints"&&<fieldset><legend>Complaint category</legend><div className="rs-categories">{categories.map(([icon,label])=><button key={label} type="button" aria-pressed={category===label} onClick={()=>setCategory(label)}><b aria-hidden>{icon}</b>{label}</button>)}</div></fieldset>}
 {subject&&<label>{subject}<input name={module==="visitors"?"name":"subject"} required maxLength={180}/></label>}
 {module==="complaints"?<label>Priority<select name="priority" defaultValue="Medium"><option>Low</option><option>Medium</option><option>High</option></select></label>:<label>{module==="vacating"?"Checkout date":module==="visitors"?"Visit date":"Service date"}<input type="date" name="date" min={new Intl.DateTimeFormat("sv-SE",{timeZone:"Asia/Kolkata"}).format(new Date())} required/></label>}
 {module==="visitors"?<label>Visitor phone<input name="phone" type="tel" required maxLength={30}/></label>:<label className="rs-wide">{module==="vacating"?"Reason for checkout":"Details"}<textarea name="details" required maxLength={500}/></label>}
 {module==="complaints"&&<label className="rs-wide">Attachment (optional, JPG, PNG or PDF up to 1 MB)<input type="file" name="file" accept="image/png,image/jpeg,application/pdf"/></label>}
 <button className="rs-submit" disabled={busy}>{busy?"Submitting…":"Submit request"}</button></form>{message&&<p role="status">{message}</p>}{error&&<p role="alert">{error}</p>}</Panel><Panel title={history}><History module={module} rows={rows}/></Panel></>
}
export default function ResidentServices({page,data,refresh}:{page:string;data:Snapshot;refresh:()=>void}){
 const modules:Record<string,keyof typeof config>={Laundry:"laundry",Housekeeping:"housekeeping",Maintenance:"complaints","Visitors and Parcels":"visitors",Vacating:"vacating"};const module=modules[page];
 return <div className="rs-layout">{page==="Payments"&&<Payments data={data}/>} {page==="Electricity"&&<Electricity records={data.electricity||[]}/>}
 {module&&<Requests key={module} module={module} rows={data[module]||[]} refresh={refresh}/>}
 {module==="visitors"&&<Panel title="Parcel deliveries"><History rows={data.parcels||[]} module="parcels"/></Panel>}
 {module==="vacating"&&<><Panel title="Final settlement"><p>{data.deposit.refund>0?"Refund recorded":data.profile.status==="Active"?"Awaiting checkout settlement":"Checkout settlement recorded"}</p></Panel><DepositPanel deposit={data.deposit}/></>}</div>
}
