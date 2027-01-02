import { useState } from "react";
import { send } from "../../lib/api";
import { day, inr, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Button, Card, Details, Form, Remote, SelectField, TextAreaField, TextField } from "../../ui";

export type Clothes = { category: string; count: number }[];
export type LaundryOrder = { id: number; status: string; items: Clothes; pieces: number; pickupOn: string; deliverOn: string | null; charge: number; charged: boolean; problem: string; problemPieces: number; problemNote: string; problemAnswer: string; categories: string[] };
export const counted = (values: Record<string, string>, categories: string[]) => categories.map((c) => ({ category: c, count: Number(values[`count:${c}`] || 0) })).filter((c) => c.count > 0);
export const Counts = ({ categories, items = [], prices }: { categories: string[]; items?: Clothes; prices?: Record<string, number> | null }) => <>{categories.map((c) => <TextField key={c} label={c} name={`count:${c}`} type="number" min={0} max={200} inputMode="numeric" defaultValue={items.find((i) => i.category === c)?.count ?? ""} placeholder="0" optional hint={prices ? `${inr(prices[c] ?? 0)} each` : undefined} />)}</>;
export const Problem = ({ path, done, close }: { path: string; done: (message: string) => void; close: () => void }) => <Form submit="Report" cancel="Back" onCancel={close} onSubmit={async (v) => { await send("POST", path, { kind: v.kind, pieces: Number(v.pieces), note: v.note }); done("Problem reported"); }}>
  <SelectField label="What happened" name="kind" options={[{ value: "Missing", label: "Something is missing" }, { value: "Damaged", label: "Something is damaged" }]} /><TextField label="How many pieces" name="pieces" type="number" min={1} max={200} defaultValue={1} /><TextAreaField label="Describe them" name="note" maxLength={500} /></Form>;

// The clothes behind a request, for staff.
export function LaundryBox({ id, done }: { id: number; done: (message?: string) => void }) {
  const order = useResource<LaundryOrder>(`laundry/${id}`);
  const [step, setStep] = useState<"count" | "problem" | "answer">();
  const finish = (message: string) => { setStep(undefined); order.reload(); done(message); };
  return <Card title="Clothes" level={3}><Remote resource={order} rows={2}>{(o) => { const open = !["Delivered", "Cancelled", "Archived"].includes(o.status); return <>
    <Details items={[["Pieces", o.pieces || "Not counted"], ["Pickup", day(o.pickupOn)], ["Return by", o.deliverOn && day(o.deliverOn)], ["Charge", o.charge ? `${inr(o.charge)}${o.charged ? ", on the next invoice" : ""}` : "Free"]]} />
    {o.items.length > 0 && <ul className="tags">{o.items.map((i) => <li key={i.category}>{i.count} {i.category}</li>)}</ul>}
    {o.problem && <Alert>{o.problem}: {o.problemPieces} piece{o.problemPieces === 1 ? "" : "s"}. {o.problemNote}{o.problemAnswer && ` Answer: ${o.problemAnswer}`}</Alert>}
    {!step && <div className="actions">{open && <Button onClick={() => setStep("count")}>{o.pieces ? "Count again" : "Count clothes"}</Button>}{!["Requested", "Accepted", "Cancelled"].includes(o.status) && <Button onClick={() => setStep("problem")}>Report a problem</Button>}{o.problem && <Button onClick={() => setStep("answer")}>Answer the resident</Button>}</div>}
    {step === "count" && <Form submit="Save count" cancel="Back" onCancel={() => setStep(undefined)} onSubmit={async (v) => { await send("PUT", `laundry/${id}/items`, { items: counted(v, o.categories), deliverOn: v.deliverOn || null }); finish("Clothes counted"); }}><Counts categories={o.categories} items={o.items} /><TextField label="Return by" name="deliverOn" type="date" min={today()} defaultValue={o.deliverOn ?? ""} optional /></Form>}
    {step === "problem" && <Problem path={`laundry/${id}/problem`} close={() => setStep(undefined)} done={finish} />}
    {step === "answer" && <Form submit="Send answer" cancel="Back" onCancel={() => setStep(undefined)} onSubmit={async (v) => { await send("POST", `laundry/${id}/answer`, { text: v.text }); finish("Answer sent"); }}><TextAreaField label="Answer" name="text" maxLength={500} /></Form>}
  </>; }}</Remote></Card>;
}
