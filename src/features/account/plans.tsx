import { inr } from "../../lib/format";
import { Icon } from "../../ui";

export type Item = { key: string; name: string; help: string };
export type Terms = {
  plan: string; monthlyPrice: number | null; annualPrice: number | null; properties: number | null; beds: number | null; staff: number | null; storageMb: number | null; notifications: number | null; automations: number | null;
  modules: string[]; features: string[]; support: string;
};
export type Plan = { id: number; key: string; name: string; tagline: string; isTrial: boolean; trialDays: number; terms: Terms; sortOrder: number; version: number; saving: number };
export type Catalog = { plans: Plan[]; modules: Item[]; features: Item[] };
export type Cycle = "Monthly" | "Annual";

export const priceOf = (terms: Terms, cycle: Cycle) => (cycle === "Annual" ? terms.annualPrice : terms.monthlyPrice);
export const storage = (mb: number) => (mb >= 1024 ? `${(mb / 1024).toLocaleString("en-IN", { maximumFractionDigits: 1 })} GB` : `${mb} MB`);
const many = (value: number | null, one: string, more = one + "s") => (value === null ? `Unlimited ${more}` : `${value.toLocaleString("en-IN")} ${value === 1 ? one : more}`);
export const limits = (t: Terms) => [
  many(t.properties, "property", "properties"), many(t.beds, "bed"), many(t.staff, "staff account"), t.storageMb === null ? "Unlimited storage" : `${storage(t.storageMb)} of storage`, `${many(t.notifications, "message")} a month`, t.automations === null ? "Any number of automations" : `${many(t.automations, "automation")} at a time`,
];

// The same card on the website and on the owner's plan page.
export function PlanCard({ plan, cycle, catalog, mark, children }: { plan: Plan; cycle: Cycle; catalog: Pick<Catalog, "modules" | "features">; mark?: string; children?: React.ReactNode }) {
  const price = priceOf(plan.terms, cycle), all = plan.terms.modules.length === catalog.modules.length;
  const missing = catalog.modules.filter((m) => !plan.terms.modules.includes(m.key)), extras = catalog.features.filter((f) => plan.terms.features.includes(f.key));
  return (
    <li className={mark ? "plan marked" : "plan"}>
      <div className="plan-head"><h3>{plan.name}</h3>{mark && <span className="badge good">{mark}</span>}</div>
      <p className="quiet">{plan.tagline}</p>
      <p className="plan-price">{plan.isTrial ? <><strong>Free</strong> <small>for {plan.trialDays} days</small></> : price === null ? <><strong>Not sold</strong> <small>with {cycle.toLowerCase()} billing</small></> : <><strong>{inr(price)}</strong> <small>{cycle === "Annual" ? "a year" : "a month"}</small></>}</p>
      {cycle === "Annual" && plan.saving > 0 && price !== null && <p className="saving">{plan.saving}% less than paying monthly</p>}
      <ul className="ticks">{limits(plan.terms).map((l) => <li key={l}><Icon name="check" size={14} />{l}</li>)}<li><Icon name="check" size={14} />{all ? "Every module" : "Residents, rooms, rent, receipts and complaints"}</li>{extras.map((f) => <li key={f.key}><Icon name="check" size={14} />{f.name}</li>)}<li><Icon name="check" size={14} />{plan.terms.support} support</li></ul>
      {!all && <details><summary>Modules in {plan.name}</summary><p className="quiet"><b>Included:</b> {catalog.modules.filter((m) => plan.terms.modules.includes(m.key)).map((m) => m.name).join(", ") || "the basics only"}.</p><p className="quiet"><b>Not included:</b> {missing.map((m) => m.name).join(", ")}.</p></details>}
      {children && <div className="plan-foot">{children}</div>}
    </li>
  );
}
