import { useId, useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from "react";
import { Button, EmptyState } from ".";

export type Series = { key: string; name: string };
type Point = { label: string } & Record<string, string | number | null>;

// Round numbers for the axis, always including zero.
export function ticks(low: number, high: number, whole = false, count = 4) {
  const [bottom, top] = [Math.min(0, low), Math.max(0, high)];
  if (bottom === top) return [0, 1];
  const rough = (top - bottom) / count, power = 10 ** Math.floor(Math.log10(rough));
  const step = [1, 2, 2.5, 5, 10].map((n) => n * power).find((s) => s >= rough - 1e-9 && (!whole || s % 1 === 0)) ?? 1;
  const marks: number[] = [];
  for (let n = Math.floor(bottom / step); n * step < top + step - 1e-9; n++) marks.push(Math.round(n * step * 1e6) / 1e6);
  return marks;
}
export const compact = (value: number) => Math.abs(value) < 10_000 ? value.toLocaleString("en-IN") : value.toLocaleString("en-IN", { notation: "compact", maximumFractionDigits: 1 });

const W = 640, H = 230, LEFT = 52, RIGHT = 14, TOP = 12, BOTTOM = 28;

// One chart for values over time. Lines for a rate or a running figure, columns for amounts in each period.
// Everything it shows is also in the table behind "Show as table".
export default function Chart({ label, rows, series, kind = "line", format = compact, axis = compact, empty = "Nothing to show for these dates" }: {
  label: string; rows: Point[]; series: Series[]; kind?: "line" | "column"; format?: (value: number) => string; axis?: (value: number) => string; empty?: string;
}) {
  const id = useId(), frame = useRef<HTMLDivElement>(null);
  const [at, setAt] = useState<number>();
  const [table, setTable] = useState(false);
  const read = (row: Point, key: string) => (row[key] === null || row[key] === undefined ? null : Number(row[key]));
  const values = rows.flatMap((r) => series.map((s) => read(r, s.key))).filter((v): v is number => v !== null);
  if (!values.length || values.every((v) => v === 0)) return <EmptyState icon="chart" title={empty} />;

  const marks = ticks(Math.min(...values), Math.max(...values), axis === compact && values.every(Number.isInteger)), [low, high] = [marks[0], marks[marks.length - 1]];
  const slot = (W - LEFT - RIGHT) / rows.length, x = (i: number) => LEFT + slot * (i + 0.5), y = (v: number) => TOP + (H - TOP - BOTTOM) * (1 - (v - low) / (high - low));
  const every = Math.ceil(rows.length / 8), width = Math.min(24, (slot * 0.7 - 2 * (series.length - 1)) / series.length);
  const column = (i: number, n: number, v: number) => {
    const left = x(i) - (width * series.length + 2 * (series.length - 1)) / 2 + n * (width + 2), [zero, end] = [y(0), y(v)], r = Math.min(4, width / 2, Math.abs(zero - end)), d = end < zero ? 1 : -1;
    return `M${left} ${zero}V${end + r * d}q0 ${-r * d} ${r} ${-r * d}H${left + width - r}q${r} 0 ${r} ${r * d}V${zero}z`;
  };
  // A month without a figure leaves a gap. It is not drawn as zero.
  const line = (key: string) => rows.reduce((path, r, i) => { const v = read(r, key); return v === null ? path : `${path}${i && read(rows[i - 1], key) !== null ? "L" : "M"}${x(i)} ${y(v)}`; }, "");
  const point = (e: PointerEvent<SVGSVGElement>) => { const box = e.currentTarget.getBoundingClientRect(); setAt(Math.max(0, Math.min(rows.length - 1, Math.floor((((e.clientX - box.left) / box.width) * W - LEFT) / slot)))); };
  const step = (e: KeyboardEvent) => {
    const next = { ArrowRight: (at ?? -1) + 1, ArrowLeft: (at ?? rows.length) - 1, Home: 0, End: rows.length - 1 }[e.key];
    if (e.key === "Escape") setAt(undefined);
    if (next === undefined) return;
    e.preventDefault();
    setAt(Math.max(0, Math.min(rows.length - 1, next)));
  };
  const shown = at === undefined ? undefined : rows[at];
  return (
    <figure className="chart">
      <div className="chart-head">
        {series.length > 1 && <ul className="legend">{series.map((s, n) => <li key={s.key}><i className={`${kind} s${n + 1}`} aria-hidden="true" />{s.name}</li>)}</ul>}
        <Button variant="link" aria-pressed={table} aria-label={`${table ? "Show as chart" : "Show as table"}: ${label}`} onClick={() => setTable(!table)}>{table ? "Show as chart" : "Show as table"}</Button>
      </div>
      {table ? (
        <div className="table-scroll" role="region" aria-label={label} tabIndex={0}><table><caption className="sr-only">{label}</caption><thead><tr><th scope="col">Period</th>{series.map((s) => <th key={s.key} scope="col" className="numeric">{s.name}</th>)}</tr></thead>
          <tbody>{rows.map((r) => <tr key={r.label}><td data-label="Period">{r.label}</td>{series.map((s) => { const v = read(r, s.key); return <td key={s.key} data-label={s.name} className="numeric">{v === null ? "—" : format(v)}</td>; })}</tr>)}</tbody></table></div>
      ) : (
        <div className="plot" ref={frame} tabIndex={0} role="group" aria-label={`${label}. Use the arrow keys to read each period.`} onKeyDown={step} onBlur={() => setAt(undefined)}>
          <svg viewBox={`0 0 ${W} ${H}`} role="img" aria-label={label} onPointerMove={point} onPointerDown={point} onPointerLeave={() => setAt(undefined)}>
            {marks.map((m) => <g key={m}><line className={m === 0 ? "base" : "rule"} x1={LEFT} x2={W - RIGHT} y1={y(m)} y2={y(m)} /><text x={LEFT - 8} y={y(m) + 4} textAnchor="end">{axis(m)}</text></g>)}
            {rows.map((r, i) => i % every === 0 && <text key={r.label} x={x(i)} y={H - 8} textAnchor="middle">{r.label}</text>)}
            {at !== undefined && (kind === "line" ? <line className="cross" x1={x(at)} x2={x(at)} y1={TOP} y2={H - BOTTOM} /> : <rect className="band" x={LEFT + slot * at} y={TOP} width={slot} height={H - TOP - BOTTOM} />)}
            {series.map((s, n) => kind === "column"
              ? rows.map((r, i) => { const v = read(r, s.key); return v ? <path key={s.key + i} className={`fill s${n + 1}`} d={column(i, n, v)} /> : null; })
              : <g key={s.key}><path className={`stroke s${n + 1}`} d={line(s.key)} />{rows.map((r, i) => { const v = read(r, s.key); return v !== null && (i === at || i === rows.length - 1 || rows.length === 1) ? <circle key={i} className={`dot s${n + 1}`} cx={x(i)} cy={y(v)} r={4.5} /> : null; })}</g>)}
          </svg>
          {shown && <div className="tip" role="status" aria-describedby={id} style={{ left: `${(x(at!) / W) * 100}%`, transform: `translateX(${at! > rows.length / 2 ? "calc(-100% - 10px)" : "10px"})` }}>
            <small id={id}>{shown.label}</small>{series.map((s, n) => { const v = read(shown, s.key); return <span key={s.key}><i className={`line s${n + 1}`} aria-hidden="true" /><b>{v === null ? "No data" : format(v)}</b> {s.name}</span>; })}
          </div>}
        </div>
      )}
    </figure>
  );
}

// Amounts for a few named things, largest first as given. The number is always written, so nothing depends on the bar.
export function Bars({ label, rows, format = compact, empty = "Nothing to show", full }: { full?: number; label: string; rows: { name: string; value: number; note?: ReactNode }[]; format?: (value: number) => string; empty?: string }) {
  // A percentage is drawn as a part of the whole; anything else against the largest row.
  const most = full ?? Math.max(0, ...rows.map((r) => Math.abs(r.value)));
  if (!rows.length) return <EmptyState icon="chart" title={empty} />;
  return <ul className="hbars" aria-label={label}>{rows.map((r) => <li key={r.name} className={r.value < 0 ? "below" : undefined}><div><span>{r.name}</span><strong>{format(r.value)}</strong></div><i aria-hidden="true">{r.value !== 0 && <b style={{ width: `${(Math.abs(r.value) / most) * 100}%` }} />}</i>{r.note && <small>{r.note}</small>}</li>)}</ul>;
}

// How much of a limit is used. The colour repeats what the words say.
export function Meter({ name, used, limit, unit = "", percent }: { name: string; used: string; limit: string | null; unit?: string; percent: number | null }) {
  const state = percent === null ? "" : percent >= 100 ? "full" : percent >= 80 ? "near" : "";
  return <li className={`meter ${state}`}><div><span>{name}</span><strong>{limit === null ? `${used}${unit}` : `${used} of ${limit}${unit}`}</strong></div>
    {percent !== null && <progress max={100} value={Math.min(100, percent)} aria-label={`${name}: ${percent}% used`} />}
    <small>{percent === null ? "No limit in your plan" : percent >= 100 ? "Limit reached" : percent >= 80 ? `${percent}% used, close to the limit` : `${percent}% used`}</small></li>;
}
