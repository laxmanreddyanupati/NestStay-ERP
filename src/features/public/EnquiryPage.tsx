import { useEffect, useRef, useState } from "react";
import { open } from "../../lib/api";
import { inr, today } from "../../lib/format";
import { Alert, Badge, Card, EmptyState, Form, Notice, SelectField, Skeleton, TextField } from "../../ui";

type Listing = { tenant: string; properties: { id: number; name: string; location: string; gender: string; site: string | null; rooms: { capacity: number; rent: number; isAc: boolean; available: number }[] }[] };

export default function EnquiryPage({ slug }: { slug: string }) {
  const [listing, setListing] = useState<Listing>();
  const [error, setError] = useState("");
  const [sent, setSent] = useState("");
  const opened = useRef(Date.now());
  const path = `public/properties/${encodeURIComponent(slug)}`;
  useEffect(() => { open<Listing>(path).then(setListing).catch((e) => setError(e.message)); }, [path]);
  return (
    <main className="public">
      <header><span className="brand-mark" aria-hidden="true">N</span><h1>{listing?.tenant ?? "NestStay"}</h1></header>
      {error && <Alert>{error}</Alert>}
      {!listing && !error && <Skeleton />}
      {listing && <>
        {!listing.properties.length && <EmptyState icon="building" title="No properties are listed yet" />}
        <div className="grid two">{listing.properties.map((p) => {
          const free = p.rooms.filter((r) => r.available > 0);
          return (
            <Card key={p.id} title={p.name} action={<Badge tone={free.length ? "good" : "neutral"}>{free.length ? `${free.reduce((n, r) => n + r.available, 0)} beds free` : "Full"}</Badge>}>
              <p className="quiet">{p.location} · {p.gender}{p.site && <> · <a href={`#/stay/${p.site}`}>Photos and details</a></>}</p>
              {free.length ? <ul className="queue">{free.map((r, i) => <li key={i}><span>{r.capacity === 1 ? "Single" : `${r.capacity} sharing`} · {r.isAc ? "AC" : "Non-AC"}</span><small>{inr(r.rent)} a month · {r.available} free</small></li>)}</ul> : <p>Send an enquiry and the property can tell you when a bed is free.</p>}
            </Card>
          );
        })}</div>
        {listing.properties.length > 0 && (
          <Card title="Send an enquiry">
            {sent ? <Notice>{sent}</Notice> : (
              <Form submit="Send enquiry" onSubmit={async (v) => { const r = await open<{ reference: string; message: string }>(`${path}/enquiries`, { name: v.name, phone: v.phone, email: v.email || null, propertyId: Number(v.propertyId), sharing: v.sharing || null, expectedJoiningDate: v.date || null, website: v.website, seconds: Math.round((Date.now() - opened.current) / 1000) }); setSent(`${r.message} Your reference is ${r.reference}.`); }}>
                <TextField label="Your name" name="name" autoComplete="name" maxLength={100} /><TextField label="Phone" name="phone" type="tel" autoComplete="tel" maxLength={30} /><TextField label="Email" name="email" type="email" autoComplete="email" optional />
                <SelectField label="Property" name="propertyId" options={listing.properties.map((p) => ({ value: p.id, label: p.name }))} /><SelectField label="Sharing" name="sharing" options={["Single", "Double", "Triple", "Four-sharing"]} placeholder="No preference" optional /><TextField label="Move-in date" name="date" type="date" min={today()} optional />
                <div className="trap" aria-hidden="true"><label>Website<input name="website" tabIndex={-1} autoComplete="off" /></label></div>
              </Form>
            )}
          </Card>
        )}
      </>}
    </main>
  );
}
