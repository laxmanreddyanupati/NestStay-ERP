import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { query } from "../../lib/api";
import { day, inr, month as monthName, plural } from "../../lib/format";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, EmptyState, PageHeader, Remote, Stat, Stats } from "../../ui";
import { MoveOutDialog } from "./MovesPages";
import { sharingName } from "./common";

type Vacancy = { residentId: number; resident: string; roomId: number; room: string; bed: number; property: string; sharing: number; isAc: boolean; rent: number; date: string; confirmed: boolean };
type Data = { today: string; freeNow: number; beds: number; occupied: number; windows: { days: number; confirmed: number; expected: number }[]; overdue: Vacancy[]; items: Vacancy[]; waiting: number };

export default function VacanciesPage() {
  const { propertyId, revision, go } = useWorkspace();
  const data = useResource<Data>("vacancies" + query({ propertyId, days: 90 }));
  useReloadOn(revision, data.reload);
  const [notice, setNotice] = useState(false);
  return (
    <>
      <PageHeader title="Vacancy forecast" sub="Confirmed dates come from approved notices. Expected dates are residents' own plans."><Button onClick={() => go("Move-outs")}>Move-out notices</Button><Button variant="primary" icon="plus" onClick={() => setNotice(true)}>Record notice</Button></PageHeader>
      <Remote resource={data} rows={6}>{(d) => <>
        <Stats label="Beds becoming free">
          <Stat label="Free now" value={d.freeNow} note={`of ${plural(d.beds, "bed")}`} />
          {d.windows.map((w) => <Stat key={w.days} label={`Next ${w.days} days`} value={w.confirmed} note={w.expected ? `and ${w.expected} expected` : "confirmed"} />)}
          <Stat label="Waiting list" value={d.waiting} note={d.waiting === 1 ? "person" : "people"} />
        </Stats>
        {d.overdue.length > 0 && <Card title="Past their checkout date" className="highlight"><Alert>These beds still belong to the resident until you check them out.</Alert><List items={d.overdue} open={() => go("Residents", { status: "Active" })} label="Open residents" /></Card>}
        <Calendar items={d.items} today={d.today} />
        <Card title="Next 90 days">{d.items.length ? <List items={d.items} open={() => go("Bed board")} label="Open bed board" /> : <EmptyState icon="calendar" title="Nobody is planning to leave">When a notice is approved, the bed appears here with its date.</EmptyState>}</Card>
      </>}</Remote>
      {notice && <MoveOutDialog close={() => setNotice(false)} />}
    </>
  );
}

function List({ items, open, label }: { items: Vacancy[]; open: () => void; label: string }) {
  return <><ul className="queue">{items.map((v) => <li key={v.residentId}><div><strong>{v.property} · Room {v.room}, bed {v.bed}</strong><small>{v.resident} · {sharingName(v.sharing)}, {v.isAc ? "AC" : "non-AC"} · {inr(v.rent)}</small></div><small>{day(v.date)} <Badge tone={v.confirmed ? "good" : "warn"}>{v.confirmed ? "Confirmed" : "Expected"}</Badge></small></li>)}</ul><Button variant="link" onClick={open}>{label}</Button></>;
}

function Calendar({ items, today }: { items: Vacancy[]; today: string }) {
  const [offset, setOffset] = useState(0);
  const [picked, setPicked] = useState<string>();
  const [y, m] = today.split("-").map(Number), first = new Date(Date.UTC(y, m - 1 + offset, 1)), days = new Date(Date.UTC(y, m + offset, 0)).getUTCDate(), key = first.toISOString().slice(0, 7), lead = (first.getUTCDay() + 6) % 7;
  return <Card title={monthName(key)} action={<div className="actions"><Button disabled={offset <= 0} onClick={() => setOffset(offset - 1)}>Previous month</Button><Button disabled={offset >= 3} onClick={() => setOffset(offset + 1)}>Next month</Button></div>}>
    <div className="calendar" role="group" aria-label={`Vacancies in ${monthName(key)}`}>
      {["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"].map((d) => <div className="weekday" key={d}>{d}</div>)}
      {Array.from({ length: lead }, (_, i) => <div className="outside" key={"b" + i} />)}
      {Array.from({ length: days }, (_, i) => {
        const date = `${key}-${String(i + 1).padStart(2, "0")}`, own = items.filter((v) => v.date === date);
        return <div key={date} className={own.length ? undefined : "free"} aria-current={date === today ? "date" : undefined}><time dateTime={date}>{i + 1}</time>{own.map((v) => <button type="button" key={v.residentId} className={v.confirmed ? undefined : "expected"} aria-pressed={picked === date} onClick={() => setPicked(picked === date ? undefined : date)}>{v.room} / {v.bed}<span className="sr-only">, {v.property}, {v.confirmed ? "confirmed" : "expected"}</span></button>)}</div>;
      })}
      {Array.from({ length: (7 - ((lead + days) % 7)) % 7 }, (_, i) => <div className="outside" key={"a" + i} />)}
    </div>
    {!items.some((v) => v.date.startsWith(key)) && <p className="quiet">No beds become free in this month.</p>}
    {picked && <List items={items.filter((v) => v.date === picked)} open={() => setPicked(undefined)} label="Hide" />}
  </Card>;
}
