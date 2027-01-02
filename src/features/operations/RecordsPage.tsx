import { useEffect, useState, type ReactNode } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { day, inr, moment, title, today } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, Confirm, Details, Dialog, Form, PageHeader, SelectField, TextAreaField, TextField, useToast } from "../../ui";
import DataTable, { type Column } from "../../ui/DataTable";
import { useAssets, useChoices, useRooms } from "./common";
import { MODULES, type ModuleConfig } from "./modules";

export type RecordRow = {
  id: number; propertyId: number | null; property: string | null; residentId: number | null; resident: string | null; status: string; recordDate: string; createdAt: string; data: Record<string, string>;
  allowedStatuses: string[]; editable: boolean; archivable: boolean; hasEmbeddedAttachment: boolean;
};
export type Task = { kind: "add" | "edit" | "status" | "archive" | "details"; row?: RecordRow };

export function cell(config: ModuleConfig, key: string, value?: string): ReactNode {
  if (!value) return "—";
  if (config.money?.includes(key)) return inr(value);
  if (key === "date") return day(value);
  if (key === "priority" || key === "severity") return <Badge tone={value === "High" || value === "Emergency" || value === "Critical" ? "danger" : value === "Medium" ? "warn" : "neutral"}>{value}</Badge>;
  return value;
}

export default function RecordsPage({ page, details, statuses, header, body, extra }: {
  page: string; details?: (row: RecordRow, close: () => void) => ReactNode; statuses?: string[]; header?: ReactNode; body?: (open: (task: Task) => void) => ReactNode; extra?: ReactNode;
}) {
  const config = MODULES[page];
  const { propertyId, entry, revision, changed } = useWorkspace();
  const catalog = useResource<Record<string, { statuses: string[] }>>("catalog");
  const [task, setTask] = useState<Task | undefined>(entry.add && config.create !== false ? { kind: "add" } : undefined);
  const toast = useToast();
  const access = useWritable(config.module);
  const shown = (status: string) => config.names?.[status] ?? status;
  const close = () => setTask(undefined);
  const done = (message: string) => { close(); toast(message); changed(); };

  const columns: Column<RecordRow>[] = [
    ...(config.resident || page === "Transfers" ? [{ key: "resident", label: "Resident" } as Column<RecordRow>] : []),
    ...config.columns.map((key): Column<RecordRow> => ({
      // Some records have their own "resident" or "property" text beside the linked one.
      key: key === "resident" || key === "property" ? "stated-" + key : key, label: config.fields.find((f) => f.key === key)?.label ?? title(key), numeric: config.money?.includes(key) || ["previous", "current", "units", "quantity"].includes(key),
      sort: key === "date" ? "recordDate" : undefined, render: (r) => cell(config, key, r.data[key]),
    })),
    { key: "property", label: "Property", sort: true },
    ...(page === "Maintenance" ? [{ key: "createdAt", label: "Raised", sort: true, render: (r: RecordRow) => day(r.createdAt) }] : []),
    { key: "status", label: "Status", sort: true, render: (r) => <Badge tone={config.names?.[r.status] ? "warn" : undefined}>{shown(r.status)}</Badge> },
  ];
  const [rows, setRows] = useState<RecordRow[]>([]);
  // The list may refresh just after a dialog opens. Show what is current, not what was clicked.
  const row = rows.find((r) => r.id === task?.row?.id) ?? task?.row;
  return (
    <>
      <PageHeader title={config.title} sub={config.sub}>
        {header}
        {access && config.create !== false && <Button variant="primary" icon="plus" onClick={() => setTask({ kind: "add" })}>Add new</Button>}
      </PageHeader>
      {body ? body(setTask) : (
        <DataTable<RecordRow> path={`records/${config.module}`} label={config.title} columns={columns} params={{ propertyId }} revision={revision} onRows={setRows} dates icon={config.icon} exportName={page} search={`Search ${page.toLowerCase()}`}
          initial={entry.status ? { status: entry.status } : {}} filters={[{ key: "status", label: "Filter status", options: [...(statuses ?? []), ...(catalog.data?.[config.module]?.statuses ?? []), "Archived"].map((s) => ({ value: s, label: shown(s) })), all: "All current" }]}
          empty={{ title: `No ${page.toLowerCase()} recorded yet` }}
          actions={(r) => <>
            <Button variant="link" onClick={() => setTask({ kind: "details", row: r })}>Details</Button>
            {r.editable && page !== "Transfers" && <Button variant="link" onClick={() => setTask({ kind: "edit", row: r })}>Edit</Button>}
            {r.allowedStatuses.length > 0 && <Button variant="link" onClick={() => setTask({ kind: "status", row: r })}>Status</Button>}
            {r.archivable && page !== "Transfers" && <Button variant="link" onClick={() => setTask({ kind: "archive", row: r })}>Archive</Button>}
          </>} />
      )}
      {extra}
      {(task?.kind === "add" || task?.kind === "edit") && <RecordEditor config={config} row={row} close={close} done={done} />}
      {task?.kind === "status" && row && <StatusEditor config={config} row={row} close={close} done={done} />}
      {task?.kind === "archive" && row && <Confirm id="editor" title={`Archive ${name(config, row)}?`} submit="Confirm archive" onClose={close} onConfirm={async () => { await send("DELETE", `admin/records/${config.module}/${row.id}`); done("Archived successfully"); }}>It will leave the current list. You can still find it with the Archived filter.</Confirm>}
      {task?.kind === "details" && row && (details?.(row, close) ?? (
        <Dialog id="editor" title={name(config, row)} eyebrow={page} onClose={close}>
          <Details items={[["Status", <Badge key="s">{row.status}</Badge>], ["Property", row.property], ["Resident", row.resident], ...Object.entries(row.data).map(([k, v]): [string, ReactNode] => [config.fields.find((f) => f.key === k)?.label ?? title(k), cell(config, k, v)]), ["Recorded", moment(row.createdAt)]]} />
        </Dialog>
      ))}
    </>
  );
}

// Where a problem is, so that it reaches the right person and the history of the right thing.
function Place({ row, propertyId }: { row?: RecordRow; propertyId: number }) {
  const { user } = useWorkspace();
  const choices = useChoices();
  const places = ["Owner", "Manager", "Warden", "MaintenanceStaff"].includes(user.role);
  const rooms = useRooms(propertyId, places), assets = useAssets(propertyId, places);
  const [category, setCategory] = useState(row?.data.category ?? "");
  const [room, setRoom] = useState(row?.data.roomId ?? "");
  const known = Object.keys(choices?.complaints ?? {}), kinds = choices?.complaints[category] ?? [], near = assets.filter((a) => !room || a.roomId === null || String(a.roomId) === room);
  return <>
    <SelectField label="Category" name="category" optional placeholder="Not set" value={category} onChange={(e) => setCategory(e.target.value)} options={category && !known.includes(category) ? [category, ...known] : known} />
    {kinds.length > 0 && <SelectField key={category + kinds.length} label="Kind of problem" name="subcategory" optional placeholder="Not set" defaultValue={row?.data.subcategory ?? ""} options={kinds} />}
    {rooms.length > 0 && <SelectField label="Room" name="roomId" optional placeholder="The resident's room, or none" value={room} onChange={(e) => setRoom(e.target.value)} options={rooms.map((r) => ({ value: r.id, label: r.number }))} />}
    {/* Someone who cannot choose an asset must not remove the one that was chosen. */}
    {!near.length && !!row?.data.assetId && row.propertyId === propertyId && <input type="hidden" name="assetId" value={row.data.assetId} />}
    {near.length > 0 && <SelectField key={"a" + near.length} label="Asset" name="assetId" optional placeholder="Not about an asset" defaultValue={row?.data.assetId ?? ""} options={near.map((a) => ({ value: a.id, label: `${a.code} ${a.name}` }))} />}
  </>;
}

export const name = (config: ModuleConfig, row: RecordRow) => row.data[config.subject] || `#${row.id}`;

// Staff can read notices without being able to publish them. The server decides which modules are writable.
export function useWritable(module: string) {
  const { management } = useWorkspace();
  const work = useResource<{ modules: { name: string; writable: boolean }[] }>(management ? null : "staff-work");
  return management || !!work.data?.modules.find((m) => m.name === module)?.writable;
}

function RecordEditor({ config, row, close, done }: { config: ModuleConfig; row?: RecordRow; close: () => void; done: (message: string) => void }) {
  const { owner, management, properties, propertyId } = useWorkspace();
  const people = useResource<{ id: number; name: string; property: string; propertyId: number; room: string; bed: number }[]>(config.resident && management ? "residents/lookup" : null);
  const [resident, setResident] = useState(String(row?.residentId ?? ""));
  const [meter, setMeter] = useState({ previous: row?.data.previous ?? "", current: row?.data.current ?? "", rate: row?.data.rate ?? "" });
  const only = properties.length === 1 ? properties[0].id : undefined;
  const units = Number(meter.current) - Number(meter.previous);
  const needsResident = config.resident === "required";
  const [place, setPlace] = useState(String(row?.propertyId ?? propertyId ?? (owner ? "" : only) ?? ""));
  const where = Number(resident ? people.data?.find((p) => String(p.id) === resident)?.propertyId ?? row?.propertyId ?? 0 : place || 0);
  return (
    <Dialog id="editor" title={row ? `Edit ${name(config, row)}` : `New ${config.module === "vacating" ? "move-out notice" : "entry"}`} eyebrow={config.title} onClose={close}>
      <Form submit="Save" onCancel={close} onSubmit={async (v) => {
        const { propertyId: property, residentId, ...all } = v;
        // Staff do not see who a record belongs to, so that stays as it was.
        const chosen = config.resident && !management ? row?.residentId : residentId ? Number(residentId) : null;
        const data = config.module === "complaints" || config.module === "menu" ? Object.fromEntries(Object.entries(all).filter(([, x]) => x !== "")) : all;
        await send(row ? "PUT" : "POST", `records/${config.module}${row ? "/" + row.id : ""}`, { data, residentId: chosen ?? null, propertyId: chosen ? null : property ? Number(property) : null });
        done("Saved successfully");
      }}>
        {config.resident && management && <SelectField label="Resident" name="residentId" optional={!needsResident} placeholder={needsResident ? "Select…" : "Not linked to a resident"} value={resident} onChange={(e) => setResident(e.target.value)}
          options={(people.data ?? []).map((p) => ({ value: p.id, label: `${p.name} · ${p.property} / ${p.room} / ${p.bed}` }))} hint={people.error || undefined} />}
        {/* A linked resident already decides the property. */}
        {!needsResident && !resident && <SelectField label="Property" name="propertyId" optional={owner} placeholder={owner ? "All properties" : "Select…"} value={place} onChange={(e) => setPlace(e.target.value)} options={properties.map((p) => ({ value: p.id, label: p.name }))} />}
        {config.fields.map((f) => {
          const common = { label: f.label, name: f.key, optional: f.optional, hint: f.hint, defaultValue: row?.data[f.key] ?? (f.type === "date" && !f.optional ? today() : "") };
          if (f.options) return <SelectField key={f.key} {...common} placeholder={f.optional ? "Not set" : "Select…"} options={f.options} />;
          if (f.type === "textarea") return <TextAreaField key={f.key} {...common} maxLength={500} />;
          const watch = config.module === "electricity" && f.key in meter ? { onChange: (e: React.ChangeEvent<HTMLInputElement>) => setMeter((m) => ({ ...m, [f.key]: e.target.value })) } : {};
          return <TextField key={f.key} {...common} type={f.type ?? "text"} min={f.min} step={f.step} maxLength={500} {...watch} />;
        })}
        {config.module === "complaints" && <Place key={where} row={row} propertyId={where} />}
        {config.module === "electricity" && <p className="total wide" aria-live="polite">{meter.current && units < 0 ? "The current reading is below the previous one." : <>{units > 0 ? units.toLocaleString("en-IN", { maximumFractionDigits: 2 }) : 0} units · <strong>{inr(Math.max(0, units) * Number(meter.rate))}</strong></>}</p>}
      </Form>
    </Dialog>
  );
}

export function StatusEditor({ config, row, close, done }: { config: ModuleConfig; row: RecordRow; close: () => void; done: (message: string) => void }) {
  const [next, setNext] = useState(row.allowedStatuses.length === 1 ? row.allowedStatuses[0] : "");
  useEffect(() => { if (next && !row.allowedStatuses.includes(next)) setNext(""); }, [next, row.allowedStatuses]);
  return (
    <Dialog id="editor" title={`Update ${name(config, row)}`} eyebrow={config.title} onClose={close}>
      <p>Currently <Badge>{config.names?.[row.status] ?? row.status}</Badge></p>
      <Form submit="Save" onCancel={close} onSubmit={async (v) => { await send("PATCH", `records/${config.module}/${row.id}`, { status: v.status, note: v.note || undefined }); done(config.module === "transfers" && v.status === "Approved" ? "Approved. The resident has been moved." : "Status updated"); }}>
        <SelectField label="Status" name="status" placeholder="Select…" options={row.allowedStatuses.map((s) => ({ value: s, label: config.names?.[s] ?? s }))} value={next} onChange={(e) => setNext(e.target.value)} />
        {config.module === "complaints" && <TextAreaField label={next === "Resolved" ? "What was done" : "Note"} name="note" optional maxLength={500} />}
      </Form>
    </Dialog>
  );
}
