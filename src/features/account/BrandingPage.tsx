import { useState } from "react";
import { send } from "../../lib/api";
import { day } from "../../lib/format";
import { usePrivateImage, useResource } from "../../lib/hooks";
import { Badge, Card, Form, Notice, PageHeader, Remote, TextField, useToast } from "../../ui";
import { NotIncluded } from "./state";

type Settings = { name: string; color: string; accent: string; footer: string; supportEmail: string; supportPhone: string; logo: boolean; included: boolean; domain: { name: string | null; included: boolean; record: string | null; value: string; verifiedAt: string | null } };
const GREEN = "#123D32", GOLD = "#D4AF77";

const light = (hex: string) => { const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((c) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4)); return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
// The contrast ratio from the accessibility guidelines, from 1 to 21. The server checks it again.
export const contrast = (a: string, b: string) => { const [x, y] = [light(a), light(b)]; return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };

export default function BrandingPage() {
  const settings = useResource<Settings>("branding/settings");
  return <><PageHeader title="Branding" sub="Your name, logo and colours on the resident portal, property pages, invoices, receipts, agreements and emails." />
    <Remote resource={settings} rows={6}>{(s) => <>
      {!s.included && <NotIncluded name="Your own branding">{s.name ? "Your branding is saved and comes back with a plan that includes it. Until then residents see the NestStay name." : "With it, residents and guests see your name, logo and colours instead of NestStay's."}</NotIncluded>}
      <Editor key={`${s.name}${s.color}${s.accent}${s.logo}`} settings={s} saved={settings.reload} />
      <Domain settings={s} saved={settings.reload} />
    </>}</Remote></>;
}

function Editor({ settings: s, saved }: { settings: Settings; saved: () => void }) {
  const [name, setName] = useState(s.name), [color, setColor] = useState(s.color || GREEN), [accent, setAccent] = useState(s.accent || GOLD);
  const [version, setVersion] = useState(0);
  const logo = usePrivateImage(s.logo && s.included ? `branding/logo?v=${version}` : null);
  const toast = useToast();
  const onColor = contrast(color, "#FFFFFF"), onAccent = contrast(accent, color), fine = onColor >= 4.5 && onAccent >= 3;
  return <div className="grid two">
    <Card title="Name and colours"><Form submit="Save branding" disabled={!s.included || !fine} onSubmit={async (v) => { await send("PUT", "branding", { ...v, color, accent }); toast("Branding saved. Reload the page to see it in the menu."); saved(); }}>
      <TextField label="Name residents see" name="name" maxLength={60} value={name} onChange={(e) => setName(e.target.value)} wide />
      <TextField label="Main colour" name="color" type="color" value={color} onChange={(e) => setColor(e.target.value.toUpperCase())} hint={onColor >= 4.5 ? "White text is readable on it" : "Too light for white text. Choose a darker colour."} />
      <TextField label="Accent colour" name="accent" type="color" value={accent} onChange={(e) => setAccent(e.target.value.toUpperCase())} hint={onAccent >= 3 ? "Stands out from the main colour" : "Too close to the main colour. Choose one that stands out."} />
      <TextField label="Contact email" name="supportEmail" type="email" maxLength={256} defaultValue={s.supportEmail} optional /><TextField label="Contact phone" name="supportPhone" type="tel" maxLength={30} defaultValue={s.supportPhone} optional />
      <TextField label="Closing line on documents" name="footer" maxLength={200} defaultValue={s.footer} optional wide />
    </Form></Card>
    <div className="stack">
      <Card title="Preview"><div className="brand-preview" style={{ background: color }}>{logo ? <img src={logo} alt="Your logo" /> : <span style={{ background: accent, color }} aria-hidden="true">{(name || "N")[0].toUpperCase()}</span>}<strong>{name || "Your name"}</strong><small style={{ color: accent }}>My stay</small></div><p className="quiet">The menu of the resident portal. Documents and emails use the same colours.</p></Card>
      <Card title="Logo"><Form submit="Upload logo" plain disabled={!s.included} onSubmit={async (_, form) => { await send("PUT", "branding/logo", form); setVersion((v) => v + 1); toast("Logo saved"); saved(); }}><TextField label="Image" name="file" type="file" accept="image/png,image/jpeg" hint="PNG or JPEG, up to 300 KB. A square works best." wide /></Form></Card>
    </div>
  </div>;
}

function Domain({ settings: { domain: d }, saved }: { settings: Settings; saved: () => void }) {
  const toast = useToast();
  return <Card title="Your own web address" action={d.name ? <Badge tone={d.verifiedAt ? "good" : "warn"}>{d.verifiedAt ? "Checked" : "Waiting for a check"}</Badge> : undefined}>
    <p>Write down the address you want for your property pages. NestStay checks that you own it and then switches it on with you. Saving it here does not change your domain.</p>
    <Form className="inline" submit="Save address" plain disabled={!d.included} onSubmit={async (v) => { await send("PUT", "branding/domain", { domain: v.domain }); toast(v.domain ? "Address saved" : "Address removed"); saved(); }}><TextField label="Web address" name="domain" maxLength={200} defaultValue={d.name ?? ""} placeholder="stay.example.com" hint={d.included ? undefined : "Your plan does not include this"} optional wide /></Form>
    {d.name && !d.verifiedAt && <><p>To show that the domain is yours, add this TXT record where you manage it:</p><dl className="details"><div><dt>Name</dt><dd><code>{d.record}</code></dd></div><div><dt>Value</dt><dd><code>{d.value}</code></dd></div></dl></>}
    {d.verifiedAt && <Notice>{`Checked on ${day(d.verifiedAt)}. Support will contact you about switching it on.`}</Notice>}
  </Card>;
}
