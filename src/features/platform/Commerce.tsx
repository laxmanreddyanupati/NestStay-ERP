import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, inr, moment, plural } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, CheckField, Dialog, EmptyState, Form, PageHeader, Remote, SelectField, Tabs, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import { limits, type Item, type Plan, type Terms } from "../account/plans";

// ---- What customers pay NestStay ----
export function PlatformBillingPage() {
  const { entry, go, user } = useWorkspace();
  const [tab, setTab] = useState<"Invoices" | "Payments">(entry.status === "Payments" ? "Payments" : "Invoices");
  const may = user.role === "SuperAdmin" || !!user.permissions?.includes("businesses");
  const open = (r: Row) => may && <Button variant="link" aria-label={`Open business ${r.business}`} onClick={() => go("Businesses", { id: r.businessId })}>Open business</Button>;
  return <><PageHeader title="Subscription billing" sub="What businesses pay NestStay. Open a business to record a bank transfer, cancel an invoice or make a refund." />
    <Tabs label="Subscription billing" options={["Invoices", "Payments"] as const} value={tab} onChange={setTab} />
    {tab === "Invoices" ? <DataTable key="i" path="super-admin/invoices" label="Subscription invoices" icon="receipt" search="Search invoices" exportName="Subscription-invoices" initial={entry.status === "Open" ? { status: "Open" } : {}} filters={[{ key: "status", label: "Status", options: ["Open", "Overdue", "Paid", { value: "Void", label: "Cancelled" }] }]}
      columns={[{ key: "number", label: "Invoice" }, { key: "business", label: "Business" }, { key: "planName", label: "Plan", render: (r) => `${r.planName}, ${r.cycle.toLowerCase()}` }, { key: "status", label: "Status", render: (r) => <Badge>{r.status === "Void" ? "Cancelled" : r.status}</Badge> }, { key: "dueOn", label: "Due", render: (r) => day(r.dueOn) }, { key: "total", label: "Total", numeric: true, render: (r) => inr(r.total) }]} empty={{ title: "No invoices yet" }} actions={open} />
      : <DataTable key="p" path="super-admin/payments" label="Subscription payments" icon="card" search="Search payments" exportName="Subscription-payments" filters={[{ key: "status", label: "Status", options: ["Paid", "Failed", { value: "Review", label: "To check" }, { value: "Created", label: "Started" }] }]}
        columns={[{ key: "createdAt", label: "When", render: (r) => moment(r.createdAt) }, { key: "business", label: "Business" }, { key: "invoice", label: "Invoice" }, { key: "method", label: "Method", render: (r) => <>{r.method || "Online"}{r.reference && <small>{r.reference}</small>}</> }, { key: "status", label: "Status", render: (r) => <><Badge tone={r.status === "Paid" ? "good" : r.status === "Created" ? "neutral" : "danger"}>{r.status === "Review" ? "To check" : r.status === "Created" ? "Started" : r.status}</Badge>{r.problem && <small>{r.problem}</small>}</> }, { key: "amount", label: "Amount", numeric: true, render: (r) => inr(r.amount) }]} empty={{ title: "No payments yet" }} actions={open} />}
  </>;
}

// ---- Plans ----
type Row2 = { plan: Plan; isPublished: boolean; isArchived: boolean; forTenantId: number | null; business: string | null; customers: number; onEarlierTerms: number };
type Plans = { plans: Row2[]; modules: Item[]; features: Item[]; support: string[] };
export function PlansPage() {
  const plans = useResource<Plans>("super-admin/plans");
  const [editing, setEditing] = useState<Row2 | "new">();
  const [failed, setFailed] = useState("");
  const toast = useToast();
  const archive = async (row: Row2) => { setFailed(""); try { await send("POST", `super-admin/plans/${row.plan.id}/${row.isArchived ? "restore" : "archive"}`); toast(row.isArchived ? "Plan restored" : "Plan archived. Its customers keep it."); plans.reload(); } catch (e) { setFailed((e as Error).message); } };
  return <><PageHeader title="Plans" sub="Prices, limits and modules. Only published plans with a price are shown on the website. Customers keep the terms they agreed to until they accept new ones."><Button variant="primary" icon="plus" onClick={() => setEditing("new")}>New plan</Button></PageHeader>
    {failed && <Alert>{failed}</Alert>}
    <Remote resource={plans} rows={5}>{(p) => <>
      <ul className="plans">{p.plans.map((row) => <li key={row.plan.id} className={row.isArchived ? "plan faded" : "plan"}>
        <div className="plan-head"><h3>{row.plan.name}</h3><Badge tone={row.isArchived ? "neutral" : row.isPublished ? "good" : "warn"}>{row.isArchived ? "Archived" : row.isPublished ? "Published" : "Draft"}</Badge></div><p className="quiet">{row.business ? `Only for ${row.business}` : row.plan.tagline}</p>
        <p className="plan-price">{row.plan.isTrial ? <><strong>Free</strong> <small>for {plural(row.plan.trialDays, "day")}</small></> : <><strong>{row.plan.terms.monthlyPrice === null ? row.plan.terms.annualPrice === null ? "No price yet" : "Yearly only" : inr(row.plan.terms.monthlyPrice)}</strong> <small>{row.plan.terms.monthlyPrice !== null && "a month"}{row.plan.terms.annualPrice !== null && `${row.plan.terms.monthlyPrice === null ? "" : ", "}${inr(row.plan.terms.annualPrice)} a year`}</small></>}</p>
        <ul className="ticks">{limits(row.plan.terms).map((l) => <li key={l}>{l}</li>)}<li>{row.plan.terms.modules.length} of {p.modules.length} modules</li></ul>
        <p className="quiet">{plural(row.customers, "customer")}{row.onEarlierTerms > 0 && `, ${row.onEarlierTerms} on earlier terms`}. Version {row.plan.version}.</p>
        <div className="plan-foot tools"><Button aria-label={`Change ${row.plan.name}`} onClick={() => setEditing(row)}>Change</Button>{!row.plan.isTrial && <Button variant="link" aria-label={`${row.isArchived ? "Restore" : "Archive"} ${row.plan.name}`} onClick={() => void archive(row)}>{row.isArchived ? "Restore" : "Archive"}</Button>}</div>
      </li>)}</ul>
      {editing && <PlanForm row={editing === "new" ? undefined : editing} lists={p} onClose={() => setEditing(undefined)} saved={() => { setEditing(undefined); toast("Plan saved"); plans.reload(); }} />}
    </>}</Remote></>;
}

const LIMITS: [keyof Terms & string, string, string?][] = [["properties", "Properties"], ["beds", "Beds"], ["staff", "Staff accounts"], ["storageMb", "Storage, MB", "1024 MB is 1 GB"], ["notifications", "Messages a month"], ["automations", "Automations at once"]];
function PlanForm({ row, lists, onClose, saved }: { row?: Row2; lists: Plans; onClose: () => void; saved: () => void }) {
  const plan = row?.plan, terms = plan?.terms, [custom, setCustom] = useState(!!row?.forTenantId);
  const businesses = useResource<{ id: number; name: string }[]>(custom && !row ? "super-admin/businesses" : null);
  const number = (value: string) => (value.trim() === "" ? null : Number(value));
  return <Dialog title={plan ? `Change ${plan.name}` : "New plan"} onClose={onClose} wide><Form submit="Save plan" onCancel={onClose} onSubmit={async (v, form) => {
    const body = { key: plan?.key ?? v.key, name: v.name, tagline: v.tagline, trialDays: plan?.isTrial ? Number(v.trialDays) : 0, published: !!v.published, sortOrder: Number(v.sortOrder || 0), forTenantId: row ? row.forTenantId : custom ? Number(v.forTenantId) : null, version: plan?.version ?? null,
      terms: { plan: v.name, monthlyPrice: plan?.isTrial ? null : number(v.monthlyPrice), annualPrice: plan?.isTrial ? null : number(v.annualPrice), ...Object.fromEntries(LIMITS.map(([key]) => [key, number(v[key])])), modules: form.getAll("modules"), features: form.getAll("features"), support: v.support } };
    await send(plan ? "PUT" : "POST", plan ? `super-admin/plans/${plan.id}` : "super-admin/plans", body); saved();
  }}>
    <TextField label="Name" name="name" maxLength={60} defaultValue={plan?.name} />{!plan && <TextField label="Short key" name="key" maxLength={40} pattern="[a-z0-9\-]{2,40}" hint="Lower-case letters, numbers and hyphens. It cannot change later." />}<TextField label="One line about it" name="tagline" maxLength={160} defaultValue={plan?.tagline} optional wide />
    {plan?.isTrial ? <TextField label="Length in days" name="trialDays" type="number" min={1} max={90} defaultValue={plan.trialDays} /> : <><TextField label="Price a month" name="monthlyPrice" type="number" min={0} step="0.01" defaultValue={terms?.monthlyPrice ?? ""} hint="Empty if not sold monthly" optional /><TextField label="Price a year" name="annualPrice" type="number" min={0} step="0.01" defaultValue={terms?.annualPrice ?? ""} hint="Empty if not sold yearly" optional /></>}
    {LIMITS.map(([key, label, hint]) => <TextField key={key} label={label} name={key} type="number" min={0} defaultValue={(terms?.[key] as number | null | undefined) ?? ""} hint={hint ?? "Empty for no limit"} optional />)}
    <SelectField label="Support" name="support" options={lists.support} defaultValue={terms?.support ?? "Standard"} /><TextField label="Position in the list" name="sortOrder" type="number" defaultValue={plan?.sortOrder ?? 50} optional />
    <fieldset className="checks wide"><legend>Modules</legend><div className="check-grid">{lists.modules.map((m) => <CheckField key={m.key} label={m.name} hint={m.help} name="modules" value={m.key} defaultChecked={!terms || terms.modules.includes(m.key)} />)}</div></fieldset>
    <fieldset className="checks wide"><legend>Extras</legend><div className="check-grid">{lists.features.map((f) => <CheckField key={f.key} label={f.name} hint={f.help} name="features" value={f.key} defaultChecked={!!terms?.features.includes(f.key)} />)}</div></fieldset>
    {!row && <CheckField label="Only for one business" checked={custom} onChange={(e) => setCustom(e.target.checked)} hint="It is not shown to anyone else" />}
    {!row && custom && <SelectField label="Business" name="forTenantId" placeholder="Choose…" options={(businesses.data ?? []).map((b) => ({ value: b.id, label: b.name }))} hint={businesses.error || undefined} />}
    <CheckField label="Published" name="published" value="yes" defaultChecked={row?.isPublished} hint="Customers can choose it" />
  </Form>{row && row.customers > 0 && <p className="quiet">{plural(row.customers, "customer")} on this plan keep the present price and limits. They see the change and can accept it.</p>}</Dialog>;
}

// ---- Codes and referrals ----
type Promo = { id: number; code: string; description: string; kind: string; value: number; maxDiscount: number; startsOn: string | null; expiresOn: string | null; maxRedemptions: number | null; redeemed: number; newCustomersOnly: boolean; referredOnly: boolean; planKeys: string; isActive: boolean };
export function OffersPage() {
  const [tab, setTab] = useState<"Promo codes" | "Referrals">("Promo codes");
  const promos = useResource<Promo[]>("super-admin/promos"), plans = useResource<Plans>("super-admin/plans");
  const [editing, setEditing] = useState<Promo | "new">();
  const toast = useToast(), p = editing === "new" ? undefined : editing;
  return <><PageHeader title="Offers" sub="Discount codes and who recommended whom. Referral rewards are not paid automatically; a code can be limited to referred customers.">{tab === "Promo codes" && <Button variant="primary" icon="plus" onClick={() => setEditing("new")}>New code</Button>}</PageHeader>
    <Tabs label="Offers" options={["Promo codes", "Referrals"] as const} value={tab} onChange={setTab} />
    {tab === "Promo codes" ? <Remote resource={promos} rows={4}>{(list) => list.length ? <div className="table-scroll" role="region" aria-label="Promo codes" tabIndex={0}><table><thead><tr><th scope="col">Code</th><th scope="col">Discount</th><th scope="col">Dates</th><th scope="col">Used</th><th scope="col">For</th><th scope="col">Status</th><th scope="col">Actions</th></tr></thead><tbody>{list.map((c) => <tr key={c.id}><td data-label="Code">{c.code}{c.description && <small>{c.description}</small>}</td><td data-label="Discount">{c.kind === "Percent" ? `${c.value}%${c.maxDiscount ? `, up to ${inr(c.maxDiscount)}` : ""}` : inr(c.value)}</td><td data-label="Dates">{c.startsOn ? day(c.startsOn) : "Any time"} to {c.expiresOn ? day(c.expiresOn) : "no end"}</td><td data-label="Used">{c.redeemed}{c.maxRedemptions !== null && ` of ${c.maxRedemptions}`}</td><td data-label="For">{[c.newCustomersOnly && "New customers", c.referredOnly && "Referred customers", c.planKeys].filter(Boolean).join(", ") || "Everyone"}</td><td data-label="Status"><Badge tone={c.isActive ? "good" : "neutral"}>{c.isActive ? "On" : "Off"}</Badge></td><td data-label="Actions"><Button variant="link" aria-label={`Change ${c.code}`} onClick={() => setEditing(c)}>Change</Button></td></tr>)}</tbody></table></div> : <EmptyState icon="star" title="No codes yet">Customers enter a code when they choose a plan.</EmptyState>}</Remote>
      : <DataTable path="super-admin/referrals" label="Referrals" icon="users" search="Search referrals" filters={[{ key: "status", label: "Status", options: ["Registered", "Qualified", "Refused"] }]} columns={[{ key: "from", label: "Recommended by" }, { key: "business", label: "New business" }, { key: "code", label: "Code" }, { key: "status", label: "Status", render: (r) => <><Badge tone={r.status === "Qualified" ? "good" : r.status === "Refused" ? "danger" : "neutral"}>{r.status}</Badge>{r.reason && <small>{r.reason}</small>}</> }, { key: "createdAt", label: "Registered", render: (r) => day(r.createdAt) }]} empty={{ title: "No referrals yet" }} />}
    {editing && <Dialog title={p ? `Change ${p.code}` : "New code"} onClose={() => setEditing(undefined)}><Form submit="Save code" onCancel={() => setEditing(undefined)} onSubmit={async (v, form) => {
      await send(p ? "PUT" : "POST", p ? `super-admin/promos/${p.id}` : "super-admin/promos", { code: v.code, description: v.description, kind: v.kind, value: Number(v.value), maxDiscount: Number(v.maxDiscount || 0), startsOn: v.startsOn || null, expiresOn: v.expiresOn || null, maxRedemptions: v.maxRedemptions ? Number(v.maxRedemptions) : null, newCustomersOnly: !!v.newCustomersOnly, referredOnly: !!v.referredOnly, planKeys: form.getAll("planKeys"), isActive: !!v.isActive });
      setEditing(undefined); toast("Code saved"); promos.reload();
    }}>
      <TextField label="Code" name="code" maxLength={30} defaultValue={p?.code} autoComplete="off" /><TextField label="Note" name="description" maxLength={200} defaultValue={p?.description} optional /><SelectField label="Kind" name="kind" defaultValue={p?.kind ?? "Percent"} options={[{ value: "Percent", label: "Percent off" }, { value: "Amount", label: "Amount off" }]} /><TextField label="Value" name="value" type="number" min={0.01} step="0.01" defaultValue={p?.value} />
      <TextField label="Most it can take off" name="maxDiscount" type="number" min={0} step="0.01" defaultValue={p?.maxDiscount || ""} hint="For a percentage" optional /><TextField label="Number of uses" name="maxRedemptions" type="number" min={1} defaultValue={p?.maxRedemptions ?? ""} hint="Once for each business" optional /><TextField label="From" name="startsOn" type="date" defaultValue={p?.startsOn ?? ""} optional /><TextField label="Until" name="expiresOn" type="date" defaultValue={p?.expiresOn ?? ""} optional />
      <fieldset className="checks wide"><legend>Plans (none ticked means every plan)</legend>{plans.data?.plans.filter((x) => !x.plan.isTrial && !x.isArchived).map((x) => <CheckField key={x.plan.key} label={x.plan.name} name="planKeys" value={x.plan.key} defaultChecked={p?.planKeys.split(",").includes(x.plan.key)} />)}</fieldset>
      <CheckField label="First subscription only" name="newCustomersOnly" value="yes" defaultChecked={p?.newCustomersOnly} /><CheckField label="Referred customers only" name="referredOnly" value="yes" defaultChecked={p?.referredOnly} /><CheckField label="In use" name="isActive" value="yes" defaultChecked={p?.isActive ?? true} />
    </Form></Dialog>}</>;
}
