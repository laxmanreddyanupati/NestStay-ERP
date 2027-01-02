import { useEffect, useRef, useState } from "react";
import { open } from "../../lib/api";
import { Alert, Button, Form, Icon, Notice, Skeleton, Tabs, TextAreaField, TextField, type IconName } from "../../ui";
import { PlanCard, priceOf, type Catalog, type Cycle } from "../account/plans";
import "./website.css";

const PARTS: [IconName, string, string][] = [
  ["bed", "Every bed, on one board", "See who sleeps where, what is free today and what opens next. Move someone with two taps."], ["receipt", "Rent without the notebook", "Invoices are raised on your due day. Cash, UPI and online payments are matched, with a numbered receipt each time."],
  ["users", "A portal for residents", "They see their balance, pay, ask for repairs, skip a meal and give notice, from their own phone."], ["wrench", "Repairs that get finished", "A complaint goes to the right person, with photos, a target time and a record of what was done."],
  ["meal", "Kitchen, laundry and stock", "Plan meals from who is really eating, follow laundry bags and know when the rice runs low."], ["shield", "Each person sees their part", "A warden, a cook and an accountant each get their own screens. You keep the full picture and the audit log."],
];
const AUTOMATIC = ["Rent invoices on your due day", "Reminders before and after rent is due", "Late fees by your own rules", "Repairs assigned and escalated", "A summary of the day, every day", "Notice of vacancies and matching enquiries", "Cleaning and servicing tasks", "Agreements that are about to end"];
const MONEY: [string, string][] = [["What came in", "By day, method and property"], ["What you earned", "Apart from the cash you collected"], ["What is unpaid", "By person and by age"], ["What you hold", "Deposits, kept away from income"], ["What you spent", "With bills, approvals and vendors"]];
const QUESTIONS: [string, string][] = [
  ["Do I need to install anything?", "No. NestStay works in the browser of a phone, tablet or computer. You can add it to your home screen."],
  ["Can I bring my present records?", "Yes. Properties, rooms, residents and unpaid balances can be imported from a spreadsheet. You see every line and any problem before anything is saved."],
  ["What happens when the free trial ends?", "Nothing is charged and nothing is deleted. You can still sign in, see your records, download them and choose a plan."],
  ["Who can see my residents' details?", "You and the people you allow. Our support team cannot open your records unless you give permission for a limited time, and every look is written in your audit log."],
  ["Does my residents' rent go through NestStay?", "No. Online rent payments use your own payment account and go to you. Your subscription is paid separately."],
  ["Can I leave?", "Yes. You can cancel at any time and download your records as spreadsheets."],
];
const start = (plan?: string) => `#start${plan ? `&plan=${encodeURIComponent(plan)}` : ""}`;

export default function Website() {
  const [catalog, setCatalog] = useState<Catalog>(), [failed, setFailed] = useState("");
  const [cycle, setCycle] = useState<Cycle>("Monthly"), [ask, setAsk] = useState<"Request a demo" | "Write to us">("Request a demo");
  const form = useRef<HTMLElement>(null);
  const load = () => { setFailed(""); open<Catalog>("public/plans").then(setCatalog).catch((e) => setFailed(e.message)); };
  useEffect(() => { document.title = "NestStay, software for hostels, PGs and co-living"; load(); return () => { document.title = "NestStay"; }; }, []);
  const go = (id: string) => document.getElementById(id)?.scrollIntoView({ behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
  const contact = (kind: typeof ask) => { setAsk(kind); form.current?.scrollIntoView({ behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" }); };
  const trial = catalog?.plans.find((p) => p.isTrial), paid = catalog?.plans.filter((p) => !p.isTrial && (p.terms.monthlyPrice !== null || p.terms.annualPrice !== null)) ?? [];
  const begin = trial ? `Start ${trial.trialDays} days free` : "Create your account";
  return (
    <div className="web">
      <a className="skip" href="#web-main" onClick={(e) => { e.preventDefault(); document.getElementById("web-main")?.focus(); }}>Skip to content</a>
      <header className="web-top"><span className="brand"><span className="brand-mark" aria-hidden="true">N</span><span>Nest<em>Stay</em></span></span>
        <nav aria-label="Website">{[["what", "What it does"], ["money", "Money"], ["plans", "Plans"], ["questions", "Questions"]].map(([id, name]) => <button type="button" key={id} onClick={() => go(id)}>{name}</button>)}</nav>
        <a className="btn ghost" href="#login">Sign in</a></header>

      <main id="web-main" tabIndex={-1}>
        <section className="web-hero"><div><p className="kicker">For hostels, PGs and co-living homes</p><h1>Run the house. Not the paperwork.</h1><p className="lead">Beds, rent, repairs, meals and people, kept in one calm place that your whole team and your residents can use.</p>
          <div className="tools"><a className="btn gold" href={start(trial?.key)}>{begin}</a><Button className="ghost" onClick={() => contact("Request a demo")}>Request a demo</Button></div>{trial && <p className="fine">No card needed. Nothing is charged when the trial ends.</p>}</div>
          <Floor /></section>

        <section id="what" aria-labelledby="what-h"><h2 id="what-h">One house, many jobs</h2><p className="lead">Most of a day in a PG is small things: a key, a tap, a bill, a new face at the door. NestStay keeps each of them from getting lost.</p>
          <ul className="web-parts">{PARTS.map(([icon, name, text]) => <li key={name}><Icon name={icon} size={22} /><h3>{name}</h3><p>{text}</p></li>)}</ul></section>

        <section className="web-dark" aria-labelledby="auto-h"><div><h2 id="auto-h">It does the remembering</h2><p className="lead">Switch on what you want. Each one shows what it did, when, and for whom, and you can change or stop it at any time.</p></div><ul className="ticks">{AUTOMATIC.map((a) => <li key={a}><Icon name="check" size={16} />{a}</li>)}</ul></section>

        <section id="money" className="web-split" aria-labelledby="money-h"><div><h2 id="money-h">Money you can explain</h2><p className="lead">Collected cash is not the same as income, and a deposit is neither. NestStay keeps them apart, so the figures still make sense at the end of the year.</p><p>Close a stay with a settlement that shows every charge, deduction and refund. Match your bank statement. Send reports to your accountant as Excel or PDF.</p></div>
          <dl>{MONEY.map(([name, text]) => <div key={name}><dt>{name}</dt><dd>{text}</dd></div>)}</dl></section>

        <section id="plans" aria-labelledby="plans-h"><div className="card-head"><h2 id="plans-h">Plans</h2>{paid.length > 0 && <div className="segmented" role="group" aria-label="Billing period">{(["Monthly", "Annual"] as const).map((c) => <button type="button" key={c} aria-pressed={cycle === c} onClick={() => setCycle(c)}>{c}</button>)}</div>}</div>
          {failed ? <Alert onRetry={load}>{failed}</Alert> : !catalog ? <Skeleton rows={4} label="Loading plans…" /> : <>
            {(trial || paid.length > 0) && <ul className="plans">{[...(trial ? [trial] : []), ...paid].map((p) => <PlanCard key={p.id} plan={p} cycle={cycle} catalog={catalog}>{(p.isTrial || priceOf(p.terms, cycle) !== null) && <a className={p.isTrial ? "btn primary" : "btn"} href={start(p.key)}>{p.isTrial ? "Start free" : `Start with ${p.name}`}</a>}</PlanCard>)}</ul>}
            {!paid.length && <p>Our prices are being finalised. <Button variant="link" onClick={() => contact("Write to us")}>Ask us</Button> and we will tell you what fits your property.</p>}
            {paid.length > 0 && <p className="quiet">Prices in Indian rupees, for one business. Any tax is shown before you pay.</p>}</>}</section>

        <section id="questions" className="faq" aria-labelledby="q-h"><h2 id="q-h">Questions people ask</h2>{QUESTIONS.map(([q, a]) => <details key={q}><summary>{q}</summary><p>{a}</p></details>)}</section>

        <section ref={form} className="web-split" aria-labelledby="talk-h"><div><h2 id="talk-h">Talk to us</h2><p className="lead">Tell us about your property. We use your details only to answer you.</p></div><Contact mode={ask} onMode={setAsk} /></section>
      </main>
      <footer className="web-foot"><span className="brand"><span className="brand-mark" aria-hidden="true">N</span><span>Nest<em>Stay</em></span></span><nav aria-label="Footer"><a href={start(trial?.key)}>Create an account</a><a href="#login">Sign in</a></nav></footer>
    </div>
  );
}

// A drawing of the bed board, not a photo of a real place. The counts are plainly an example.
function Floor() {
  const rooms = [[1, 1, 0], [1, 1], [1, 2, 1], [0, 1], [1, 1, 1], [1, 0]];
  return <figure className="web-floor"><div role="img" aria-label="Example of a floor: six rooms, each bed shown as occupied, free or leaving soon">{rooms.map((beds, i) => <div key={i}><b>{101 + i}</b><span>{beds.map((b, n) => <i key={n} className={["free", "taken", "leaving"][b]} />)}</span></div>)}</div><figcaption><span><i className="taken" />Occupied</span><span><i className="free" />Free</span><span><i className="leaving" />Leaving soon</span><small>Example</small></figcaption></figure>;
}

function Contact({ mode, onMode }: { mode: "Request a demo" | "Write to us"; onMode: (mode: "Request a demo" | "Write to us") => void }) {
  const [sent, setSent] = useState(""), opened = useRef(Date.now()), demo = mode === "Request a demo";
  if (sent) return <div className="card"><Notice>{sent}</Notice></div>;
  return <div className="card"><Tabs label="What would you like?" options={["Request a demo", "Write to us"] as const} value={mode} onChange={onMode} />
    <Form submit={demo ? "Request a demo" : "Send"} onSubmit={async (v) => { const r = await open<{ message: string }>("public/leads", { kind: demo ? "Demo" : "Contact", name: v.name, email: v.email, phone: v.phone || null, business: v.business || null, beds: v.beds ? Number(v.beds) : null, message: v.message, website: v.website, seconds: Math.round((Date.now() - opened.current) / 1000) }); setSent(r.message); }}>
      <TextField label="Your name" name="name" maxLength={100} autoComplete="name" /><TextField label="Email" name="email" type="email" maxLength={256} autoComplete="email" /><TextField label="Mobile number" name="phone" type="tel" maxLength={30} autoComplete="tel" optional />
      {demo && <><TextField label="Property name" name="business" maxLength={150} autoComplete="organization" optional /><TextField label="Number of beds" name="beds" type="number" min={1} max={100000} optional /></>}
      <TextAreaField label={demo ? "What would you like to see?" : "Your message"} name="message" maxLength={2000} rows={4} wide />
      <div className="trap" aria-hidden="true"><label>Website<input name="website" tabIndex={-1} autoComplete="off" /></label></div>
    </Form></div>;
}
