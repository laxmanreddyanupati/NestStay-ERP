import { useState } from "react";
import { download, publicUrl, send } from "../../lib/api";
import { day, moment } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import RejectDocument, { type Kind } from "../onboarding/RejectDocument";
import { Alert, Badge, Button, EmptyState, Form, Remote, SelectField, TextField, useToast } from "../../ui";

type Doc = { id: number; documentType: string; fileName: string; contentType: string; sizeBytes: number; status: string; verificationNotes: string; createdAt: string; isCurrent: boolean; expiresOn: string | null; history: { status: string; note: string; createdAt: string }[] };

// Used by property staff on a resident's profile, and by residents for their own documents.
export default function Documents({ residentId, name, staff = true, onChanged }: { residentId: number; name?: string; staff?: boolean; onChanged?: () => void }) {
  const docs = useResource<Doc[]>(`resident-documents/resident/${residentId}`);
  const kinds = useResource<Kind[]>("resident-documents/kinds");
  const [kind, setKind] = useState("Identity");
  const [rejecting, setRejecting] = useState<Doc>();
  const [error, setError] = useState("");
  const toast = useToast();
  const refresh = () => { docs.reload(); onChanged?.(); };
  const attempt = (work: Promise<unknown>) => { setError(""); return work.catch((e) => setError(e.message)); };
  // The tab opens at once, because a browser blocks one that opens after waiting for the server.
  const preview = async (doc: Doc) => {
    const tab = window.open("", "_blank");
    try {
      const link = await send<{ url: string }>("POST", `resident-documents/${doc.id}/link`);
      const url = link.url.startsWith("/api/") ? publicUrl(link.url.slice(5)) : link.url;
      if (tab) { tab.opener = null; tab.location.replace(url); } else throw new Error("Allow pop-ups for this site, or download the file instead.");
    } catch (e) { tab?.close(); throw e; }
  };
  return (
    <section className="documents">
      {staff && <h3>Documents{name ? ` for ${name}` : ""}</h3>}
      <p className="quiet">Private document vault. {staff ? "Only authorized property staff and the resident can open these files." : "Only you and authorized property staff can open these files."}</p>
      <Form className="inline" submit={staff ? "Upload document" : "Upload securely"} onSubmit={async (_, form) => {
        if (!form.get("expiresOn")) form.delete("expiresOn");
        await send("POST", `resident-documents/resident/${residentId}`, form);
        toast("Document uploaded");
        refresh();
      }}>
        <SelectField label="Type" name="documentType" options={(kinds.data ?? []).filter((k) => k.enabled && (staff || (k.type !== "Agreement" && k.type !== "Admission"))).map((k) => ({ value: k.type, label: k.label }))} hint={kinds.error || undefined} value={kind} onChange={(e) => setKind(e.target.value)} />
        <TextField label="File" name="file" type="file" accept="image/jpeg,image/png,application/pdf" hint="JPG, PNG or PDF, up to 10 MB" />
        {staff && kind === "Agreement" && <TextField label="Agreement expires" name="expiresOn" type="date" optional hint="You are reminded 30 days before" />}
      </Form>
      {error && <Alert>{error}</Alert>}
      <Remote resource={docs} rows={2}>{(list) => list.length ? (
        <ul className="doc-list">{list.map((d) => (
          <li key={d.id} className={d.isCurrent ? "" : "replaced"}>
            <span className="doc-kind" aria-hidden="true">{d.contentType === "application/pdf" ? "PDF" : "IMG"}</span>
            <div>
              <strong>{d.documentType}</strong> <Badge>{d.status}</Badge>
              <span>{d.fileName} · {(d.sizeBytes / 1024).toFixed(0)} KB · {day(d.createdAt)}{d.expiresOn ? ` · expires ${day(d.expiresOn)}` : ""}{d.isCurrent ? "" : " · replaced"}</span>
              {d.verificationNotes && <span>Note: {d.verificationNotes}</span>}
              {d.history.length > 1 && <details><summary>History</summary><span>{d.history.map((h) => `${h.status === "Pending" ? "Added" : h.status} ${moment(h.createdAt)}`).join(" · ")}</span></details>}
            </div>
            <div className="row-actions">
              <Button variant="link" aria-label={`${staff ? "Preview" : "Open"} ${d.documentType}`} onClick={() => void attempt(preview(d))}>{staff ? "Preview" : "Open"}</Button>
              <Button variant="link" onClick={() => void attempt(download(`resident-documents/${d.id}/download`, d.fileName))}>Download</Button>
              {staff && d.isCurrent && d.status !== "Verified" && <Button variant="link" onClick={() => void attempt(send("PATCH", `resident-documents/${d.id}/verify`, { status: "Verified" }).then(refresh))}>Verify</Button>}
              {staff && d.isCurrent && d.status !== "Rejected" && <Button variant="link" onClick={() => setRejecting(d)}>Reject</Button>}
            </div>
          </li>
        ))}</ul>
      ) : <EmptyState icon="file" title="No documents yet" />}</Remote>
      {rejecting && <RejectDocument name={rejecting.documentType} close={() => setRejecting(undefined)} reject={async (notes) => { await send("PATCH", `resident-documents/${rejecting.id}/verify`, { status: "Rejected", notes }); setRejecting(undefined); toast("Document rejected"); refresh(); }} />}
    </section>
  );
}
