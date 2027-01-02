import { Component, createContext, useCallback, useContext, useEffect, useId, useRef, useState, type ButtonHTMLAttributes, type FormEvent, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes, type TextareaHTMLAttributes } from "react";
import { ApiError } from "../lib/api";
import Icon, { type IconName } from "./Icon";

export { default as Icon, type IconName } from "./Icon";
const cx = (...names: (string | false | undefined)[]) => names.filter(Boolean).join(" ");

// ---- Buttons ----
type ButtonProps = ButtonHTMLAttributes<HTMLButtonElement> & { variant?: "primary" | "secondary" | "danger" | "link"; icon?: IconName; busy?: boolean };
export function Button({ variant = "secondary", icon, busy, children, className, type = "button", disabled, ...rest }: ButtonProps) {
  return (
    <button type={type} className={cx("btn", variant, className)} disabled={disabled || busy} aria-busy={busy || undefined} {...rest}>
      {icon && <Icon name={icon} size={16} />}{children}
    </button>
  );
}
export function IconButton({ icon, label, className, ...rest }: { icon: IconName; label: string } & ButtonHTMLAttributes<HTMLButtonElement>) {
  return <button type="button" className={cx("icon-btn", className)} aria-label={label} title={label} {...rest}><Icon name={icon} /></button>;
}

// ---- Fields. The label is always a real label, and hints are announced with the control. ----
type Base = { label: string; hint?: string; optional?: boolean; wide?: boolean };
function Shell({ id, label, hint, optional, wide, children }: Base & { id: string; children: ReactNode }) {
  return (
    <div className={cx("field", wide && "wide")}>
      <label htmlFor={id}>{label}{optional && <span className="optional"> (optional)</span>}</label>
      {children}
      {hint && <small id={id + "-hint"}>{hint}</small>}
    </div>
  );
}
const described = (id: string, hint?: string) => (hint ? { "aria-describedby": id + "-hint" } : {});

export function TextField({ label, hint, optional, wide, suggestions, ...rest }: Base & { suggestions?: string[] } & InputHTMLAttributes<HTMLInputElement>) {
  const id = useId();
  return (
    <Shell {...{ id, label, hint, optional, wide }}>
      <input id={id} required={!optional} list={suggestions ? id + "-list" : undefined} {...described(id, hint)} {...rest} />
      {suggestions && <datalist id={id + "-list"}>{suggestions.map((s) => <option key={s} value={s} />)}</datalist>}
    </Shell>
  );
}
export type Choice = string | { value: string | number; label: string };
export function SelectField({ label, hint, optional, wide, options, placeholder, ...rest }: Base & { options: Choice[]; placeholder?: string } & SelectHTMLAttributes<HTMLSelectElement>) {
  const id = useId();
  // The choices can arrive after the form opens. Without this, saving before then would clear what was chosen earlier.
  const saved = String(rest.value ?? rest.defaultValue ?? ""), missing = saved !== "" && !options.some((o) => String(typeof o === "string" ? o : o.value) === saved);
  return (
    <Shell {...{ id, label, hint, optional, wide }}>
      <select id={id} required={!optional} {...described(id, hint)} {...rest}>
        {missing && <option value={saved}>Current choice</option>}
        {placeholder != null && <option value="">{options.length ? placeholder : "None available"}</option>}
        {options.map((o) => typeof o === "string" ? <option key={o} value={o}>{o}</option> : <option key={o.value} value={o.value}>{o.label}</option>)}
      </select>
    </Shell>
  );
}
export function TextAreaField({ label, hint, optional, wide = true, ...rest }: Base & TextareaHTMLAttributes<HTMLTextAreaElement>) {
  const id = useId();
  return <Shell {...{ id, label, hint, optional, wide }}><textarea id={id} rows={3} required={!optional} {...described(id, hint)} {...rest} /></Shell>;
}
export function CheckField({ label, hint, ...rest }: { label: string; hint?: string } & InputHTMLAttributes<HTMLInputElement>) {
  const id = useId();
  return <div className="field check"><input id={id} type="checkbox" {...described(id, hint)} {...rest} /><label htmlFor={id}>{label}</label>{hint && <small id={id + "-hint"}>{hint}</small>}</div>;
}

// ---- Form. Handles busy, errors and a retry-safe key, so each screen only says what to save. ----
export type Values = Record<string, string>;
export function Form({ submit, onSubmit, onCancel, children, danger, plain, disabled, footer, className, cancel = "Cancel" }: {
  submit: string; onSubmit: (values: Values, form: FormData, key: string) => Promise<unknown>; onCancel?: () => void; children?: ReactNode; danger?: boolean; plain?: boolean; disabled?: boolean; footer?: ReactNode; className?: string; cancel?: string;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  // One key per opened form: pressing the button again after a lost response cannot record the action twice.
  const key = useRef(crypto.randomUUID());
  const live = useRef(true);
  useEffect(() => { live.current = true; return () => { live.current = false; }; }, []);
  async function run(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    const element = event.currentTarget, form = new FormData(element), values: Values = {};
    for (const [name, value] of form) if (typeof value === "string") values[name] = value.trim();
    setBusy(true);
    setError("");
    try {
      await onSubmit(values, form, key.current);
      key.current = crypto.randomUUID();
      if (live.current) element.reset();
    } catch (e) {
      if (live.current) setError((e as Error).message || "Could not save. Try again.");
    } finally {
      if (live.current) setBusy(false);
    }
  }
  return (
    <form className={cx("form", className)} onSubmit={run}>
      <fieldset disabled={busy}><div className="fields">{children}</div></fieldset>
      {error && <Alert>{error}</Alert>}
      <div className="tools">
        <Button type="submit" variant={danger ? "danger" : plain ? "secondary" : "primary"} busy={busy} disabled={disabled}>{busy ? "Please wait…" : submit}</Button>
        {onCancel && <Button onClick={onCancel} disabled={busy}>{cancel}</Button>}
        {footer}
      </div>
    </form>
  );
}

// ---- Surfaces ----
export function Card({ title, action, children, className, level = 2 }: { title?: string; action?: ReactNode; children?: ReactNode; className?: string; level?: 2 | 3 }) {
  const id = useId(), Heading = `h${level}` as "h2" | "h3";
  return (
    <section className={cx("card", className)} aria-labelledby={title ? id : undefined}>
      {(title || action) && <div className="card-head">{title && <Heading id={id}>{title}</Heading>}{action}</div>}
      {children}
    </section>
  );
}
export function PageHeader({ title, sub, children }: { title: string; sub?: ReactNode; children?: ReactNode }) {
  return <div className="page-header"><div><h1>{title}</h1>{sub && <p>{sub}</p>}</div>{children && <div className="actions">{children}</div>}</div>;
}
export function Stat({ label, value, note, tone }: { label: string; value: ReactNode; note?: string; tone?: "warn" }) {
  return <div className={cx("stat", tone)}><span>{label}</span><strong>{value}</strong>{note && <small>{note}</small>}</div>;
}
export const Stats = ({ children, label }: { children: ReactNode; label: string }) => <section className="stats" aria-label={label}>{children}</section>;
export function Details({ items }: { items: [string, ReactNode][] }) {
  return <dl className="details">{items.map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v === null || v === undefined || v === "" ? "—" : v}</dd></div>)}</dl>;
}
export function Tabs<T extends string>({ label, options, value, onChange }: { label: string; options: readonly T[]; value: T; onChange: (value: T) => void }) {
  return <div className="tabs" role="group" aria-label={label}>{options.map((o) => <button type="button" key={o} aria-pressed={o === value} onClick={() => onChange(o)}>{o}</button>)}</div>;
}

// ---- Status ----
const tones: Record<string, string> = {
  Active: "good", Paid: "good", Resolved: "good", Completed: "good", Verified: "good", Succeeded: "good", Sent: "good", Published: "good", Confirmed: "good", Approved: "good", Delivered: "good", Available: "good", Collected: "good", On: "good", Enabled: "good", "Checked in": "good", Ready: "good", Closed: "good", Washing: "warn", Accepted: "warn", Issued: "warn", "In use": "good", "Under repair": "warn", Emergency: "danger", "Awaiting approval": "warn",
  Unpaid: "danger", Overdue: "danger", Rejected: "danger", Failed: "danger", Reopened: "danger", Critical: "danger", High: "danger", Expired: "danger", Escalated: "danger", Disabled: "danger", Lost: "danger", Error: "danger",
  Partial: "warn", Pending: "warn", Open: "warn", Requested: "warn", New: "warn", Assigned: "warn", "In progress": "warn", Blocked: "warn", Queued: "warn", Running: "warn", Maintenance: "warn", Medium: "warn", Investigating: "warn", Contacted: "warn", "Visit scheduled": "warn", Reserved: "warn", Waitlisted: "warn", Submitted: "warn", "Under review": "warn", "Changes requested": "warn", Scheduled: "warn", "Under notice": "warn", Duplicate: "warn", Uploaded: "warn", "Bed allocated": "good",
};
export function Badge({ children, tone }: { children: string; tone?: "good" | "warn" | "danger" | "neutral" }) {
  return <span className={cx("badge", tone ?? tones[children] ?? "neutral")}>{children}</span>;
}
export const Alert = ({ children, onRetry }: { children: ReactNode; onRetry?: () => void }) =>
  <div className="alert" role="alert"><Icon name="alert" size={16} /><div>{children}</div>{onRetry && <Button onClick={onRetry}>Retry</Button>}</div>;
export const Notice = ({ children }: { children: ReactNode }) => <div className="notice" role="status"><Icon name="check" size={16} /><div>{children}</div></div>;
export function EmptyState({ title, children, icon = "grid" }: { title: string; children?: ReactNode; icon?: IconName }) {
  return <div className="empty"><Icon name={icon} size={26} /><strong>{title}</strong>{children && <div>{children}</div>}</div>;
}
export function Skeleton({ rows = 4, label = "Loading…" }: { rows?: number; label?: string }) {
  return <div className="skeleton" role="status"><span className="sr-only">{label}</span>{Array.from({ length: rows }, (_, i) => <i key={i} aria-hidden="true" />)}</div>;
}
// The three states every remote value has, in one place.
export function Remote<T>({ resource, rows, children }: { resource: { data?: T; error: string; loading: boolean; reload: () => void }; rows?: number; children: (data: T) => ReactNode }) {
  if (resource.error) return <Alert onRetry={resource.reload}>{resource.error}</Alert>;
  if (resource.data === undefined) return <Skeleton rows={rows} />;
  return <div className="stack" aria-busy={resource.loading || undefined}>{children(resource.data)}</div>;
}

// ---- Dialogs. The browser traps focus, closes on Escape and returns focus to the opener. ----
export function Dialog({ title, onClose, children, drawer, wide, id, closeLabel = "Close", eyebrow }: {
  title: string; onClose: () => void; children: ReactNode; drawer?: boolean; wide?: boolean; id?: string; closeLabel?: string; eyebrow?: string;
}) {
  const ref = useRef<HTMLDialogElement>(null), heading = useId();
  // A stray click or key must not throw away what someone typed. The close and cancel buttons still do.
  const typed = useRef(false);
  useEffect(() => {
    const element = ref.current!, opener = document.activeElement as HTMLElement | null;
    if (!element.open) element.showModal();
    return () => { element.close(); opener?.isConnected && opener.focus(); };
  }, []);
  return (
    <dialog ref={ref} id={id} className={cx(drawer ? "drawer" : "dialog", wide && "wide")} aria-labelledby={heading}
      onInput={(e) => { if ((e.target as Element).closest("form")) typed.current = true; }} onReset={() => { typed.current = false; }}
      onCancel={(e) => { if (e.target === ref.current) { e.preventDefault(); if (!typed.current || window.confirm("Close without saving what you typed?")) onClose(); } }} onMouseDown={(e) => { if (e.target === ref.current && !typed.current) onClose(); }}>
      <div className="dialog-body">
        <div className="dialog-head"><div>{eyebrow && <span className="eyebrow">{eyebrow}</span>}<h2 id={heading}>{title}</h2></div><IconButton icon="close" label={closeLabel} onClick={onClose} /></div>
        {children}
      </div>
    </dialog>
  );
}
export function Confirm({ title, children, submit, danger = true, onConfirm, onClose, id }: { title: string; children: ReactNode; submit: string; danger?: boolean; onConfirm: () => Promise<unknown>; onClose: () => void; id?: string }) {
  return <Dialog title={title} onClose={onClose} id={id}><p>{children}</p><Form submit={submit} danger={danger} onSubmit={onConfirm} onCancel={onClose} /></Dialog>;
}

// ---- A screen that could not be shown ----
export class Problem extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false };
  static getDerivedStateFromError() { return { failed: true }; }
  render() { return this.state.failed ? <Alert onRetry={() => location.reload()}>This page could not be opened. Check your connection and try again.</Alert> : this.props.children; }
}

// ---- Toasts, for outcomes that arrive after a dialog has closed ----
const ToastContext = createContext<(message: string) => void>(() => {});
export const useToast = () => useContext(ToastContext);
export function ToastProvider({ children }: { children: ReactNode }) {
  const [toast, setToast] = useState<{ id: number; message: string; failed?: boolean }>();
  const place = useRef<HTMLDivElement>(null);
  // A button outside a form has nowhere of its own to say that its request failed.
  useEffect(() => {
    const failed = (event: PromiseRejectionEvent) => { if (event.reason instanceof ApiError) { event.preventDefault(); setToast({ id: Date.now(), message: event.reason.message, failed: true }); } };
    window.addEventListener("unhandledrejection", failed);
    return () => window.removeEventListener("unhandledrejection", failed);
  }, []);
  const show = useCallback((message: string) => setToast({ id: Date.now(), message }), []);
  useEffect(() => {
    // As a popover it is shown above an open dialog.
    const element = place.current;
    if (element?.showPopover) { element.popover = "manual"; element.hidePopover(); if (toast) element.showPopover(); }
    if (!toast) return;
    const timer = setTimeout(() => setToast(undefined), 6000);
    return () => clearTimeout(timer);
  }, [toast]);
  return <ToastContext.Provider value={show}>{children}<div ref={place} className="toasts" role="status">{toast && <div className={cx("toast", toast.failed && "failed")} key={toast.id}><Icon name={toast.failed ? "alert" : "check"} size={16} />{toast.message}</div>}</div></ToastContext.Provider>;
}
