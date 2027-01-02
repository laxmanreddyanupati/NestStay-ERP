import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query, send } from "../../lib/api";
import { day, inr, moment, plural, title, today } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Badge, Button, Card, CheckField, Confirm, Details, Dialog, EmptyState, Form, Notice, PageHeader, Remote, SelectField, Stat, Stats, Tabs, TextField, useToast } from "../../ui";
import { amount, CodeEntry, filled, ItemLines, MEALS, RulesButton, useItems, usePageProperty, type Line } from "./common";

type Meal = { meal: string; dishes: string; nonVeg: string; time: string | null; eligible: number; confirmed: number; optedOut: number; unanswered: number; guests: number; estimate: number; nonVegEstimate: number; basis: string; served: number; ingredients: { itemId: number; name: string; unit: string; quantity: number; inStock: number; shortage: number }[]; withoutRecipe: string[]; prepared: number | null; ingredientCost: number | null; wastedKg: number | null; wasteNote: string | null };
const PARTS = ["To prepare", "Serving", "Recipes", "Meal plans"] as const;
const inDays = (by: number) => new Date(Date.parse(today() + "T12:00:00+05:30") + by * 86_400_000).toLocaleDateString("sv-SE", { timeZone: "Asia/Kolkata" });

export default function KitchenPage() {
  const { go } = useWorkspace();
  const [part, setPart] = useState<(typeof PARTS)[number]>("To prepare");
  const [place, pick] = usePageProperty();
  const [date, setDate] = useState(today());
  return <><PageHeader title="Kitchen" sub="How much to cook, who has eaten, and what it used."><RulesButton part="meals" /><Button icon="meal" onClick={() => go("Food")}>Menu</Button></PageHeader>
    <Tabs label="View" options={PARTS} value={part} onChange={setPart} />
    {part !== "Recipes" && <div className="tools">{pick}{part !== "Meal plans" && <label className="range">Day <input type="date" value={date} min={inDays(-7)} max={part === "Serving" ? today() : inDays(14)} onChange={(e) => e.target.value && setDate(e.target.value)} /></label>}</div>}
    {part === "Recipes" ? <Recipes /> : !place ? <EmptyState icon="building" title="No property yet" /> : part === "To prepare" ? <DayPlan place={place} date={date} /> : part === "Serving" ? <Serving place={place} date={date > today() ? today() : date} /> : <Plans place={place} />}</>;
}

function DayPlan({ place, date }: { place: number; date: string }) {
  const { revision, changed, go } = useWorkspace();
  const plan = useResource<{ note: string; meals: Meal[] }>("food/day" + query({ propertyId: place, date }));
  useReloadOn(revision, plan.reload);
  const [task, setTask] = useState<{ kind: "cooked" | "waste"; m: Meal }>();
  const toast = useToast();
  const done = (message: string) => { setTask(undefined); changed(); toast(message); };
  return <Remote resource={plan}>{(p) => { const meals = p.meals.filter((m) => m.dishes || m.nonVeg); return <><Notice>{p.note}</Notice>
    {!meals.length && <EmptyState icon="meal" title="No menu for this day"><Button onClick={() => go("Food", { add: true })}>Add a menu</Button></EmptyState>}
    <div className="grid two">{meals.map((m) => <Card key={m.meal} title={title(m.meal)} action={m.prepared ? <Badge tone="good">Cooked</Badge> : m.time ? <span className="quiet">{m.time}</span> : undefined}>
      <p>{[m.dishes, m.nonVeg && `Non-veg: ${m.nonVeg}`].filter(Boolean).join(". ")}</p>
      <Stats label={`${title(m.meal)} numbers`}><Stat label="Estimated meals" value={m.estimate} note={m.nonVegEstimate ? `${m.nonVegEstimate} non-veg` : undefined} /><Stat label="Confirmed" value={m.confirmed} note={m.guests ? `and ${plural(m.guests, "guest")}` : undefined} /><Stat label="Opted out" value={m.optedOut} /><Stat label="No answer" value={m.unanswered} /></Stats>
      <p className="quiet">{m.basis}</p>
      {m.ingredients.length > 0 && <div className="table-scroll"><table><caption className="sr-only">Ingredients for {m.meal}</caption><thead><tr><th scope="col">Ingredient</th><th scope="col" className="numeric">Needed</th><th scope="col" className="numeric">In stock</th></tr></thead><tbody>{m.ingredients.map((i) => <tr key={i.itemId}><td data-label="Ingredient">{i.name}</td><td data-label="Needed" className="numeric">{amount(i.quantity)} {i.unit}</td><td data-label="In stock" className="numeric">{amount(i.inStock)} {i.unit}{i.shortage > 0 && <> <Badge tone="danger">{`${amount(i.shortage)} short`}</Badge></>}</td></tr>)}</tbody></table></div>}
      {m.withoutRecipe.length > 0 && <p className="quiet">No recipe yet: {m.withoutRecipe.join(", ")}.</p>}
      {m.prepared ? <Details items={[["Prepared", m.prepared], ["Served", m.served], ["Ingredients", m.ingredientCost ? inr(m.ingredientCost) : "Not taken from stock"], ["Wasted", m.wastedKg ? `${amount(m.wastedKg)} kg${m.wasteNote ? `, ${m.wasteNote}` : ""}` : "Not recorded"]]} /> : null}
      {date <= today() && <div className="actions"><Button variant={m.prepared ? "secondary" : "primary"} onClick={() => setTask({ kind: "cooked", m })}>{m.prepared ? "Correct the number" : "Record cooking"}</Button><Button onClick={() => setTask({ kind: "waste", m })}>Record waste</Button></div>}</Card>)}</div>
    {task?.kind === "cooked" && <Cooked place={place} date={date} m={task.m} close={() => setTask(undefined)} done={() => done("Cooking recorded")} />}
    {task?.kind === "waste" && <Dialog id="editor" title={`Waste from ${task.m.meal}`} onClose={() => setTask(undefined)}><Form submit="Save" onCancel={() => setTask(undefined)} onSubmit={async (v) => { await send("POST", "food/waste", { propertyId: place, date, meal: task.m.meal, kilograms: Number(v.kilograms), note: v.note || null }); done("Waste recorded"); }}><TextField label="Food thrown away (kg)" name="kilograms" type="number" min={0} step="0.1" defaultValue={task.m.wastedKg ?? ""} /><TextField label="Why" name="note" maxLength={300} defaultValue={task.m.wasteNote ?? ""} optional /></Form></Dialog>}
  </>; }}</Remote>;
}

function Cooked({ place, date, m, close, done }: { place: number; date: string; m: Meal; close: () => void; done: () => void }) {
  const items = useItems(place), taken = !!m.ingredientCost;
  const [use, setUse] = useState(!taken);
  const [rows, setRows] = useState<Line[]>(m.ingredients.map((i) => ({ itemId: i.itemId, quantity: String(i.quantity) })));
  return <Dialog id="editor" title={`Record ${m.meal}`} eyebrow={day(date)} onClose={close}><Form submit="Save" onCancel={close} onSubmit={async (v) => { await send("POST", "food/cooked", { propertyId: place, date, meal: m.meal, prepared: Number(v.prepared), useStock: use && filled(rows).length > 0, ingredients: use ? filled(rows) : null }); done(); }}>
    <TextField label="Servings made" name="prepared" type="number" min={1} max={10000} defaultValue={m.prepared ?? (m.estimate || "")} />
    {taken ? <p className="quiet wide">The ingredients were already taken from stock.</p> : <><div className="wide"><CheckField label="Take the ingredients from stock" checked={use} onChange={(e) => setUse(e.target.checked)} /></div>{use && <ItemLines rows={rows} onChange={setRows} items={items} label="Ingredients used" category="Food" />}</>}</Form></Dialog>;
}

type Diner = { residentId: number; name: string; room: string | null; diet: string; answer: string; guests: number; servedAt: string | null };
function Serving({ place, date }: { place: number; date: string }) {
  const hour = Number(new Date().toLocaleTimeString("en-GB", { timeZone: "Asia/Kolkata", hour: "2-digit" }).slice(0, 2));
  const [meal, setMeal] = useState(hour < 11 ? "breakfast" : hour < 16 ? "lunch" : hour < 18 ? "snacks" : "dinner");
  const [last, setLast] = useState("");
  const [find, setFind] = useState("");
  const list = useResource<Diner[]>("food/attendance" + query({ propertyId: place, date, meal }));
  const toast = useToast();
  const serve = async (d: Diner, undo: boolean) => { await send("POST", `food/serve/${place}`, { residentId: d.residentId, date, meal, undo }); list.reload(); toast(undo ? `${d.name} is not marked as served any more` : `${d.name} served`); };
  return <><SelectField label="Meal" value={meal} onChange={(e) => { setMeal(e.target.value); setLast(""); }} options={MEALS.map((m) => ({ value: m, label: title(m) }))} />
    {date === today() && <Card title="Scan a meal pass"><CodeEntry label="Meal code" submit="Mark as served" hint="Residents show this code from their portal. It works once for each meal." onCode={async (code) => { setLast(""); const r = await send<{ name: string; room: string; diet: string; guests: number; optedOut: boolean }>("POST", "food/scan", { propertyId: place, code, meal }); setLast(`${r.name}, room ${r.room}. ${r.diet}${r.guests ? `, with ${plural(r.guests, "guest")}` : ""}.${r.optedOut ? " They had opted out of this meal." : ""}`); list.reload(); }} />{last && <Notice>Served: {last}</Notice>}</Card>}
    <Remote resource={list}>{(all) => { const shown = all.filter((d) => `${d.name} ${d.room}`.toLowerCase().includes(find.trim().toLowerCase())); return <Card title={`${all.filter((d) => d.servedAt).length} of ${all.length} served`} action={<input type="search" aria-label="Find resident" placeholder="Find resident" value={find} onChange={(e) => setFind(e.target.value)} />}>
      {shown.length ? <ul className="queue">{shown.map((d) => <li key={d.residentId}><div><strong>{d.name}</strong><small>{[d.room && `Room ${d.room}`, d.diet, d.answer === "In" ? "confirmed" : d.answer === "Out" ? "opted out" : "no answer", d.guests && plural(d.guests, "guest"), d.servedAt && `served ${moment(d.servedAt)}`].filter(Boolean).join(" · ")}</small></div><Button variant={d.servedAt ? "link" : "secondary"} aria-label={`${d.servedAt ? "Undo" : "Serve"} ${d.name}`} onClick={() => void serve(d, !!d.servedAt).catch((e: Error) => toast(e.message))}>{d.servedAt ? "Undo" : "Serve"}</Button></li>)}</ul> : <EmptyState icon="users" title="Nobody to show">{all.length ? "Try another name." : "No resident has this meal here."}</EmptyState>}</Card>; }}</Remote></>;
}

type Recipe = { id: number; dish: string; servings: number; items: { itemId: number; name: string; unit: string; quantity: number }[] };
function Recipes() {
  const recipes = useResource<Recipe[]>("food/recipes");
  const [edit, setEdit] = useState<Recipe | "new">();
  const [gone, setGone] = useState<Recipe>();
  const toast = useToast();
  return <><div className="actions"><Button variant="primary" icon="plus" onClick={() => setEdit("new")}>New recipe</Button></div><p className="quiet">A recipe is found by the name of the dish on the menu. It gives the quantities to prepare.</p>
    <Remote resource={recipes}>{(all) => all.length ? <div className="grid three">{all.map((r) => <Card key={r.id} title={r.dish} level={3}><p className="quiet">For {r.servings} servings</p><ul className="tags">{r.items.map((i) => <li key={i.itemId}>{amount(i.quantity)} {i.unit} {i.name}</li>)}</ul><div className="row-actions"><Button variant="link" aria-label={`Edit ${r.dish}`} onClick={() => setEdit(r)}>Edit</Button><Button variant="link" aria-label={`Delete ${r.dish}`} onClick={() => setGone(r)}>Delete</Button></div></Card>)}</div> : <EmptyState icon="meal" title="No recipes yet">Add the dishes you cook often.</EmptyState>}</Remote>
    {edit && <RecipeDialog r={edit === "new" ? undefined : edit} close={() => setEdit(undefined)} done={() => { setEdit(undefined); recipes.reload(); toast("Recipe saved"); }} />}
    {gone && <Confirm id="editor" title={`Delete the recipe for ${gone.dish}?`} submit="Delete recipe" onClose={() => setGone(undefined)} onConfirm={async () => { await send("DELETE", `food/recipes/${gone.id}`); setGone(undefined); recipes.reload(); toast("Recipe deleted"); }}>Meals that were already cooked keep their cost.</Confirm>}</>;
}
function RecipeDialog({ r, close, done }: { r?: Recipe; close: () => void; done: () => void }) {
  const items = useItems();
  const [rows, setRows] = useState<Line[]>(r?.items.map((i) => ({ itemId: i.itemId, quantity: String(i.quantity) })) ?? [{ itemId: 0, quantity: "" }]);
  return <Dialog id="editor" title={r ? `Edit ${r.dish}` : "New recipe"} onClose={close}><Form submit="Save" disabled={!filled(rows).length} onCancel={close} onSubmit={async (v) => { await send(r ? "PUT" : "POST", "food/recipes" + (r ? `/${r.id}` : ""), { dish: v.dish, servings: Number(v.servings), items: filled(rows) }); done(); }}><TextField label="Dish, as on the menu" name="dish" maxLength={80} defaultValue={r?.dish} /><TextField label="Servings" name="servings" type="number" min={1} max={1000} defaultValue={r?.servings ?? 10} /><ItemLines rows={rows} onChange={setRows} items={items} label="Ingredients" category="Food" stock={false} /></Form></Dialog>;
}

type Plan = { id: number; propertyId: number; name: string; meals: string; diet: string; monthlyPrice: number; isActive: boolean; residents: number };
function Plans({ place }: { place: number }) {
  const { management } = useWorkspace();
  const plans = useResource<Plan[]>(`food/plans?propertyId=${place}`);
  const [edit, setEdit] = useState<Plan | "new">();
  const [members, setMembers] = useState<Plan>();
  const toast = useToast();
  return <>{management && <div className="actions"><Button variant="primary" icon="plus" onClick={() => setEdit("new")}>New meal plan</Button></div>}<p className="quiet">Without plans, every resident may eat every meal. With plans, only the residents on a plan are counted.</p>
    <Remote resource={plans}>{(all) => all.length ? <div className="grid three">{all.map((p) => <Card key={p.id} title={p.name} level={3} action={!p.isActive && <Badge>Closed</Badge>}><Details items={[["Meals", p.meals.split(",").map(title).join(", ")], ["Diet", p.diet], ["Price a month", p.monthlyPrice ? inr(p.monthlyPrice) : "Included in the rent"], ["Residents", p.residents]]} /><div className="row-actions"><Button variant="link" aria-label={`Residents on ${p.name}`} onClick={() => setMembers(p)}>Residents</Button>{management && <Button variant="link" aria-label={`Edit ${p.name}`} onClick={() => setEdit(p)}>Edit</Button>}</div></Card>)}</div> : <EmptyState icon="meal" title="No meal plans">Everyone is counted for every meal.</EmptyState>}</Remote>
    {edit && <PlanDialog place={place} p={edit === "new" ? undefined : edit} close={() => setEdit(undefined)} done={() => { setEdit(undefined); plans.reload(); toast("Meal plan saved"); }} />}
    {members && <Members plan={members} close={() => { setMembers(undefined); plans.reload(); }} />}</>;
}
function PlanDialog({ place, p, close, done }: { place: number; p?: Plan; close: () => void; done: () => void }) {
  return <Dialog id="editor" title={p ? `Edit ${p.name}` : "New meal plan"} onClose={close}><Form submit="Save" onCancel={close} onSubmit={async (v) => { const meals = MEALS.filter((m) => v[m]); if (!meals.length) throw new Error("Choose at least one meal."); await send(p ? "PUT" : "POST", "food/plans" + (p ? `/${p.id}` : ""), { propertyId: place, name: v.name, meals, diet: v.diet, monthlyPrice: Number(v.monthlyPrice || 0), isActive: p ? !!v.active : true }); done(); }}>
    <TextField label="Name" name="name" maxLength={80} defaultValue={p?.name} /><TextField label="Price a month (₹)" name="monthlyPrice" type="number" min={0} step="0.01" defaultValue={p?.monthlyPrice ?? 0} hint="Added to each invoice. Use 0 if the rent includes it." /><SelectField label="Diet" name="diet" options={["Veg", "Non-veg"]} defaultValue={p?.diet ?? "Veg"} />
    <fieldset className="checks wide"><legend>Meals</legend>{MEALS.map((m) => <CheckField key={m} label={title(m)} name={m} value="yes" defaultChecked={!p || p.meals.split(",").includes(m)} />)}</fieldset>{p && <div className="wide"><CheckField label="Residents can join this plan" name="active" value="yes" defaultChecked={p.isActive} /></div>}</Form></Dialog>;
}
function Members({ plan, close }: { plan: Plan; close: () => void }) {
  const { management } = useWorkspace();
  const list = useResource<{ id: number; residentId: number; name: string; room: string; diet: string; startsOn: string; endsOn: string | null }[]>(`food/plans/${plan.id}/residents`);
  const everyone = useResource<{ id: number; name: string; propertyId: number; room: string }[]>(management ? "residents/lookup" : null).data ?? [];
  const toast = useToast();
  const done = (message: string) => { list.reload(); toast(message); };
  return <Dialog id="editor" title={`Residents on ${plan.name}`} onClose={close}><Remote resource={list}>{(all) => <>
    {all.length ? <ul className="queue">{all.map((s) => <li key={s.id}><div><strong>{s.name}</strong><small>{[`Room ${s.room}`, s.diet, `from ${day(s.startsOn)}`, s.endsOn && `until ${day(s.endsOn)}`].filter(Boolean).join(" · ")}</small></div>{management && !s.endsOn && <Button variant="link" aria-label={`End plan for ${s.name}`} onClick={() => void send("POST", `food/subscriptions/${s.id}/end`).then(() => done("Plan ended"), (e: Error) => toast(e.message))}>End plan</Button>}</li>)}</ul> : <EmptyState icon="users" title="Nobody is on this plan" />}
    {management && plan.isActive && <Form submit="Add resident" plain onSubmit={async (v) => { await send("POST", `food/plans/${plan.id}/residents`, { residentId: Number(v.residentId), startsOn: v.startsOn, diet: v.diet }); done("Resident added"); }}><SelectField label="Resident" name="residentId" placeholder="Select…" options={everyone.filter((r) => r.propertyId === plan.propertyId && !all.some((s) => s.residentId === r.id && !s.endsOn)).map((r) => ({ value: r.id, label: `${r.name}, room ${r.room}` }))} /><TextField label="From" name="startsOn" type="date" min={today()} defaultValue={today()} /><SelectField label="Diet" name="diet" options={["Veg", "Non-veg"]} defaultValue={plan.diet} /></Form>}</>}</Remote></Dialog>;
}
