import { useEffect, useRef, useState, type CSSProperties } from "react";
import { open, publicUrl } from "../../lib/api";
import { day, inr, today } from "../../lib/format";
import { Alert, Badge, Button, Card, Form, Icon, Notice, SelectField, Skeleton, Tabs, TextAreaField, TextField } from "../../ui";
import { indiaInstant, indiaNow } from "../stays/common";

type Category = { name: string; sharing: number; isAc: boolean; rentFrom: number; rentTo: number; deposit: number; available: number; opening: number; openingFrom: string | null; amenities: string[] };
type Site = {
  name: string; type: string; description: string; phone: string; email: string; whatsApp: string | null; address: string; city: string; state: string; pincode: string; mapUrl: string; amenities: string[]; food: string; checkInTime: string; checkOutTime: string; noticeDays: number; depositPolicy: string; visitorPolicy: string; houseRules: string;
  brand?: { name: string; color: string; accent: string; footer: string; own: boolean }; faqs: { question: string; answer: string }[]; logo: number | null; photos: { id: number; kind: string; caption: string }[]; categories: Category[];
};
const MODES = ["Ask a question", "Book a visit", "Request a room"] as const;
const KIND = { "Ask a question": "Enquiry", "Book a visit": "Visit", "Request a room": "Booking" } as const;
const clock = (t: string) => { const [h, m] = t.split(":").map(Number); return `${h % 12 || 12}${m ? ":" + String(m).padStart(2, "0") : ""} ${h < 12 ? "am" : "pm"}`; };
const TYPES: Record<string, string> = { Men: "Men's residence", Women: "Women's residence", Student: "Student residence", "Co-living": "Co-living residence" };

export default function PropertySite({ value: slug }: { value: string }) {
  const [site, setSite] = useState<Site>();
  const [error, setError] = useState("");
  const [mode, setMode] = useState<(typeof MODES)[number]>("Ask a question");
  const [room, setRoom] = useState("");
  const [sent, setSent] = useState("");
  const form = useRef<HTMLElement>(null), opened = useRef(Date.now());
  const path = `public/stays/${encodeURIComponent(slug)}`;
  useEffect(() => { open<Site>(path).then((s) => { setSite(s); document.title = `${s.name}, ${s.city}`; }).catch((e) => setError(e.message)); return () => { document.title = "NestStay"; }; }, [path]);
  const ask = (next: (typeof MODES)[number], category = "") => { setMode(next); setRoom(category); setSent(""); form.current?.scrollIntoView({ behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" }); };
  if (error) return <main className="public"><h1>This page is not available</h1><Alert>{error}</Alert></main>;
  if (!site) return <main className="public"><Skeleton rows={5} label="Loading this property…" /></main>;
  const photo = (id: number) => publicUrl(`${path}/photos/${id}`), hero = site.photos.find((p) => p.kind === "Property");
  const where = [site.address, site.city, site.state, site.pincode].filter(Boolean).join(", ");
  const policies: [string, string][] = [["Deposit", site.depositPolicy], ["Notice period", `${site.noticeDays} days`], ["Visitors", site.visitorPolicy], ["Check-in and check-out", site.checkInTime && site.checkOutTime ? `Check in from ${clock(site.checkInTime)}, check out by ${clock(site.checkOutTime)}` : ""], ["Food", site.food], ["House rules", site.houseRules]];
  return (
    <main className="site" style={site.brand?.own ? { "--accent": site.brand.color, "--brand": site.brand.color } as CSSProperties : undefined}>
      {/* Without an approved photo the header is plain. A stock picture would pass for the real building. */}
      <header className={hero ? "site-hero" : "site-hero plain"} style={hero ? { backgroundImage: `url("${photo(hero.id)}")` } : undefined}><div>
        {site.logo && <img className="site-logo" src={photo(site.logo)} alt={`${site.name} logo`} />}
        <span className="place">{TYPES[site.type] ?? site.type} in {site.city}</span>
        <h1>{site.name}</h1>
        <div className="actions"><Button variant="primary" onClick={() => ask("Book a visit")}>Book a visit</Button>{site.whatsApp && <a className="btn ghost" href={site.whatsApp} target="_blank" rel="noopener noreferrer">Chat on WhatsApp</a>}<a className="btn ghost" href={`tel:${site.phone}`}>Call {site.phone}</a></div>
      </div></header>
      <section aria-label="About"><p className="prose" style={{ maxWidth: "68ch", fontSize: 16 }}>{site.description}</p></section>
      <section aria-labelledby="rooms"><h2 id="rooms">Rooms and rent</h2>
        {site.categories.length ? <ul className="rooms-offer">{site.categories.map((c) => (
          <li key={c.name}><h3>{c.name}</h3><span className="price">{inr(c.rentFrom)}{c.rentTo > c.rentFrom ? ` to ${inr(c.rentTo)}` : ""} <small>a month</small></span>
            <span>{c.deposit > 0 ? `${inr(c.deposit)} deposit` : "Ask about the deposit"}</span>
            <span><Badge tone={c.available ? "good" : "neutral"}>{c.available ? `${c.available} ${c.available === 1 ? "bed" : "beds"} available` : "Full now"}</Badge>{!c.available && c.opening > 0 && <small> A bed opens on {day(c.openingFrom)}</small>}</span>
            {c.amenities.length > 0 && <small>{c.amenities.join(" · ")}</small>}
            <Button variant={c.available ? "primary" : "secondary"} aria-label={`${c.available ? "Request this room" : "Ask to be told"}: ${c.name}`} onClick={() => ask(c.available ? "Request a room" : "Ask a question", c.name)}>{c.available ? "Request this room" : "Ask to be told"}</Button></li>
        ))}</ul> : <p>Contact the property for room types and rent.</p>}
      </section>
      {site.amenities.length > 0 && <section aria-labelledby="amenities"><h2 id="amenities">Amenities</h2><ul className="tags">{site.amenities.map((a) => <li key={a}>{a}</li>)}</ul></section>}
      {site.photos.length > 0 && <section aria-labelledby="photos"><h2 id="photos">Photos</h2><div className="site-photos">{site.photos.map((p) => <figure key={p.id}><img src={photo(p.id)} alt={p.caption || site.name} loading="lazy" decoding="async" /><figcaption>{p.caption}</figcaption></figure>)}</div></section>}
      <section ref={form} aria-labelledby="contact"><h2 id="contact">Visit or book</h2>
        <div className="grid two">
          <Card>{sent ? <><Notice>{sent}</Notice><Button onClick={() => { setSent(""); opened.current = Date.now(); }}>Send another request</Button></> : <>
            <Tabs label="What would you like to do?" options={MODES} value={mode} onChange={setMode} />
            <Form submit={mode === "Book a visit" ? "Book visit" : mode === "Request a room" ? "Send booking request" : "Send question"} onSubmit={async (v) => {
              const category = site.categories.find((c) => c.name === v.category);
              const r = await open<{ reference: string; message: string }>(`${path}/requests`, {
                kind: KIND[mode], name: v.name, phone: v.phone, email: v.email || null, sharing: category ? ["", "Single", "Double", "Triple", "Four-sharing"][category.sharing] ?? category.name : null, cooling: category ? (category.isAc ? "AC" : "Non-AC") : null, date: v.date || null, visitAt: v.visitAt ? indiaInstant(v.visitAt) : null, message: v.message || null,
                website: v.website, seconds: Math.round((Date.now() - opened.current) / 1000),
              });
              setSent(`${r.message} Your reference is ${r.reference}.`);
            }}>
              <TextField label="Your name" name="name" autoComplete="name" maxLength={100} />
              <TextField label="Mobile number" name="phone" type="tel" autoComplete="tel" maxLength={30} />
              <TextField label="Email" name="email" type="email" autoComplete="email" optional />
              <SelectField key={room} label="Room type" name="category" placeholder="No preference" defaultValue={room} optional={mode !== "Request a room"} options={site.categories.map((c) => c.name)} />
              {mode === "Book a visit" && <TextField label="Visit date and time" name="visitAt" type="datetime-local" min={indiaNow(60)} hint="Between 8 am and 8 pm" />}
              <TextField label="Joining date" name="date" type="date" min={today()} optional={mode !== "Request a room"} />
              <TextAreaField label="Message" name="message" maxLength={300} optional />
              {/* People cannot see or reach this. Automated form fillers complete it. */}
              <div className="trap" aria-hidden="true"><label>Website<input name="website" tabIndex={-1} autoComplete="off" /></label></div>
            </Form>
            <p className="quiet">Your details go only to {site.name}.</p>
          </>}</Card>
          <div className="stack">
            <Card title="Location"><p>{where}</p>{site.mapUrl && <a href={site.mapUrl} target="_blank" rel="noopener noreferrer">Open in maps</a>}<p><a href={`tel:${site.phone}`}>{site.phone}</a>{site.email && <> · <a href={`mailto:${site.email}`}>{site.email}</a></>}</p></Card>
            <Card title="Good to know"><dl className="stack">{policies.filter(([, v]) => v).map(([k, v]) => <div key={k}><dt className="quiet">{k}</dt><dd className="prose">{v}</dd></div>)}</dl></Card>
          </div>
        </div>
      </section>
      {site.faqs.length > 0 && <section className="faq" aria-labelledby="faq"><h2 id="faq">Questions people ask</h2>{site.faqs.map((f) => <details key={f.question}><summary>{f.question}</summary><p className="prose">{f.answer}</p></details>)}</section>}
      <footer><Icon name="building" size={14} /> {site.brand?.own ? `${site.name}. ${site.brand.footer || site.brand.name}` : `${site.name}. Listed with NestStay.`}</footer>
    </main>
  );
}
