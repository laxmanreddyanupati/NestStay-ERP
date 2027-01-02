import { useEffect, useRef, useState, type PointerEvent } from "react";
import { useWorkspace } from "../../app/workspace";
import { query } from "../../lib/api";
import { useReloadOn, useResource } from "../../lib/hooks";
import { Button, EmptyState, PageHeader, Remote, Tabs } from "../../ui";
import FloorPanel from "./FloorPanel";
import type { BedStatus, FloorData, FloorProps, PlanBed, PlanRoom } from "./floorTypes";
import "./floorPlan.css";

const statuses: BedStatus[] = ["Occupied", "Available", "Reserved", "Maintenance", "Inactive"];
const money = new Intl.NumberFormat("en-IN", {
  style: "currency",
  currency: "INR",
  maximumFractionDigits: 2,
  minimumFractionDigits: 0,
});
const numberOrder = new Intl.Collator("en", { numeric: true, sensitivity: "base" });

function sharing(beds: number) {
  if (beds === 1) return "Single";
  if (beds === 2) return "Double";
  if (beds === 3) return "Triple";
  return `${beds}-sharing`;
}

function bedCounts(rooms: PlanRoom[]) {
  const counts = { Occupied: 0, Available: 0, Reserved: 0, Maintenance: 0, Inactive: 0 };
  for (const room of rooms) {
    for (const bed of room.beds) counts[bed.status]++;
  }
  const total = Object.values(counts).reduce((sum, value) => sum + value, 0);
  return { counts, total, occupancy: total ? Math.round((counts.Occupied * 1000) / total) / 10 : 0 };
}

const icons = {
  building: "M3 21h18M5 21V4l10-2v19m0-13h4v13M9 7h2m-2 4h2m-2 4h2",
  layers: "m2 7 10-5 10 5-10 5zM2 12l10 5 10-5M2 17l10 5 10-5",
  filter: "M3 6h18M6 12h12m-9 6h6",
  plus: "M4 12h16M12 4v16",
  minus: "M4 12h16",
  expand: "M3 9V3h6m6 0h6v6m0 6v6h-6m-6 0H3v-6",
  shrink: "M3 9h6V3m6 0v6h6m0 6h-6v6m-6 0v-6H3",
  plan: "M3 3h18v18H3zM11 3v7m0 5v6m0-10h5m3 0h2",
  chart: "M4 21V11h3v10zM11 21V3h3v18zM18 21V7h3v14z",
  chevron: "m7 10 5 5 5-5",
  back: "m15 6-6 6 6 6",
  forward: "m9 6 6 6-6 6",
  details: "M4 7h16M4 12h16M4 17h10",
};

function Mark({ name, size = 17 }: { name: keyof typeof icons; size?: number }) {
  return (
    <svg
      aria-hidden="true"
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.7"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      <path d={icons[name]} />
    </svg>
  );
}

function ServiceCore({ north }: { north: boolean }) {
  return (
    <div className="fp-core">
      {north ? (
        <svg viewBox="0 0 70 76" fill="none" stroke="currentColor" strokeWidth="1.6" aria-hidden="true">
          <path d="M9 69V21h52v48zM35 21v48" fill="#eeeae0" />
          <path d="M14 69V26h42v43M35 26v43M6 70h58M24 15V3m-5 5 5-5 5 5m17-5v12m-5-5 5 5 5-5" />
          <path d="M18 29h13v37H18zM39 29h13v37H39z" fill="#fbf9f2" stroke="none" />
        </svg>
      ) : (
        <svg viewBox="0 0 70 76" stroke="currentColor" fill="none" aria-hidden="true">
          <path d="M5 3h60v70H5zM5 18h60M35 18v55" strokeWidth="2" />
          {Array.from({ length: 8 }, (_, i) => (
            <path key={i} d={`M5 ${24 + i * 6}h60`} opacity=".65" />
          ))}
          <path d="M19 67V11h31v50m-6-7 6 8 6-8" strokeWidth="2.2" />
        </svg>
      )}
      {north ? "Lift" : "Stairs"}
    </div>
  );
}

// Rooms on either side of the corridor share walls. Keep placement independent of
// occupancy and filters, so a reservation never changes the position of a room.
function wings(rooms: PlanRoom[]) {
  const north: PlanRoom[] = [],
    south: PlanRoom[] = [];
  const ordered = [...rooms].sort((a, b) => a.position - b.position || numberOrder.compare(a.number, b.number));
  let northSlots = Math.ceil(ordered.length / 2) - ordered.filter((r) => r.side === "North").length;
  for (const room of ordered) {
    if (room.side === "North" || (room.side === "Auto" && northSlots > 0)) {
      north.push(room);
      if (room.side === "Auto") northSlots--;
    } else {
      south.push(room);
    }
  }
  return [north, south];
}

function columns(room: PlanRoom) {
  if (room.layout === "Rows") return room.capacity;
  if (room.layout === "Paired") return Math.min(2, room.capacity);
  return room.capacity <= 3 ? room.capacity : Math.ceil(room.capacity / 2);
}

function Bed({ bed, room, open }: { bed: PlanBed; room: PlanRoom; open: () => void }) {
  const name = bed.residentName || (bed.status === "Reserved" ? bed.note : "");
  const description = `Room ${room.number}, bed ${bed.number}, ${bed.status}`;
  const label = [description, name || bed.note].filter(Boolean).join(" · ");
  return (
    <button className="fp-bed" data-status={bed.status} onClick={open}>
      {/* The spoken name. Everything drawn below repeats it for sighted users. */}
      <span className="sr-only">{label}</span>
      <span className="fp-frame" aria-hidden="true">
        <span className="fp-pillow" />
        <span className="fp-quilt">{bed.number}</span>
      </span>
      <span className="fp-bed-label" aria-hidden="true">
        {name && <strong>{name}</strong>}
        <span>{bed.status}</span>
      </span>
      <span className="fp-tooltip" role="tooltip" aria-hidden="true">
        {description}
        {(name || bed.note) && <strong>{name || bed.note}</strong>}
        Room rate {money.format(room.rent)} / month
      </span>
    </button>
  );
}

type Selection = { roomId?: number; bed?: PlanBed };

function Wing({
  rooms,
  north,
  filter,
  select,
  singleWing,
}: {
  rooms: PlanRoom[];
  north: boolean;
  singleWing: boolean;
  filter: string;
  select: (choice: Selection) => void;
}) {
  if (!rooms.length) return null;
  return (
    <div className={north ? "fp-wing fp-north" : "fp-wing fp-south"}>
      <div className="fp-services">
        <ServiceCore north={north} />
        {singleWing && <ServiceCore north={!north} />}
      </div>
      {rooms.map((room) => {
        const matches = !filter || room.beds.some((bed) => bed.status === filter);
        const cols = columns(room);
        return (
          <section
            key={room.id}
            className="fp-room"
            inert={!matches}
            aria-label={`Room ${room.number}`}
            style={{ flexGrow: Math.max(cols, 2), minWidth: Math.max(198, 26 + cols * 87) }}
          >
            <span className="fp-window" aria-hidden="true" />
            <button
              className="fp-room-title"
              data-room-id={room.id}
              onClick={() => select({ roomId: room.id })}
              title={`Room ${room.number} · ${money.format(room.rent)} / month · Details and history`}
            >
              <span className="sr-only">Room {room.number} settings</span>
              <strong aria-hidden="true">{room.number}</strong>
              <span aria-hidden="true">
                {sharing(room.capacity)} · {room.isAc ? "AC" : "Non-AC"}
              </span>
              <Mark name="details" size={15} />
            </button>
            <div className="fp-beds" style={{ gridTemplateColumns: `repeat(${cols}, minmax(0, 1fr))` }}>
              {room.beds.map((bed) => (
                <Bed key={bed.number} room={room} bed={bed} open={() => select({ roomId: room.id, bed })} />
              ))}
            </div>
            <span className="fp-door" aria-hidden="true" />
          </section>
        );
      })}
    </div>
  );
}

function PlanDrawing({
  rooms,
  select,
  expanded,
  toggle,
}: {
  rooms: PlanRoom[];
  select: (choice: Selection) => void;
  expanded: boolean;
  toggle: () => void;
}) {
  const [north, south] = wings(rooms);
  const [zoom, setZoom] = useState(100);
  const [filter, setFilter] = useState("");
  const [overflow, setOverflow] = useState(false);
  const drag = useRef<{ x: number; y: number } | null>(null);
  const viewport = useRef<HTMLDivElement>(null);
  const { counts, occupancy, total } = bedCounts(rooms);
  const visibleRooms = [...north, ...south].filter(
    (room) => !filter || room.beds.some((bed) => bed.status === filter),
  );
  useEffect(() => {
    const canvas = viewport.current;
    if (!canvas) return;
    const observer = new ResizeObserver(() => setOverflow(canvas.scrollWidth > canvas.clientWidth + 1));
    observer.observe(canvas);
    if (canvas.firstElementChild) observer.observe(canvas.firstElementChild);
    return () => observer.disconnect();
  }, [zoom]);
  function findRoom(id: number) {
    const button = viewport.current?.querySelector<HTMLButtonElement>(`[data-room-id="${id}"]`);
    button?.focus({ preventScroll: true });
    button?.closest(".fp-room")?.scrollIntoView({ block: "nearest", inline: "center" });
  }

  function zoomBy(amount: number) {
    const canvas = viewport.current;
    const next = amount ? zoom + amount : 100;
    if (canvas) {
      const x = canvas.scrollLeft + canvas.clientWidth / 2;
      const y = canvas.scrollTop + canvas.clientHeight / 2;
      requestAnimationFrame(() => {
        canvas.scrollLeft = amount ? (x * next) / zoom - canvas.clientWidth / 2 : 0;
        canvas.scrollTop = amount ? (y * next) / zoom - canvas.clientHeight / 2 : 0;
      });
    }
    setZoom(next);
  }

  function startDrag(event: PointerEvent<HTMLDivElement>) {
    if (event.pointerType !== "mouse" || event.button !== 0 || (event.target as HTMLElement).closest("button"))
      return;
    const canvas = event.currentTarget;
    if (canvas.scrollWidth <= canvas.clientWidth && canvas.scrollHeight <= canvas.clientHeight) return;
    canvas.setPointerCapture(event.pointerId);
    drag.current = { x: event.clientX + canvas.scrollLeft, y: event.clientY + canvas.scrollTop };
  }

  const idealWidth = Math.max(
    ...[north, south].map((wing) =>
      wing.reduce((width, room) => width + Math.max(235, 116 * columns(room)), 162),
    ),
  );

  return (
    <>
      <div className="fp-toolbar">
        <label className="fp-select">
          <Mark name="filter" />
          <select
            aria-label="Filter rooms by status"
            value={filter}
            onChange={(e) => setFilter(e.target.value)}
          >
            <option value="">All rooms</option>
            {statuses.map((status) => (
              <option key={status}>{status}</option>
            ))}
          </select>
          <Mark name="chevron" />
        </label>
        <div className="fp-tools">
          <button aria-label="Zoom out" title="Zoom out" disabled={zoom <= 40} onClick={() => zoomBy(-20)}>
            <Mark name="minus" />
          </button>
          <button title="Reset zoom" onClick={() => zoomBy(0)}>
            <span className="sr-only">Reset zoom</span>
            <span aria-hidden="true">{zoom}%</span>
          </button>
          <button aria-label="Zoom in" title="Zoom in" disabled={zoom >= 200} onClick={() => zoomBy(20)}>
            <Mark name="plus" />
          </button>
          <button
            aria-label={expanded ? "Exit fullscreen" : "Fullscreen"}
            title={expanded ? "Exit fullscreen" : "Fullscreen"}
            onClick={toggle}
          >
            <Mark name={expanded ? "shrink" : "expand"} />
          </button>
        </div>
      </div>
      <div className="fp-legend" aria-label="Floor bed counts">
        {statuses.map((status) => (
          <button
            key={status}
            data-status={status}
            aria-pressed={filter === status}
            title={`Highlight rooms with ${status.toLowerCase()} beds`}
            onClick={() => setFilter(filter === status ? "" : status)}
          >
            <i />
            {status} <b>{counts[status]}</b>
          </button>
        ))}
        <strong title={`${counts.Occupied} of ${total} beds occupied`}>{occupancy}% occupied</strong>
      </div>
      <div className="fp-navigation">
        {filter && (
          <div className="fp-filter-note" role="status">
            {visibleRooms.length} of {rooms.length} rooms with {filter.toLowerCase()} beds
            <button onClick={() => setFilter("")}>Clear filter</button>
          </div>
        )}
        {overflow && visibleRooms.length > 0 && (
          <div className="fp-jump" role="group" aria-label="Find room">
            <span>Go to</span>
            {visibleRooms.map((room) => (
              <button key={room.id} onClick={() => findRoom(room.id)} aria-label={`Go to room ${room.number}`}>
                {room.number}
              </button>
            ))}
          </div>
        )}
      </div>
      <div
        className="fp-scroll"
        ref={viewport}
        tabIndex={0}
        role="region"
        aria-label="Floor plan. Scroll or drag to navigate."
        onPointerDown={startDrag}
        onLostPointerCapture={() => {
          drag.current = null;
        }}
        onPointerMove={(event) => {
          if (drag.current) {
            event.currentTarget.scrollLeft = drag.current.x - event.clientX;
            event.currentTarget.scrollTop = drag.current.y - event.clientY;
          }
        }}
      >
        <div className="fp-paper" style={{ zoom: zoom / 100 }}>
          <div className="fp-blueprint" style={{ maxWidth: Math.max(460, idealWidth) }}>
            <Wing rooms={north} north filter={filter} select={select} singleWing={!south.length} />
            <div className="fp-corridor">
              <span aria-hidden="true">←</span>
              Corridor
              <span aria-hidden="true">→</span>
            </div>
            <Wing rooms={south} north={false} filter={filter} select={select} singleWing={!north.length} />
          </div>
        </div>
      </div>
    </>
  );
}

function PlanView(props: FloorProps) {
  const { data, owner, go } = props;
  const [expanded, setExpanded] = useState(false);
  useEffect(() => {
    function onEscape(e: KeyboardEvent) {
      if (e.key === "Escape" && !document.querySelector("dialog[open]")) setExpanded(false);
    }
    if (expanded) window.addEventListener("keydown", onEscape);
    return () => window.removeEventListener("keydown", onEscape);
  }, [expanded]);

  const [building, setBuilding] = useState<number>();
  const [level, setLevel] = useState<number>();
  const [choice, setChoice] = useState<Selection>();
  const property = data.properties.find((p) => p.id === building) || data.properties[0];
  const rooms = data.rooms.filter((room) => room.propertyId === property?.id);
  const levels = [...new Set(rooms.map((room) => room.floor))].sort((a, b) => a - b);
  const floor = level != null && levels.includes(level) ? level : (levels[0] ?? 1);
  const index = levels.indexOf(floor);
  const floorRooms = rooms.filter((room) => room.floor === floor);
  const room = floorRooms.find((room) => room.id === choice?.roomId);
  const bed = room?.beds.find((bed) => bed.number === choice?.bed?.number);
  const stale =
    (choice?.roomId != null && !room) ||
    bed?.status !== choice?.bed?.status ||
    bed?.residentId !== choice?.bed?.residentId ||
    bed?.note !== choice?.bed?.note;

  useEffect(() => {
    if (stale) setChoice(undefined);
  }, [stale]);

  if (!property) {
    return (
      <EmptyState icon="building" title="No properties yet">{owner && <Button onClick={() => go("Properties", { add: true })}>Add property</Button>}</EmptyState>
    );
  }

  return (
    <section className={expanded && floorRooms.length ? "fp-view fp-expanded" : "fp-view"}>
      <div className="fp-selection">
        <label className="fp-select fp-building">
          <Mark name="building" />
          <select
            aria-label="Building"
            value={property.id}
            onChange={(e) => {
              setBuilding(Number(e.target.value));
              setLevel(undefined);
            }}
          >
            {data.properties.map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </select>
          <Mark name="chevron" />
        </label>
        {!!levels.length && (
          <div className="fp-level">
            <button
              aria-label="Previous floor"
              title="Previous floor"
              disabled={index <= 0}
              onClick={() => setLevel(levels[index - 1])}
            >
              <Mark name="back" />
            </button>
            <label className="fp-select">
              <Mark name="layers" />
              <select aria-label="Floor" value={floor} onChange={(e) => setLevel(Number(e.target.value))}>
                {levels.map((level) => (
                  <option key={level} value={level}>
                    {level === 0 ? "Ground" : `Floor ${level}`}
                  </option>
                ))}
              </select>
              <Mark name="chevron" />
            </label>
            <button
              aria-label="Next floor"
              title="Next floor"
              disabled={index >= levels.length - 1}
              onClick={() => setLevel(levels[index + 1])}
            >
              <Mark name="forward" />
            </button>
          </div>
        )}
        {owner && (
          <button className="fp-action" onClick={() => setChoice({})}>
            <Mark name="plus" />
            Add room
          </button>
        )}
      </div>
      {floorRooms.length ? (
        <PlanDrawing
          key={`${property.id}-${floor}`}
          rooms={floorRooms}
          select={setChoice}
          expanded={expanded}
          toggle={() => setExpanded(!expanded)}
        />
      ) : (
        <EmptyState icon="plan" title={`No rooms at ${property.name}`}>{owner ? "Add your first room to start the floor plan." : "Your owner can add rooms here."}</EmptyState>
      )}
      {choice && !stale && (
        <FloorPanel
          {...props}
          propertyId={property.id}
          floor={floor}
          room={room}
          bed={bed}
          close={() => setChoice(undefined)}
        />
      )}
    </section>
  );
}

const views = ["Plan view", "Occupancy"] as const;

export default function FloorPlan() {
  const { owner, propertyId, go, revision, changed } = useWorkspace();
  const [view, setView] = useState<(typeof views)[number]>("Plan view");
  const plan = useResource<{ floorPlan: FloorData }>("dashboard" + query({ propertyId }));
  useReloadOn(revision, plan.reload);
  return (
    <>
      <PageHeader title="Rooms & beds" sub="A schematic drawn from your room data. Positions are illustrative, not measured.">
        <Tabs label="View" options={views} value={view} onChange={setView} />
      </PageHeader>
      <Remote resource={plan} rows={6}>
        {({ floorPlan }) => <div className="fp-root">{view === "Occupancy" ? <OccupancyCharts data={floorPlan} /> : <PlanView data={floorPlan} owner={owner} go={go} refresh={changed} />}</div>}
      </Remote>
    </>
  );
}

export function OccupancyCharts({ data }: { data: FloorData }) {
  const { total, counts, occupancy } = bedCounts(data.rooms);
  const distribution = new Map<number, number>();
  const floors = new Map<string, PlanRoom[]>();
  for (const room of data.rooms) {
    distribution.set(room.capacity, (distribution.get(room.capacity) ?? 0) + 1);
    const key = `${room.propertyId}-${room.floor}`;
    if (!floors.has(key)) floors.set(key, []);
    floors.get(key)!.push(room);
  }
  const ordered = [...floors.values()].sort(
    ([a], [b]) => numberOrder.compare(a.property, b.property) || a.floor - b.floor,
  );
  const mix = [...distribution].sort(([a], [b]) => a - b);
  const metrics = [
    ["Properties", data.properties.length],
    ["Floors", floors.size],
    ["Rooms", data.rooms.length],
    ["Total beds", total],
    ["Active residents", data.activeResidents],
    ["Expected monthly rent", money.format(data.expectedRent)],
    ["Outstanding rent", money.format(data.outstanding)],
  ];
  const segments = statuses.map((status) => {
    const share = total ? (counts[status] * 100) / total : 0;
    return { status, share };
  });
  let offset = 0;

  return (
    <section className="fp-analytics" aria-label="Occupancy across all properties">
      <dl className="fp-metrics">
        {metrics.map(([label, value]) => (
          <div key={label}>
            <dt>{label}</dt>
            <dd>{value}</dd>
          </div>
        ))}
      </dl>
      <div className="fp-chart-row">
        <section>
          <h2>Bed occupancy</h2>
          <div className="fp-usage">
            <div className="fp-donut">
              <svg viewBox="0 0 120 120" aria-hidden="true">
                <circle cx="60" cy="60" r="51" stroke="var(--track)" />
                {segments.map(({ status, share }) => {
                  const start = offset;
                  offset += share;
                  return (
                    <circle
                      key={status}
                      data-status={status}
                      cx="60"
                      cy="60"
                      r="51"
                      pathLength="100"
                      stroke="var(--fp-accent)"
                      strokeDasharray={`${share} ${100 - share}`}
                      strokeDashoffset={-start}
                    />
                  );
                })}
              </svg>
              <strong>{occupancy}%</strong> occupied
            </div>
            <dl className="fp-breakdown">
              {statuses.map((status) => (
                <div data-status={status} key={status}>
                  <dt>
                    <i />
                    {status}
                  </dt>
                  <dd>{counts[status]}</dd>
                </div>
              ))}
            </dl>
          </div>
        </section>
        <section>
          <h2>Room sharing</h2>
          {!mix.length && <p>No rooms yet</p>}
          {mix.map(([capacity, count]) => (
            <div key={capacity} className="fp-bar fp-sharing">
              <span>{sharing(capacity)}</span>
              <div>
                <i style={{ width: `${(100 * count) / data.rooms.length}%` }} />
              </div>
              <b>
                {count} {count === 1 ? "room" : "rooms"}
              </b>
            </div>
          ))}
        </section>
      </div>
      <section className="fp-floors">
        <h2>Occupancy by floor</h2>
        {!ordered.length && <p>No floors yet</p>}
        {ordered.map((rooms) => {
          const { occupancy, total, counts } = bedCounts(rooms);
          const { property, propertyId, floor } = rooms[0];
          return (
            <div className="fp-bar" key={`${propertyId}-${floor}`}>
              <span>
                {property} · {floor === 0 ? "Ground" : `Floor ${floor}`}
              </span>
              <div>
                <i style={{ width: `${occupancy}%` }} />
              </div>
              <b>
                {counts.Occupied} / {total} beds · {occupancy}%
              </b>
            </div>
          );
        })}
      </section>
    </section>
  );
}
