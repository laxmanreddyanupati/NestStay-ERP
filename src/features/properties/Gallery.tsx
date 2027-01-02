import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send, type Paged } from "../../lib/api";
import { optimize } from "../../lib/image";
import { usePrivateImage, useReloadOn, useResource } from "../../lib/hooks";
import { Badge, Button, Card, Confirm, EmptyState, Form, PageHeader, Remote, SelectField, TextField, useToast } from "../../ui";
import type { RecordRow } from "../operations/RecordsPage";

type Photo = { id: number; propertyId: number; kind: string; targetId: number | null; caption: string; isPublic: boolean };
const KINDS = ["Property", "Room", "Amenity", "Menu"];

export default function Gallery() {
  const { properties, propertyId, revision, changed } = useWorkspace();
  const [chosen, setChosen] = useState<number>();
  const property = propertyId ?? chosen ?? properties[0]?.id;
  const [kind, setKind] = useState("Property");
  const [removing, setRemoving] = useState<Photo>();
  const photos = useResource<Paged<Photo>>(property ? "property-photos" + query({ propertyId: property, page: 1, pageSize: 100 }) : null);
  useReloadOn(revision, photos.reload);
  const rooms = useResource<Paged<{ id: number; number: string }>>(kind === "Room" && property ? "rooms" + query({ propertyId: property, page: 1, pageSize: 100, sort: "number" }) : null);
  const module = kind === "Menu" ? "menu" : kind === "Amenity" ? "amenities" : null;
  const records = useResource<Paged<RecordRow>>(module ? `records/${module}` + query({ page: 1, pageSize: 100 }) : null);
  const targets = kind === "Room" ? (rooms.data?.items ?? []).map((r) => ({ value: r.id, label: `Room ${r.number}` })) : (records.data?.items ?? []).filter((r) => r.propertyId === null || r.propertyId === property).map((r) => ({ value: r.id, label: r.data.name || r.data.day || `#${r.id}` }));
  const toast = useToast();
  if (!properties.length) return <><PageHeader title="Photo library" /><EmptyState icon="building" title="Add a property first" /></>;
  return (
    <>
      <PageHeader title="Photo library" sub="Residents see these photos. Room photos go only to that room's residents. Visitors to your public page see only the ones you turn on.">
        {!propertyId && properties.length > 1 && <select className="property" aria-label="Photo library property" value={property} onChange={(e) => setChosen(Number(e.target.value))}>{properties.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select>}
      </PageHeader>
      <Card title="Add a photo">
        <Form submit="Upload photo" onSubmit={async (v, form) => {
          const upload = new FormData();
          upload.append("file", await optimize(form.get("photo") as File));
          for (const [k, value] of Object.entries({ propertyId: String(property), kind, caption: v.caption, ...(v.targetId ? { targetId: v.targetId } : {}) })) upload.append(k, value);
          await send("POST", "property-photos", upload);
          toast("Photo added to the resident gallery");
          changed();
        }}>
          <SelectField label="Photo of" name="kind" options={KINDS} value={kind} onChange={(e) => setKind(e.target.value)} />
          {kind !== "Property" && <SelectField key={kind} label={kind} name="targetId" placeholder="Select…" defaultValue="" options={targets} />}
          <TextField label="Caption" name="caption" maxLength={120} />
          <TextField label="Image" name="photo" type="file" accept="image/jpeg,image/png,image/webp" />
        </Form>
      </Card>
      <Remote resource={photos}>{(list) => list.items.length ? <ul className="gallery">{list.items.map((p) => <li key={p.id}><Thumb photo={p} /><strong>{p.caption}</strong><span><Badge tone="neutral">{p.kind}</Badge>{p.isPublic && <Badge tone="good">Public page</Badge>}</span><Button variant="link" aria-label={`${p.isPublic ? "Hide" : "Show"} ${p.caption} on the public page`} onClick={() => void send("PUT", `property-photos/${p.id}/public`, { isPublic: !p.isPublic }).then(() => { toast(p.isPublic ? "Hidden from the public page" : "Shown on the public page"); changed(); }).catch((e) => toast(e.message))}>{p.isPublic ? "Hide from public page" : "Show on public page"}</Button>{p.isPublic && p.kind === "Property" && <Button variant="link" aria-label={`Use ${p.caption} as the logo`} onClick={() => void send("PUT", `properties/${p.propertyId}/profile`, { logoPhotoId: p.id }).then(() => toast("This is now the property's logo")).catch((e) => toast(e.message))}>Use as logo</Button>}<Button variant="link" aria-label={`Remove ${p.caption}`} onClick={() => setRemoving(p)}>Remove</Button></li>)}</ul> : <EmptyState icon="image" title="No photos for this property yet" />}</Remote>
      {removing && <Confirm title={`Remove ${removing.caption}?`} submit="Remove photo" onClose={() => setRemoving(undefined)} onConfirm={async () => { await send("DELETE", `property-photos/${removing.id}`); setRemoving(undefined); toast("Photo removed"); changed(); }}>Residents will no longer see it. This cannot be undone.</Confirm>}
    </>
  );
}

function Thumb({ photo }: { photo: Photo }) {
  const url = usePrivateImage(`property-photos/${photo.id}`);
  return url ? <img src={url} alt={photo.caption} /> : <span className="placeholder" aria-hidden="true" />;
}
