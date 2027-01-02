import { useEffect, useId, useState, type ReactNode } from "react";
import { download, query, type Paged } from "../lib/api";
import { useDebounced, useReloadOn, useResource } from "../lib/hooks";
import { Alert, Button, EmptyState, type Choice, type IconName } from ".";

export type Row = Record<string, any> & { id: number };
export type Column<T extends Row = Row> = { key: string; label: string; sort?: boolean | string; numeric?: boolean; render?: (row: T) => ReactNode };
export type Filter = { key: string; label: string; options: Choice[]; all?: string };
export type Params = Record<string, string | number | boolean | undefined>;

const PAGE_SIZES = [10, 25, 50, 100];

// Every list in the app. The server searches, filters, sorts and pages; the table shows what it returns.
export default function DataTable<T extends Row = Row>({ path, label, columns, params = {}, search = "Search", filters = [], initial = {}, dates, actions, exportName, revision, empty, icon, initialSort, textFilters = [], onRows }: {
  path: string; label: string; columns: Column<T>[]; params?: Params; search?: string | false; filters?: Filter[]; initial?: Record<string, string>; dates?: boolean; actions?: (row: T, reload: () => void) => ReactNode;
  exportName?: string; revision?: unknown; empty?: { title: string; hint?: ReactNode }; icon?: IconName; initialSort?: { key: string; dir: "asc" | "desc" }; textFilters?: { key: string; label: string }[];
  // Lets a page keep an open dialog in step with the row it belongs to.
  onRows?: (rows: T[]) => void;
}) {
  const [text, setText] = useState("");
  const [chosen, setChosen] = useState<Record<string, string>>(initial);
  const [sort, setSort] = useState(initialSort);
  const [size, setSize] = useState(10);
  const [failed, setFailed] = useState("");
  const term = useDebounced(text.trim()), settled = useDebounced(chosen);
  const criteria = query({ ...params, ...settled, search: term, sort: sort?.key, dir: sort?.dir });
  // The page belongs to one set of criteria, so changing any of them starts again at page one in a single request.
  const [position, setPosition] = useState({ criteria, page: 1 });
  const page = position.criteria === criteria ? position.page : 1;
  const join = criteria ? criteria + "&" : "?";
  const { data, error, loading, reload } = useResource<Paged<T>>(`${path}${join}page=${page}&pageSize=${size}`);
  useReloadOn(revision, reload);
  // The last row of the last page was removed.
  useEffect(() => { if (data && !loading && page > 1 && !data.items.length) setPosition({ criteria, page: page - 1 }); }, [data, loading, page, criteria]);

  useEffect(() => { if (data) onRows?.(data.items); }, [data, onRows]);

  const id = useId();
  const total = data?.total ?? 0, pages = Math.max(1, Math.ceil(total / size)), rows = data?.items ?? [];
  const filtered = !!term || Object.values(settled).some(Boolean);
  const pick = (key: string, value: string) => setChosen((c) => ({ ...c, [key]: value }));
  const width = columns.length + (actions ? 1 : 0);
  return (
    <div className="data">
      <div className="filters" role="group" aria-label={`Filter ${label.toLowerCase()}`}>
        {search !== false && <input type="search" aria-label={search} placeholder={search} value={text} onChange={(e) => setText(e.target.value)} />}
        {textFilters.map((f) => <input key={f.key} aria-label={f.label} placeholder={f.label} value={chosen[f.key] ?? ""} onChange={(e) => pick(f.key, e.target.value.trim())} />)}
        {filters.map((f) => (
          <select key={f.key} aria-label={f.label} value={chosen[f.key] ?? ""} onChange={(e) => pick(f.key, e.target.value)}>
            <option value="">{f.all ?? "All statuses"}</option>
            {f.options.map((o) => typeof o === "string" ? <option key={o}>{o}</option> : <option key={o.value} value={o.value}>{o.label}</option>)}
          </select>
        ))}
        {dates && <span className="range"><label htmlFor={id + "f"}>From</label><input id={id + "f"} type="date" value={chosen.from ?? ""} max={chosen.to} onChange={(e) => pick("from", e.target.value)} />
          <label htmlFor={id + "t"}>To</label><input id={id + "t"} type="date" value={chosen.to ?? ""} min={chosen.from} onChange={(e) => pick("to", e.target.value)} /></span>}
        {filtered && <Button variant="link" onClick={() => { setText(""); setChosen({}); }}>Clear filters</Button>}
        {exportName && <Button className="export" disabled={!total} onClick={() => { setFailed(""); download(`${path}${join}format=csv`, exportName + ".csv").catch((e) => setFailed(e.message)); }}>Export CSV</Button>}
      </div>
      {failed && <Alert>{failed}</Alert>}
      {error && <Alert onRetry={reload}>{error}</Alert>}
      <div className="table-scroll" role="region" aria-label={label} tabIndex={0}>
        <table aria-busy={loading || undefined}>
          <caption className="sr-only">{label}</caption>
          <thead><tr>
            {columns.map((c) => {
              const key = typeof c.sort === "string" ? c.sort : c.key, on = sort?.key === key;
              return (
                <th key={c.key} scope="col" className={c.numeric ? "numeric" : undefined} aria-sort={on ? (sort!.dir === "asc" ? "ascending" : "descending") : undefined}>
                  {c.sort ? <button type="button" aria-label={`Sort by ${c.label.toLowerCase()}`} onClick={() => setSort({ key, dir: on && sort!.dir === "asc" ? "desc" : "asc" })}>{c.label}<span aria-hidden="true">{on ? (sort!.dir === "asc" ? "↑" : "↓") : "↕"}</span></button> : c.label}
                </th>
              );
            })}
            {actions && <th scope="col">Actions</th>}
          </tr></thead>
          <tbody>
            {!data && !error && Array.from({ length: 5 }, (_, i) => <tr key={i} className="loading" aria-hidden="true">{Array.from({ length: width }, (_, n) => <td key={n}><i /></td>)}</tr>)}
            {rows.map((row) => (
              <tr key={row.id}>
                {columns.map((c) => <td key={c.key} data-label={c.label} className={c.numeric ? "numeric" : undefined}>{c.render ? c.render(row) : row[c.key] === null || row[c.key] === undefined || row[c.key] === "" ? "—" : String(row[c.key])}</td>)}
                {actions && <td data-label="Actions"><div className="row-actions">{actions(row, reload)}</div></td>}
              </tr>
            ))}
            {data && !rows.length && <tr className="none"><td colSpan={width}><EmptyState icon={icon} title={filtered ? "Nothing matches these filters" : empty?.title ?? "Nothing here yet"}>{!filtered && empty?.hint}</EmptyState></td></tr>}
          </tbody>
        </table>
      </div>
      <div className="pager">
        <span aria-live="polite">{!data ? (error ? "" : "Loading…") : total ? `${(page - 1) * size + 1}–${Math.min(page * size, total)} of ${total.toLocaleString("en-IN")}` : "0 results"}</span>
        <label className="sr-only" htmlFor={id + "s"}>Rows per page</label>
        <select id={id + "s"} value={size} onChange={(e) => { setSize(Number(e.target.value)); setPosition({ criteria, page: 1 }); }}>{PAGE_SIZES.map((n) => <option key={n} value={n}>{n} per page</option>)}</select>
        <Button disabled={page <= 1} onClick={() => setPosition({ criteria, page: page - 1 })}>Previous</Button>
        <Button disabled={page >= pages} onClick={() => setPosition({ criteria, page: page + 1 })}>Next</Button>
      </div>
    </div>
  );
}
