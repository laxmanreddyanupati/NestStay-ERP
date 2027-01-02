import { useState, type ReactNode } from "react";
import { useWorkspace } from "../../app/workspace";
import { fetchBlob, query, type Paged } from "../../lib/api";
import { moment } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { METHODS } from "../finance/common";
import { Button, CheckField, EmptyState, SelectField, TextField, useToast } from "../../ui";

type RoomOption = { id: number; property: string; number: string; rent: number };

export type HeldBed = RoomOption & { bed: number };

// Rooms with a free bed, then that room's free beds. Rent starts at the room's rate and can be changed.
// A bed already held for this person is offered first: it is free for them and nobody else.
export function BedPicker({ rent: showRent = true, property, held, onPick }: { rent?: boolean; property?: number; held?: HeldBed | null; onPick?: (room: number, bed: number) => void }) {
  const { propertyId } = useWorkspace();
  const [room, setRoom] = useState<RoomOption | undefined>(held ?? undefined);
  const [rent, setRent] = useState(String(held?.rent ?? ""));
  const rooms = useResource<Paged<RoomOption>>("rooms" + query({ available: true, page: 1, pageSize: 100, sort: "number", propertyId: property ?? propertyId }));
  const beds = useResource<number[]>(room ? `rooms/${room.id}/free-beds` : null);
  const choices = [...(held && !rooms.data?.items.some((r) => r.id === held.id) ? [held] : []), ...(rooms.data?.items ?? [])], own = held && held.id === room?.id ? held.bed : undefined;
  return <>
    <SelectField label="Room" name="roomId" placeholder={rooms.loading ? "Loading…" : "Select…"} value={room?.id ?? ""} options={choices.map((r) => ({ value: r.id, label: `${r.property} · ${r.number}` }))}
      hint={rooms.error || (rooms.data && rooms.data.total > 100 ? "Showing 100 rooms. Choose a property at the top to see others." : undefined)}
      onChange={(e) => { const next = choices.find((r) => r.id === Number(e.target.value)); setRoom(next); setRent(String(next?.rent ?? "")); onPick?.(next?.id ?? 0, 0); }} />
    <SelectField key={room?.id} label="Bed" name="bed" placeholder={room ? "Select…" : "Choose a room first"} disabled={!room} defaultValue={own ?? ""} options={[...(own ? [{ value: own, label: `${own} (held for them)` }] : []), ...(beds.data ?? []).filter((b) => b !== own).map((b) => ({ value: b, label: String(b) }))]} hint={beds.error || undefined} onChange={(e) => room && onPick?.(room.id, Number(e.target.value))} />
    {showRent && <TextField label="Monthly rent" name="rent" type="number" min={0} step="0.01" value={rent} onChange={(e) => setRent(e.target.value)} />}
  </>;
}

// How the deposit came in, so that the cashbook counts it in the right place.
export const DepositMethod = () => <SelectField label="Deposit paid by" name="depositMethod" placeholder="Not recorded" defaultValue="" options={METHODS} optional />;

// Offers resident login wherever someone is admitted. Email is never required: a mobile number is enough.
export function PortalFields({ on, onChange }: { on: boolean; onChange: (on: boolean) => void }) {
  const otp = useResource<{ enabled: boolean }>(on ? "auth/otp/status" : null);
  return <>
    <CheckField label="Enable resident login" name="portalEnabled" checked={on} onChange={(e) => onChange(e.target.checked)} hint="They sign in with their mobile number, or with an email and password." />
    {on && <SelectField label="They sign in with" name="portalMethod" defaultValue="" options={[{ value: "", label: "Email if added, otherwise mobile" }, { value: "Mobile", label: "Mobile number and a code" }, { value: "Email", label: "Email and password" }]} optional
      hint={otp.data && !otp.data.enabled ? "Mobile sign-in is not set up yet, so an email address is needed." : "Mobile: no password, we text a code each time. Email: sends a temporary password."} />}
  </>;
}
export type Admitted = { emailSent: boolean; loginError?: string | null; portalMethod?: string | null };
export const loginNews = (r: Admitted) => r.loginError ? r.loginError : r.portalMethod === "Mobile" ? "They can now sign in with their mobile number." : r.emailSent ? "Resident login details emailed successfully" : "";

export type Event = { id: number; kind?: string; status?: string; fromStatus?: string; toStatus?: string; note: string; createdAt: string; author: string };
export function Timeline({ events }: { events: Event[] }) {
  if (!events.length) return <EmptyState icon="book" title="No history yet" />;
  return <ol className="timeline">{events.map((e) => <li key={e.id}><strong>{e.status ?? (e.toStatus && e.kind === "Stage" ? e.toStatus : e.kind)}</strong>{e.note && <span className="prose">{e.note}</span>}<small>{e.author} · {moment(e.createdAt)}</small></li>)}</ol>;
}

export function CopyLink({ url, label = "Copy link" }: { url: string; label?: string }) {
  const toast = useToast();
  return <Button onClick={() => navigator.clipboard.writeText(url).then(() => toast("Link copied")).catch(() => toast("Select the link and copy it"))}>{label}</Button>;
}

// Private files need the person's token, so they are fetched and then opened.
export async function preview(path: string) {
  const url = URL.createObjectURL(await fetchBlob(path));
  window.open(url, "_blank", "noopener,noreferrer");
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}

// A date and time typed as India time, whatever the device is set to.
export const indiaInstant = (value: string) => new Date(value + ":00+05:30").toISOString();
export const indiaNow = (addMinutes = 0) => new Date(Date.now() + (330 + addMinutes) * 60_000).toISOString().slice(0, 16);

export const Facts = ({ children }: { children: ReactNode }) => <p className="quiet">{children}</p>;
export const sharingName = (beds: number) => (beds === 1 ? "Single" : beds === 2 ? "Double" : beds === 3 ? "Triple" : `${beds} sharing`);
