import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { inr } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Badge, Button, CheckField, Confirm, Dialog, Form, Notice, PageHeader, SelectField, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";
import { BulkDialog, PropertyDialog, SetupWizard, siteUrl } from "./PropertySetup";

type PropertyRow = Row & { name: string; location: string; gender: string; status: string; rooms: number; beds: number; occupied: number; slug: string | null; isPublished: boolean };
type RoomRow = Row & { propertyId: number; property: string; number: string; floor: number; capacity: number; occupied: number; available: number; rent: number; isAc: boolean; status: string; name: string; deposit: number; condition: string; amenities: string };
type Task<T> = { kind: "add" | "edit" | "archive"; row?: T };

export default function PropertiesPage() {
  const { owner, entry, revision, changed, reloadProperties, go } = useWorkspace();
  const [task, setTask] = useState<Task<PropertyRow> | undefined>(entry.add && owner ? { kind: "add" } : undefined);
  const [setup, setSetup] = useState(owner ? entry.id : undefined);
  const [viewing, setViewing] = useState<PropertyRow>();
  const toast = useToast();
  const close = () => setTask(undefined);
  const done = (message: string) => { close(); toast(message); changed(); reloadProperties(); };
  const row = task?.row;
  return (
    <>
      <PageHeader title="Properties & branches" sub="Each property has its own rooms, staff and records.">
        {owner && <Button variant="primary" icon="plus" onClick={() => setTask({ kind: "add" })}>Add new</Button>}
      </PageHeader>
      {owner && <PublicLink />}
      <DataTable<PropertyRow> path="properties" label="Properties" icon="building" exportName="Properties" search="Search properties" revision={revision} filters={[{ key: "status", label: "Filter status", options: ["Archived"], all: "Active" }]}
        columns={[{ key: "name", label: "Property", sort: true }, { key: "location", label: "Location", sort: true }, { key: "gender", label: "Type", sort: true }, { key: "rooms", label: "Rooms", numeric: true }, { key: "beds", label: "Beds occupied", numeric: true, render: (r) => `${r.occupied} / ${r.beds}` }, { key: "isPublished", label: "Public page", render: (r) => r.isPublished && r.slug ? <a href={siteUrl(r.slug)} target="_blank" rel="noreferrer">Open<span className="sr-only"> {r.name}'s public page</span></a> : "Off" }, { key: "status", label: "Status", render: (r) => <Badge>{r.status}</Badge> }]}
        empty={{ title: "No properties yet", hint: owner && <Button onClick={() => setTask({ kind: "add" })}>Add your first property</Button> }}
        actions={(r) => r.status === "Active" && <><Button variant="link" onClick={() => setSetup(r.id)}>Set up</Button><Button variant="link" onClick={() => setViewing(r)}>Summary</Button><Button variant="link" onClick={() => setTask({ kind: "edit", row: r })}>Edit</Button><Button variant="link" onClick={() => setTask({ kind: "archive", row: r })}>Archive</Button></>} />
      {(task?.kind === "add" || task?.kind === "edit") && (
        <Dialog id="editor" title={row ? `Edit ${row.name}` : "Add property"} onClose={close}>
          <Form submit="Save" onCancel={close} onSubmit={async (v) => { await send(row ? "PATCH" : "POST", row ? `admin/properties/${row.id}` : "properties", v); done(row ? "Saved successfully" : "Saved successfully. Choose Set up to finish its details."); if (!row) go("Properties"); }}>
            <TextField label="Property name" name="name" maxLength={120} defaultValue={row?.name} wide />
            <TextField label="Location" name="location" maxLength={300} defaultValue={row?.location} wide />
            <SelectField label="Property type" name="gender" options={["Men", "Women", "Co-living", "Student"]} placeholder="Select…" defaultValue={row?.gender ?? ""} wide />
          </Form>
        </Dialog>
      )}
      {setup && <SetupWizard id={setup} start={setup === entry.id ? entry.status ?? undefined : undefined} close={() => setSetup(undefined)} />}
      {viewing && <PropertyDialog id={viewing.id} name={viewing.name} close={() => setViewing(undefined)} />}
      {task?.kind === "archive" && row && <Confirm id="editor" title={`Archive ${row.name}?`} submit="Confirm archive" onClose={close} onConfirm={async () => { await send("DELETE", `admin/properties/${row.id}`); done("Archived successfully"); }}>Archive its rooms first. Past records are kept.</Confirm>}
    </>
  );
}

function PublicLink() {
  const work = useResource<{ slug: string }>("workspace");
  const [copied, setCopied] = useState(false);
  if (!work.data) return null;
  const url = `${location.origin}${location.pathname}#/p/${work.data.slug}`;
  return (
    <div className="public-link">
      <div><strong>Public enquiry page</strong><a href={url} target="_blank" rel="noreferrer">{url}</a></div>
      <Button onClick={() => navigator.clipboard.writeText(url).then(() => setCopied(true)).catch(() => {})}>{copied ? "Copied" : "Copy link"}</Button>
    </div>
  );
}

export function RoomsPage() {
  const { owner, propertyId, properties, entry, revision, changed, go } = useWorkspace();
  const [task, setTask] = useState<Task<RoomRow> | undefined>(entry.add && owner ? { kind: "add" } : undefined);
  const [bulk, setBulk] = useState(false);
  const toast = useToast();
  const close = () => setTask(undefined);
  const done = (message: string) => { close(); toast(message); changed(); };
  const row = task?.row;
  return (
    <>
      <PageHeader title="Rooms & bed availability" sub="Available beds exclude occupied, reserved and blocked beds.">
        <Button icon="plan" onClick={() => go("Floor plan")}>Open floor plan</Button>
        {owner && <Button icon="grid" disabled={!properties.length} onClick={() => setBulk(true)}>Bulk changes</Button>}
        {owner && <Button variant="primary" icon="plus" disabled={!properties.length} onClick={() => setTask({ kind: "add" })}>Add new</Button>}
      </PageHeader>
      {!properties.length && <Notice>Add a property before adding rooms.</Notice>}
      <DataTable<RoomRow> path="rooms" label="Rooms" icon="door" exportName="Rooms" search="Search rooms" revision={revision} params={{ propertyId }}
        filters={[{ key: "available", label: "Filter availability", options: [{ value: "true", label: "With free beds" }], all: "Any availability" }, { key: "status", label: "Filter status", options: ["Archived"], all: "Active" }]}
        columns={[{ key: "property", label: "Property", sort: true }, { key: "number", label: "Room", sort: true }, { key: "floor", label: "Floor", sort: true, numeric: true }, { key: "capacity", label: "Beds", sort: true, numeric: true }, { key: "occupied", label: "Occupied", sort: true, numeric: true },
          { key: "available", label: "Available", sort: true, numeric: true }, { key: "rent", label: "Monthly rent", sort: true, numeric: true, render: (r) => inr(r.rent) }, { key: "isAc", label: "Cooling", render: (r) => (r.isAc ? "AC" : "Non-AC") }, { key: "condition", label: "Condition", render: (r) => r.condition === "Good" ? "Good" : <Badge tone="warn">{r.condition}</Badge> }, { key: "status", label: "Status", render: (r) => <Badge>{r.status}</Badge> }]}
        empty={{ title: "No rooms yet" }}
        actions={(r) => owner && r.status === "Active" && <><Button variant="link" onClick={() => setTask({ kind: "edit", row: r })}>Edit</Button><Button variant="link" onClick={() => setTask({ kind: "archive", row: r })}>Archive</Button></>} />
      {(task?.kind === "add" || task?.kind === "edit") && (
        <Dialog id="editor" title={row ? `Edit room ${row.number}` : "Add room"} onClose={close}>
          <Form submit="Save" onCancel={close} onSubmit={async (v) => {
            await send(row ? "PATCH" : "POST", row ? `admin/rooms/${row.id}` : "rooms", { propertyId: row?.propertyId ?? Number(v.propertyId), number: v.number, floor: Number(v.floor), capacity: Number(v.capacity), rent: Number(v.rent), isAc: v.isAc === "on", name: v.name, deposit: Number(v.deposit || 0), condition: v.condition, amenities: v.amenities });
            done("Saved successfully");
          }}>
            <SelectField label="Property" name="propertyId" disabled={!!row} placeholder="Select…" defaultValue={row?.propertyId ?? propertyId ?? ""} options={properties.map((p) => ({ value: p.id, label: p.name }))} wide />
            <TextField label="Room number" name="number" maxLength={40} defaultValue={row?.number} />
            <TextField label="Floor" name="floor" type="number" min={0} max={100} defaultValue={row?.floor} />
            <TextField label="Beds" name="capacity" type="number" min={1} max={10} defaultValue={row?.capacity} />
            <TextField label="Monthly rent" name="rent" type="number" min={0} step="0.01" defaultValue={row?.rent} />
            <TextField label="Deposit" name="deposit" type="number" min={0} step="0.01" defaultValue={row?.deposit || ""} optional />
            <TextField label="Room name" name="name" maxLength={80} defaultValue={row?.name} optional />
            <SelectField label="Condition" name="condition" options={["Good", "Needs attention", "Under repair"]} defaultValue={row?.condition ?? "Good"} />
            <TextField label="Amenities" name="amenities" maxLength={500} defaultValue={row?.amenities} placeholder="Wi-Fi, Desk" optional wide />
            <CheckField label="Air conditioning" name="isAc" defaultChecked={row?.isAc} />
          </Form>
        </Dialog>
      )}
      {bulk && <BulkDialog close={() => setBulk(false)} />}
      {task?.kind === "archive" && row && <Confirm id="editor" title={`Archive room ${row.number}?`} submit="Confirm archive" onClose={close} onConfirm={async () => { await send("DELETE", `admin/rooms/${row.id}`); done("Archived successfully"); }}>The room must be empty, with no reserved or blocked beds.</Confirm>}
    </>
  );
}
