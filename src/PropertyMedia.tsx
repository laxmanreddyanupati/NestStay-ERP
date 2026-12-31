import {createContext, useContext, useEffect, useState, type ReactNode, type FormEvent} from "react";
import {downloadPrivate, request, uploadFile} from "./api";
import "./propertyMedia.css";

type Kind = "Property" | "Room" | "Amenity" | "Menu";
type Photo = {id:number; propertyId:number; kind:Kind; targetId:number|null; caption:string};
type Option = {id:number; label:string; propertyId:number|null};
type Entry = {id:number; propertyId:number|null; recordDate:string; dataJson:string; status:string};
const Media = createContext<Photo[]>([]);

export function MediaProvider({children}:{children:ReactNode}) {
  const [photos,setPhotos] = useState<Photo[]>([]);
  useEffect(() => {
    let active = true;
    request<Photo[]>("property-photos").then(list => {if(active) setPhotos(list)}).catch(() => {});
    return () => {active=false};
  },[]);
  return <Media.Provider value={photos}>{children}</Media.Provider>;
}

function PhotoPreview({photo,alt,className,fallback}:{photo?:Photo;alt:string;className?:string;fallback?:string}) {
  const [source,setSource] = useState<{id:number;url:string}>();
  useEffect(() => {
    if (!photo) return;
    let active = true;
    let url = "";
    downloadPrivate("property-photos/"+photo.id).then(blob => {
      if (active) { url = URL.createObjectURL(blob); setSource({id:photo.id,url}); }
    }).catch(() => {});
    return () => {active=false; if(url) URL.revokeObjectURL(url)};
  },[photo?.id]);
  const actual = source && source.id === photo?.id ? source.url : undefined;
  return actual || fallback ? <img className={className} loading="lazy" alt={actual ? photo!.caption : alt} src={actual || fallback}/> : <span className={className}>{alt}</span>;
}

export function ResidentPhoto({kind,targetId,alt,className,fallback}:{kind:Kind;targetId?:number|null;alt:string;className?:string;fallback?:string}) {
  const photo = useContext(Media).find(p => p.kind === kind && (targetId == null || p.targetId === targetId));
  return <PhotoPreview {...{photo,alt,className,fallback}}/>;
}

async function optimize(file: File) {
  if (!["image/jpeg","image/png","image/webp"].includes(file.type) || file.size > 12*1024*1024) throw Error("Choose a JPG, PNG or WebP image up to 12 MB.");
  const bitmap = await createImageBitmap(file);
  try {
    const scale = Math.min(1,1600/Math.max(bitmap.width,bitmap.height));
    const canvas = document.createElement("canvas");
    canvas.width = Math.max(1,Math.round(bitmap.width*scale)); canvas.height = Math.max(1,Math.round(bitmap.height*scale));
    const context = canvas.getContext("2d")!;
    context.fillStyle="#fff"; context.fillRect(0,0,canvas.width,canvas.height);
    context.drawImage(bitmap,0,0,canvas.width,canvas.height);
    for (const quality of [.83,.68,.5,.35]) {
      const blob=await new Promise<Blob|null>(resolve=>canvas.toBlob(resolve,"image/jpeg",quality));
      if(blob && blob.size<=512*1024) return new File([blob],"property-photo.jpg",{type:"image/jpeg"});
    }
    throw Error("Please crop this image before uploading.");
  } finally { bitmap.close() }
}

type Row = Record<string,string|number|boolean|null> & {id:number};
export function OwnerGallery({properties,rooms}:{properties:Row[];rooms:Row[]}) {
  const [pid,setPid]=useState(properties[0]?.id||0), [kind,setKind]=useState<Kind>("Property"), [target,setTarget]=useState("");
  const [items,setItems]=useState<Photo[]>([]), [records,setRecords]=useState<{Menu:Option[];Amenity:Option[]}>({Menu:[],Amenity:[]});
  const [busy,setBusy]=useState(false),[loading,setLoading]=useState(true),[message,setMessage]=useState(""),[error,setError]=useState(""),[revision,refresh]=useState(0);
  useEffect(()=>{
    let active=true;
    setLoading(true);setError("");
    Promise.all([request<Photo[]>("property-photos"),request<Entry[]>("records/menu"),request<Entry[]>("records/amenities")])
      .then(([photos,menu,amenities])=>{
        if(!active)return;
        const options=(list:Entry[])=>list.filter(r=>r.status!=="Archived").map(r=>{const fields=JSON.parse(r.dataJson);return {id:r.id,propertyId:r.propertyId,label:[fields.name || fields.day || r.recordDate,fields.meal || fields.items].filter(Boolean).join(" · ")}});
        setRecords({Menu:options(menu),Amenity:options(amenities)});setItems(photos);
      }).catch(e=>{if(active)setError(e.message)}).finally(()=>{if(active)setLoading(false)});
    return ()=>{active=false};
  },[revision]);
  const options:Option[] = kind==="Room"?rooms.filter(r=>!r.isArchived).map(r=>({id:r.id,propertyId:Number(r.propertyId),label:"Room "+r.number})): kind==="Property"?[]:records[kind];
  async function submit(event:FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form=event.currentTarget, data=new FormData(form), file=data.get("photo");
    if(!(file instanceof File))return;
    setBusy(true);setError("");setMessage("");
    try {
      await uploadFile("property-photos",await optimize(file),{propertyId:String(pid),kind,caption:String(data.get("caption")),...(target?{targetId:target}:{})});
      form.reset();setTarget("");setMessage("Photo added to the resident gallery.");refresh(r=>r+1);
    } catch(e) {setError((e as Error).message)} finally {setBusy(false)}
  }
  async function remove(photo:Photo) {
    if(!window.confirm("Remove this photo from the gallery?"))return;
    setBusy(true);setError("");
    try{await request("property-photos/"+photo.id,"DELETE");setItems(all=>all.filter(p=>p.id!==photo.id));setMessage("Photo removed.")}catch(e){setError((e as Error).message)}finally{setBusy(false)}
  }
  const visible=items.filter(p=>p.propertyId===pid);
  return <section className="card panel gallery-panel"><header><h2>Property photo library</h2><p>Choose the photographs residents see during their stay.</p></header>
    <label>Property<select value={pid} onChange={e=>{setPid(Number(e.target.value));setTarget("")}}>{properties.filter(p=>!p.isArchived).map(p=><option key={p.id} value={p.id}>{p.name}</option>)}</select></label>
    <form onSubmit={submit}><label>Photo category<select value={kind} onChange={e=>{setKind(e.target.value as Kind);setTarget("")}}>{["Property","Room","Amenity","Menu"].map(k=><option key={k}>{k}</option>)}</select></label>
    {kind!=="Property"&&<label>{kind}<select value={target} required onChange={e=>setTarget(e.target.value)}><option value="">Choose {kind.toLowerCase()}</option>{options.filter(o=>o.propertyId==null||o.propertyId===pid).map(o=><option key={o.id} value={o.id}>{o.label}</option>)}</select></label>}
    <label>Photo caption<input name="caption" required maxLength={120}/></label><label>Image<input type="file" name="photo" required accept="image/jpeg,image/png,image/webp"/></label>
    <button className="primary" disabled={busy||!pid||loading}>{busy?"Saving…":"Upload photo"}</button></form>
    {message&&<p role="status">{message}</p>}{error&&<p role="alert">{error} <button onClick={()=>refresh(r=>r+1)}>Retry</button></p>}
    {loading?<p role="status">Loading gallery…</p>:visible.length?<div className="gallery-photos">{visible.map(p=><article key={p.id}><PhotoPreview photo={p} alt={p.caption}/><strong>{p.caption}</strong><small>{p.kind}</small><button disabled={busy} onClick={()=>remove(p)}>Remove</button></article>)}</div>:<p>No photos in this property yet.</p>}</section>;
}
