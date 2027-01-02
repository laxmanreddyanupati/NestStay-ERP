import { useEffect, useRef, useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, plural } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Badge, Button, Card, Details, Form, Icon, Notice, PageHeader, Remote, useToast } from "../../ui";
import { BusinessForm, VerifyContact } from "./AccountPage";
import { useAccount } from "./state";

type Key = "business" | "contact" | "plan" | "property" | "rooms" | "residents" | "billing" | "finish";
type Guide = {
  steps: { key: Key; done: boolean; optional: boolean }[]; next: Key | null; completed: boolean; percent: number; property: { id: number; name: string; rentDueDay: number | null } | null; beds: number; residents: number; interestedIn: string;
  contact: { email: string; phone: string; emailVerified: boolean; phoneVerified: boolean; canEmail: boolean; canText: boolean }; trial: { endsOn: string } | null;
};
const TEXT: Record<Key, [string, string]> = {
  business: ["Your business", "Who runs the property and how we reach you"], contact: ["Confirm your contact", "A code to your email or mobile"], plan: ["Plan or trial", "Stay on the free trial or choose a plan"], property: ["First property", "Name, address and type"],
  rooms: ["Rooms and beds", "Add floors, rooms and beds together"], residents: ["Residents", "Type them in or import a spreadsheet"], billing: ["Rent billing", "Due day, grace days and late fees"], finish: ["Open your dashboard", "Everything is ready"],
};

// Each step is finished by the real work, on the screen that already does it. Leaving half way loses nothing: the server
// works out what is left from the records themselves.
export default function SetupPage() {
  const { go, revision, reloadProperties } = useWorkspace();
  const guide = useResource<Guide>("setup"), account = useAccount();
  const [chosen, setChosen] = useState<Key>();
  const heading = useRef<HTMLDivElement>(null), toast = useToast();
  useReloadOn(revision, guide.reload);
  useEffect(() => { reloadProperties(); }, [reloadProperties]);
  const pick = (key?: Key) => { setChosen(key); heading.current?.focus(); };
  const mark = async (step: Key) => { await send("POST", "setup/steps", { step }); guide.reload(); pick(undefined); };
  return <>
    <PageHeader title="Setup guide" sub="Eight short steps to a working dashboard. You can leave at any time and continue later." />
    <Remote resource={guide} rows={8}>{(g) => {
      const current = chosen ?? g.next ?? "finish", step = g.steps.find((s) => s.key === current)!, at = g.steps.indexOf(step);
      return <div className="setup">
        <nav aria-label="Setup steps"><div className="setup-progress"><strong>{g.percent}% done</strong><progress max={100} value={g.percent} aria-label="Setup progress" /></div>
          <ol>{g.steps.map((s, i) => <li key={s.key}><button type="button" aria-current={s.key === current ? "step" : undefined} onClick={() => pick(s.key)}><i className={s.done ? "done" : undefined} aria-hidden="true">{s.done ? <Icon name="check" size={13} /> : i + 1}</i><span>{TEXT[s.key][0]}<small>{s.done ? "Done" : s.optional ? "Optional" : TEXT[s.key][1]}</small></span></button></li>)}</ol></nav>
        <div ref={heading} tabIndex={-1} className="setup-step" aria-live="polite">
          <Card title={`${at + 1}. ${TEXT[current][0]}`} action={step.done ? <Badge tone="good">Done</Badge> : undefined}>
            {current === "business" && <Business saved={() => { guide.reload(); pick(undefined); }} />}
            {current === "contact" && <VerifyContact contact={g.contact} done={() => { toast("Confirmed"); guide.reload(); pick(undefined); }} />}
            {current === "plan" && <><p>{g.trial ? `Your free trial runs until ${day(g.trial.endsOn)}. You do not need to pay now, and nothing is charged when it ends.` : "Choose the plan that fits your property."}{g.interestedIn && g.interestedIn !== "trial" ? " You can choose the plan you picked on our website now, and keep the rest of your trial days." : ""}</p><div className="tools">{g.trial && <Button variant="primary" onClick={() => void mark("plan")}>Continue with the trial</Button>}<Button onClick={() => go("Subscription")}>Compare plans</Button></div></>}
            {current === "property" && <>{g.property ? <Notice>{`${g.property.name} is ready.`}</Notice> : <p>Start with one property. You can add others later.</p>}<Button variant="primary" onClick={() => go("Properties", { add: !g.property })}>{g.property ? "Open properties" : "Add your first property"}</Button></>}
            {current === "rooms" && <>{g.beds ? <Notice>{`You have ${plural(g.beds, "bed")}.`}</Notice> : <p>The property setup adds whole floors at once: how many rooms, how many beds in each, and the rent.</p>}<div className="tools"><Button variant="primary" disabled={!g.property} onClick={() => go("Properties", { id: g.property?.id, status: "Rooms" })}>Add floors and rooms</Button><Button disabled={!g.property} onClick={() => go("Import data", { status: "rooms" })}>Import rooms from Excel</Button></div>{!g.property && <p className="quiet">Add a property first.</p>}</>}
            {current === "residents" && <>{g.residents ? <Notice>{`${plural(g.residents, "resident")} added.`}</Notice> : <p>Bring your current residents in from a spreadsheet, or add them one at a time. You can also do this later.</p>}<div className="tools"><Button variant="primary" disabled={!g.beds} onClick={() => go("Import data", { status: "residents" })}>Import from Excel</Button><Button disabled={!g.beds} onClick={() => go("Residents", { add: true })}>Add one resident</Button>{!step.done && <Button variant="link" onClick={() => void mark("residents")}>Do this later</Button>}</div></>}
            {current === "billing" && <><p>Choose the day rent is due, the days of grace and any late fee. Everything else has a sensible start and can be changed at any time.</p><div className="tools"><Button variant="primary" disabled={!g.property} onClick={() => go("Billing", { status: "Billing rules" })}>Set billing rules</Button><Button variant={step.done ? "link" : "secondary"} onClick={() => void mark("billing")}>Use the usual rules</Button></div></>}
            {current === "finish" && (g.completed ? <><Notice>Your workspace is set up.</Notice><Button variant="primary" onClick={() => go("Overview")}>Open the dashboard</Button></> : <><Details items={[["Property", g.property?.name], ["Beds", g.beds], ["Residents", g.residents]]} /><Form submit="Open my dashboard" disabled={g.steps.some((s) => !s.done && s.key !== "finish")} onSubmit={async () => { await send("POST", "setup/finish"); account.reload(); toast("Welcome to NestStay"); go("Overview"); }} />{g.next !== "finish" && <p className="quiet">Finish the earlier steps first.</p>}</>)}
          </Card>
          <div className="tools">{at > 0 && <Button onClick={() => pick(g.steps[at - 1].key)}>Previous</Button>}{at < g.steps.length - 1 && <Button onClick={() => pick(g.steps[at + 1].key)}>Next</Button>}</div>
        </div>
      </div>;
    }}</Remote>
  </>;
}

function Business({ saved }: { saved: () => void }) {
  const account = useResource<Parameters<typeof BusinessForm>[0]["account"]>("account");
  return <Remote resource={account} rows={5}>{(a) => <BusinessForm account={a} submit="Save and continue" saved={saved} />}</Remote>;
}
