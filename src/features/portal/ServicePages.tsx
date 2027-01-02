import { useState } from "react";
import { send } from "../../lib/api";
import { day, inr, moment, plural, title, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Details, Dialog, EmptyState, Form, Notice, Remote, SelectField, TextAreaField, TextField, useToast } from "../../ui";
import Qr from "../../ui/Qr";
import { counted, Counts, Problem, type LaundryOrder } from "../operations/LaundryBox";

export type Offered = { complaints: Record<string, string[]>; priorities: string[]; assets: { id: number; name: string; code: string }[]; laundry: { categories: string[]; charged: boolean; freePieces: number; prices: Record<string, number> | null; deliveryDays: number }; visits: { opensAt: string; closesAt: string; managerApproval: boolean }; guestPrice: number };
export const useOffered = () => useResource<Offered>("resident/services");
// What the dashboard says about a request besides its own text.
export type Extra = { laundry?: { pieces: number; charge: number; deliverOn: string | null; problem: string } | null; visit?: { validFrom: string | null; validUntil: string | null; askHost: boolean; purpose: string } | null; ticket?: { assigneeName: string; dueAt: string; resolutionNote?: string; rating: number | null } | null };

const Stars = () => <SelectField label="Stars" name="stars" options={[{ value: 5, label: "5, very good" }, { value: 4, label: "4, good" }, { value: 3, label: "3, acceptable" }, { value: 2, label: "2, poor" }, { value: 1, label: "1, very poor" }]} />;

export function RequestActions({ id, module, status, name, extra, done }: { id: number; module: string; status: string; name: string; extra: Extra; done: () => void }) {
  const [open, setOpen] = useState<"follow" | "confirm" | "reopen" | "rate" | "pass" | "laundry">();
  const toast = useToast();
  const close = () => setOpen(undefined), finish = (message: string) => { close(); toast(message); done(); };
  const answer = (approve: boolean, message: string) => void send("POST", `resident/visitors/${id}/answer`, { approve }).then(() => finish(message), (e: Error) => toast(e.message));
  const finished = ["Completed", "Delivered"].includes(status), rated = extra.ticket?.rating;
  return <>
    {module === "complaints" && status === "Resolved" && <Notice>{extra.ticket?.resolutionNote || "This was marked as resolved."} Is it fixed?</Notice>}
    {module === "visitors" && extra.visit?.askHost && status === "Requested" && <Notice>{name} is at the gate and asks for you.</Notice>}
    {rated ? <small>You gave {rated} of 5 stars.</small> : null}
    <div className="row-actions">
      {module === "complaints" && <>{status === "Resolved" && <><Button variant="primary" onClick={() => setOpen("confirm")}>Yes, it is fixed</Button><Button onClick={() => setOpen("reopen")}>No, look again</Button></>}<Button variant="link" aria-label={`See progress of ${name}`} onClick={() => setOpen("follow")}>See progress</Button></>}
      {module === "laundry" && <Button variant="link" aria-label={`See clothes in ${name}`} onClick={() => setOpen("laundry")}>See clothes</Button>}
      {module !== "complaints" && finished && !rated && <Button variant="link" aria-label={`Rate this: ${name}`} onClick={() => setOpen("rate")}>Rate this</Button>}
      {module === "visitors" && <>{extra.visit?.askHost && status === "Requested" ? <><Button variant="primary" onClick={() => answer(true, "Your visitor can come in")}>Let them in</Button><Button onClick={() => answer(false, "Your visitor was turned away")}>Refuse</Button></> : ["Requested", "Approved"].includes(status) && <Button variant="link" aria-label={`Cancel visit of ${name}`} onClick={() => answer(false, "Visit cancelled")}>Cancel visit</Button>}{status === "Approved" && <Button icon="users" onClick={() => setOpen("pass")}>Show pass</Button>}</>}
    </div>
    {open === "confirm" && <Dialog title="Is it fixed?" onClose={close}><Form submit="Confirm and close" onCancel={close} onSubmit={async (v) => { await send("POST", `resident/complaints/${id}/confirm`, { stars: Number(v.stars), comment: v.comment || null }); finish("Thank you. The request is closed."); }}><Stars /><TextAreaField label="Comment" name="comment" maxLength={500} optional /></Form></Dialog>}
    {open === "reopen" && <Dialog title="What is still wrong?" onClose={close}><Form submit="Send" onCancel={close} onSubmit={async (v) => { await send("POST", `resident/complaints/${id}/reopen`, { text: v.text }); finish("We will look at it again"); }}><TextAreaField label="Tell us what is not fixed" name="text" maxLength={500} /></Form></Dialog>}
    {open === "rate" && <Dialog title={`Rate ${name}`} onClose={close}><Form submit="Send rating" onCancel={close} onSubmit={async (v) => { await send("POST", `resident/services/${id}/rating`, { stars: Number(v.stars), comment: v.comment || null }); finish("Thank you for your rating"); }}><Stars /><TextAreaField label="Comment" name="comment" maxLength={500} optional /></Form></Dialog>}
    {open === "follow" && <Follow id={id} name={name} close={close} reopen={() => setOpen("reopen")} />}{open === "pass" && <VisitPass id={id} close={close} />}{open === "laundry" && <MyLaundry id={id} close={close} done={finish} />}
  </>;
}

type Ticket = { id: number; status: string; assigneeName: string | null; dueAt: string | null; resolvedAt: string | null; resolutionNote: string | null; rating: number | null; canReopen: boolean; events: { id: number; kind: string; note: string; createdAt: string }[] };
function Follow({ id, name, close, reopen }: { id: number; name: string; close: () => void; reopen: () => void }) {
  const ticket = useResource<Ticket>(`resident/complaints/${id}`);
  return <Dialog title={name} onClose={close}><Remote resource={ticket}>{(t) => <><Details items={[["Status", <Badge key="s">{t.status}</Badge>], ["With", t.assigneeName || "Being assigned"], t.resolvedAt ? ["Resolved", moment(t.resolvedAt)] : ["Expected by", t.dueAt && moment(t.dueAt)]]} />
    <ol className="timeline">{t.events.map((e) => <li key={e.id}><strong>{e.kind}</strong>{e.note && <span>{e.note}</span>}<small>{moment(e.createdAt)}</small></li>)}</ol>{t.status === "Closed" && t.canReopen && <Button onClick={reopen}>The problem is back</Button>}</>}</Remote></Dialog>;
}

function VisitPass({ id, close }: { id: number; close: () => void }) {
  const visit = useResource<{ name: string; code: string; validFrom: string; validUntil: string; problem: string }>(`resident/visitors/${id}`);
  return <Dialog title="Visitor pass" onClose={close}><Remote resource={visit}>{(v) => <div className="ticket">{v.problem && <Alert>{v.problem}</Alert>}<Qr value={v.code} label={`Pass for ${v.name}`} /><strong className="code">{v.code}</strong><p>{v.name}</p><p className="quiet">Valid {moment(v.validFrom)} to {moment(v.validUntil)}. Show it at the gate. It works for one visit.</p></div>}</Remote></Dialog>;
}

function MyLaundry({ id, close, done }: { id: number; close: () => void; done: (message: string) => void }) {
  const order = useResource<LaundryOrder>(`resident/laundry/${id}`);
  const [wrong, setWrong] = useState(false);
  return <Dialog title="Your laundry" onClose={close}><Remote resource={order}>{(o) => <><Details items={[["Status", <Badge key="s">{o.status === "Collected" ? "Picked up" : o.status}</Badge>], ["Pieces", o.pieces || "Counted at pickup"], ["Return by", o.deliverOn && day(o.deliverOn)], ["Charge", o.charge ? `${inr(o.charge)}, on your next invoice` : "Free"]]} />
    {o.items.length > 0 && <ul className="tags">{o.items.map((i) => <li key={i.category}>{i.count} {i.category}</li>)}</ul>}{o.problem && <Alert>{o.problem}: {o.problemNote}{o.problemAnswer && ` Answer: ${o.problemAnswer}`}</Alert>}
    {wrong ? <Problem path={`resident/laundry/${id}/problem`} close={() => setWrong(false)} done={done} /> : !o.problem && ["Ready", "Delivered"].includes(o.status) && <Button onClick={() => setWrong(true)}>Something is missing or damaged</Button>}</>}</Remote></Dialog>;
}

// Counting the clothes is part of asking, so that both sides agree on the number.
export function LaundryFields({ offered }: { offered: Offered["laundry"] }) {
  return <><Counts categories={offered.categories} prices={offered.charged ? offered.prices : null} /><p className="quiet wide">{offered.charged ? `${offered.freePieces ? `The first ${offered.freePieces} pieces each month are free. ` : ""}Charges are added to your next invoice.` : "Laundry is free."} Returned after about {offered.deliveryDays} {offered.deliveryDays === 1 ? "day" : "days"}.</p></>;
}
export const sendLaundry = (v: Record<string, string>, offered: Offered["laundry"]) => {
  const items = counted(v, offered.categories);
  if (!items.length) throw new Error("Enter how many clothes you are giving.");
  return send<{ id: number }>("POST", "resident/laundry", { items, pickupOn: v.date, note: v.details || null });
};

// ---- Meals ----

type Meal = { id: number | null; meal: string; dishes: string; nonVeg: string; time: string | null; included: boolean; answer: string; diet: string; guests: number; deadline: string; open: boolean; served: boolean };
type Week = { guestPrice: number; assumeEating: boolean; plan: { name: string; meals: string; monthlyPrice: number } | null; days: { date: string; meals: Meal[] }[] };
export function MealWeek() {
  const week = useResource<Week>("resident/meals");
  const [guests, setGuests] = useState<{ date: string; m: Meal }>(), [pass, setPass] = useState(false);
  const toast = useToast();
  const answer = async (date: string, m: Meal, change: Partial<Meal>, message: string) => { await send("POST", "resident/meals", { date, meal: m.meal, answer: m.answer || "In", diet: m.diet || null, guests: m.guests, ...change }); week.reload(); toast(message); };
  return <Card title="Your meals" action={<Button icon="meal" onClick={() => setPass(true)}>Show meal pass</Button>}><Remote resource={week} rows={3}>{(w) => { const days = w.days.filter((d) => d.meals.length); return <>
    {w.plan && <p className="quiet">You are on {w.plan.name}{w.plan.monthlyPrice > 0 && `, ${inr(w.plan.monthlyPrice)} a month`}.</p>}<p className="quiet">Tell the kitchen whether you will eat, so that less food is wasted.</p>
    {days.length ? days.map((d) => <section key={d.date} className="meal-day" aria-label={day(d.date)}><h3>{d.date === today() ? "Today" : new Date(d.date + "T12:00:00Z").toLocaleDateString("en-IN", { weekday: "long", day: "numeric", month: "short", timeZone: "UTC" })}</h3><ul className="queue">{d.meals.map((m) => <li key={m.meal}><div><strong>{title(m.meal)}{m.time && `, ${m.time}`}</strong><small>{[m.dishes, m.nonVeg && `non-veg: ${m.nonVeg}`].filter(Boolean).join("; ")}</small><small>{m.served ? "Served" : !m.included ? "Not in your plan" : m.open ? `Answer before ${moment(m.deadline)}` : `Answers closed ${moment(m.deadline)}`}{m.guests > 0 && ` · ${plural(m.guests, "guest")}`}</small></div>
      {m.included && !m.served && (m.open ? <div className="row-actions"><Button aria-pressed={m.answer === "In"} className={m.answer === "In" ? "chosen" : undefined} aria-label={`Eating ${m.meal} on ${day(d.date)}`} onClick={() => void answer(d.date, m, { answer: "In" }, "The kitchen knows you are coming").catch((e: Error) => toast(e.message))}>Eating</Button><Button aria-pressed={m.answer === "Out"} className={m.answer === "Out" ? "chosen" : undefined} aria-label={`Skip ${m.meal} on ${day(d.date)}`} onClick={() => void answer(d.date, m, { answer: "Out", guests: 0 }, "Meal skipped").catch((e: Error) => toast(e.message))}>Skip</Button><Button variant="link" aria-label={`Guests and diet for ${m.meal} on ${day(d.date)}`} onClick={() => setGuests({ date: d.date, m })}>Guests</Button></div> : m.answer && <Badge tone={m.answer === "In" ? "good" : "neutral"}>{m.answer === "In" ? "Eating" : "Skipped"}</Badge>)}</li>)}</ul></section>) : <EmptyState icon="meal" title="No meals planned this week" />}
    {guests && <Dialog title={`${title(guests.m.meal)} on ${day(guests.date)}`} onClose={() => setGuests(undefined)}><Form submit="Save" onCancel={() => setGuests(undefined)} onSubmit={async (v) => { await answer(guests.date, guests.m, { answer: "In", guests: Number(v.guests || 0), diet: v.diet }, "Saved"); setGuests(undefined); }}><TextField label="Guests eating with you" name="guests" type="number" min={0} max={5} defaultValue={guests.m.guests} hint={w.guestPrice ? `${inr(w.guestPrice)} for each guest, on your next invoice.` : "Free"} /><SelectField label="Your meal" name="diet" defaultValue={guests.m.diet || "Veg"} options={["Veg", ...(guests.m.nonVeg ? ["Non-veg"] : [])]} /></Form></Dialog>}</>; }}</Remote>
    {pass && <MealPass close={() => setPass(false)} />}</Card>;
}
function MealPass({ close }: { close: () => void }) {
  const pass = useResource<{ code: string; date: string }>("resident/meals/pass");
  return <Dialog title="Meal pass" onClose={close}><Remote resource={pass}>{(p) => <div className="ticket"><Qr value={p.code} label="Your meal pass" /><p className="quiet">For {day(p.date)}. Show it when you collect a meal. Each meal can be collected once.</p></div>}</Remote></Dialog>;
}
