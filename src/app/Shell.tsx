import { useEffect, useRef, useState, type ReactNode } from "react";
import { send, type Paged } from "../lib/api";
import { moment, roleName } from "../lib/format";
import { useRefreshOnReturn, useReloadOn, useResource } from "../lib/hooks";
import { Badge, Button, Dialog, EmptyState, Icon, IconButton, Remote } from "../ui";
import { useWorkspace, type Go, type Page } from "./workspace";
import { NotificationPreferences, useInstall } from "./Device";

export function useTheme() {
  const [dark, setDark] = useState(() => localStorage.getItem("neststay_theme") === "dark");
  useEffect(() => {
    document.documentElement.dataset.theme = dark ? "dark" : "light";
    localStorage.setItem("neststay_theme", dark ? "dark" : "light");
  }, [dark]);
  return [dark, () => setDark((d) => !d)] as const;
}

export default function Shell({ pages, page, open, name, email, role, onSignOut, tools, brand, children }: {
  brand?: { name: string; logo?: string };
  pages: Page[]; page: string; open: (page: string) => void; name: string; email: string; role: string; onSignOut: () => void; tools?: ReactNode; children: ReactNode;
}) {
  const [menu, setMenu] = useState(false);
  const install = useInstall();
  const [dark, toggle] = useTheme();
  const side = useRef<HTMLElement>(null);
  const groups = [...new Set(pages.map((p) => p.group))];
  useEffect(() => {
    if (!menu) return;
    side.current?.querySelector<HTMLElement>("button")?.focus();
    const key = (e: KeyboardEvent) => { if (e.key === "Escape") setMenu(false); };
    document.addEventListener("keydown", key);
    return () => document.removeEventListener("keydown", key);
  }, [menu]);
  return (
    <div className="app">
      <a className="skip" href="#content">Skip to content</a>
      {menu && <div className="scrim" onClick={() => setMenu(false)} />}
      <aside ref={side} className={"sidebar" + (menu ? " open" : "")}>
        <div className="brand">{brand?.logo ? <img src={brand.logo} alt="" /> : <span className="brand-mark" aria-hidden="true">{brand ? brand.name[0].toUpperCase() : "N"}</span>}{brand ? <span>{brand.name}</span> : <span>Nest<em>Stay</em></span>}<IconButton icon="close" label="Close menu" className="only-small" onClick={() => setMenu(false)} /></div>
        <nav aria-label="Main">
          {groups.map((group) => (
            <div key={group} role="group" aria-label={group}>
              <span className="nav-label" aria-hidden="true">{group}</span>
              {pages.filter((p) => p.group === group).map((p) => (
                <button type="button" key={p.name} aria-current={p.name === page ? "page" : undefined} onClick={() => { setMenu(false); open(p.name); }}><Icon name={p.icon} />{p.name}</button>
              ))}
            </div>
          ))}
          {install && <button type="button" onClick={() => { setMenu(false); install(); }}><Icon name="plus" />Install NestStay</button>}
        </nav>
      </aside>
      <div className="main">
        <header className="topbar">
          <IconButton icon="menu" label="Open menu" className="only-small" onClick={() => setMenu(true)} />
          <strong className="here">{page}</strong>
          <div className="topbar-tools">
            {tools}
            <IconButton icon={dark ? "sun" : "moon"} label="Toggle theme" onClick={toggle} />
            <Profile {...{ name, email, role, onSignOut }} onSecurity={() => open("Security")} />
          </div>
        </header>
        <main id="content" tabIndex={-1}>{children}</main>
      </div>
    </div>
  );
}

function Profile({ name, email, role, onSecurity, onSignOut }: { name: string; email: string; role: string; onSecurity: () => void; onSignOut: () => void }) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const close = (e: Event) => { if (e instanceof KeyboardEvent ? e.key === "Escape" : !root.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener("keydown", close);
    document.addEventListener("pointerdown", close);
    return () => { document.removeEventListener("keydown", close); document.removeEventListener("pointerdown", close); };
  }, [open]);
  return (
    <div className="profile" ref={root}>
      <button type="button" className="avatar" aria-label="Account menu" aria-expanded={open} onClick={() => setOpen(!open)}>{(name || email || "?")[0].toUpperCase()}</button>
      {open && <div className="menu"><strong>{name}</strong><small>{email}</small><small>{roleName(role)}</small><button type="button" onClick={() => { setOpen(false); onSecurity(); }}>Security settings</button><button type="button" onClick={onSignOut}>Sign out</button></div>}
    </div>
  );
}

export function PropertySelector({ value, onChange }: { value?: number; onChange: (id?: number) => void }) {
  const { properties } = useWorkspace();
  if (properties.length < 2) return null;
  return (
    <select className="property" aria-label="Property" value={value ?? ""} onChange={(e) => onChange(e.target.value ? Number(e.target.value) : undefined)}>
      <option value="">All properties</option>
      {properties.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
    </select>
  );
}

export type ActionAlert = { severity: "high" | "medium"; title: string; page: string; status: string | null };
export function Alerts({ alerts, go }: { alerts: ActionAlert[]; go: Go }) {
  if (!alerts.length) return <EmptyState icon="check" title="Nothing needs attention right now" />;
  return <ul className="alerts">{alerts.map((a) => <li key={a.title}><Badge tone={a.severity === "high" ? "danger" : "warn"}>{a.severity === "high" ? "Urgent" : "Review"}</Badge><span>{a.title}</span><Button aria-label={`Open ${a.title}`} onClick={() => go(a.page, { status: a.status })}>Open</Button></li>)}</ul>;
}

type Note = { id: number; title: string; body: string; page?: string; createdAt: string; readAt: string | null };
export function Notifications() {
  const { owner, go, revision } = useWorkspace();
  const [open, setOpen] = useState(false);
  const summary = useResource<{ alerts: ActionAlert[]; unread: number }>("notifications/summary");
  const { reload } = summary;
  usePushClick(setOpen, reload);
  useReloadOn(revision, reload);
  useRefreshOnReturn(reload);
  const count = (summary.data?.alerts.length ?? 0) + (summary.data?.unread ?? 0);
  return (
    <>
      <button type="button" className="icon-btn bell" aria-label={summary.data ? `Notifications, ${count > 9 ? "9+" : count} need attention` : "Notifications"} onClick={() => setOpen(true)}><Icon name="bell" />{count > 0 && <b aria-hidden="true">{count > 9 ? "9+" : count}</b>}</button>
      {open && (
        <Dialog title="Notifications" drawer onClose={() => setOpen(false)}>
          <h3>Needs attention</h3>
          <Remote resource={summary} rows={2}>{(s) => <Alerts alerts={s.alerts} go={(...to) => { setOpen(false); go(...to); }} />}</Remote>
          <Updates path={owner ? "notifications" : "notifications/mine"} heading={owner ? "Automation updates" : "For you"} onRead={reload} go={(page) => { setOpen(false); go(page); }} />
          <NotificationPreferences />
        </Dialog>
      )}
    </>
  );
}

function usePushClick(open: (value: boolean) => void, reload: () => void) {
  useEffect(() => {
    const listen = (event: MessageEvent) => { if (event.data === "neststay:updates") { reload(); open(true); } };
    navigator.serviceWorker?.addEventListener("message", listen);
    return () => navigator.serviceWorker?.removeEventListener("message", listen);
  }, [open, reload]);
}

// The same bell for people without the action center: staff of one department, and residents.
export function Bell({ go, revision }: { go: (page: string) => void; revision?: unknown }) {
  const [open, setOpen] = useState(false);
  const mine = useResource<{ unread: number }>("notifications/mine?page=1&pageSize=1");
  usePushClick(setOpen, mine.reload);
  useReloadOn(revision, mine.reload);
  useRefreshOnReturn(mine.reload);
  const count = mine.data?.unread ?? 0;
  return <><button type="button" className="icon-btn bell" aria-label={`Notifications, ${count > 9 ? "9+" : count} unread`} onClick={() => setOpen(true)}><Icon name="bell" />{count > 0 && <b aria-hidden="true">{count > 9 ? "9+" : count}</b>}</button>
    {open && <Dialog title="Notifications" drawer onClose={() => setOpen(false)}><Updates path="notifications/mine" heading="For you" onRead={mine.reload} go={(page) => { setOpen(false); go(page); }} /><NotificationPreferences /></Dialog>}</>;
}

function Updates({ path, heading, onRead, go }: { path: string; heading: string; onRead: () => void; go: (page: string) => void }) {
  const [size, setSize] = useState(10);
  const list = useResource<Paged<Note> & { unread: number }>(`${path}?page=1&pageSize=${size}`);
  return (
    <section>
      <div className="card-head"><h3>{heading}</h3>{!!list.data?.unread && <Button onClick={async () => { await send("POST", `${path}/read`); list.reload(); onRead(); }}>Mark all read</Button>}</div>
      <Remote resource={list} rows={2}>{(data) => data.items.length ? <>
        <ul className="notes">{data.items.map((n) => <li key={n.id} className={n.readAt ? "" : "unread"}><strong>{n.title}</strong><p>{n.body}</p><small>{moment(n.createdAt)}</small>{n.page && <Button variant="link" onClick={() => go(n.page!)} aria-label={`Open ${n.title}`}>Open</Button>}</li>)}</ul>
        {data.total > data.items.length && size < 100 && <Button onClick={() => setSize(size + 20)}>Show older</Button>}
      </> : <EmptyState icon="bell" title="No updates yet">{path === "notifications" && "Turn on an automation to receive summaries and reminders."}</EmptyState>}</Remote>
    </section>
  );
}
