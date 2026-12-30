import React, { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import "@fontsource-variable/dm-sans";
import "@fontsource-variable/fraunces";
import "./styles.css";
import FloorPlan, { OccupancyCharts } from "./FloorPlan";
import StaffAccess from "./StaffAccess";
import StaffPasswordGate from "./StaffPasswordGate";
import StaffWorkspace from "./StaffWorkspace";
import {
  request,
  login,
  clearSession,
  changePassword,
  type DashboardData,
} from "./api";

type IconName =
  | "plan"
  | "grid"
  | "users"
  | "building"
  | "payments"
  | "wrench"
  | "calendar"
  | "chart"
  | "settings"
  | "help"
  | "search"
  | "bell"
  | "sun"
  | "moon"
  | "chevron"
  | "plus"
  | "arrow"
  | "dots"
  | "check"
  | "alert";
const Icon = ({ name, size = 18 }: { name: IconName; size?: number }) => {
  const paths: Record<IconName, string> = {
    plan: "M3 3h18v18H3zM3 12h7m4 0h7M10 3v6m4 6v6",
    grid: "M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z",
    users:
      "M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8M22 21v-2a4 4 0 0 0-3-3.87M16 3.13a4 4 0 0 1 0 7.75",
    building:
      "M3 21h18M5 21V5l7-3 7 3v16M9 9h2m-2 4h2m-2 4h2m4-8h2m-2 4h2m-2 4h2",
    payments: "M3 6h18v12H3zM3 10h18M7 15h2",
    wrench:
      "M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4L15 12l-3-3 2.7-2.7z",
    calendar: "M4 5h16v16H4zM8 3v4m8-4v4M4 10h16",
    chart: "M4 19V5m0 14h17M8 16v-4m4 4V8m4 8v-6m4 6V4",
    settings:
      "M12 15.5a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM19.4 15a1.7 1.7 0 0 0 .34 1.88l.06.06-1.5 1.5-.06-.06a1.7 1.7 0 0 0-1.88-.34 1.7 1.7 0 0 0-1.03 1.56V20h-2v-.4a1.7 1.7 0 0 0-1.03-1.56 1.7 1.7 0 0 0-1.88.34l-.06.06-1.5-1.5.06-.06A1.7 1.7 0 0 0 8.6 15a1.7 1.7 0 0 0-1.56-1.03H6v-2h1.04A1.7 1.7 0 0 0 8.6 11a1.7 1.7 0 0 0-.34-1.88L8.2 9.06l1.5-1.5.06.06a1.7 1.7 0 0 0 1.88.34A1.7 1.7 0 0 0 12.67 6.4V6h2v.4a1.7 1.7 0 0 0 1.03 1.56 1.7 1.7 0 0 0 1.88-.34l.06-.06 1.5 1.5-.06.06A1.7 1.7 0 0 0 18.74 11a1.7 1.7 0 0 0 1.56 1.03h.7v2h-.7A1.7 1.7 0 0 0 19.4 15z",
    help: "M9.1 9a3 3 0 1 1 5.8 1c0 2-3 2-3 4M12 18h.01M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20",
    search: "M21 21l-4.35-4.35M10.5 18a7.5 7.5 0 1 1 0-15 7.5 7.5 0 0 1 0 15z",
    bell: "M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9M10 21h4",
    sun: "M12 3v2m0 14v2M3 12h2m14 0h2M5.64 5.64l1.41 1.41m9.9 9.9 1.41 1.41M18.36 5.64l-1.41 1.41m-9.9 9.9-1.41 1.41M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0",
    moon: "M21 12.8A8.5 8.5 0 1 1 11.2 3 6.5 6.5 0 0 0 21 12.8z",
    chevron: "m6 9 6 6 6-6",
    plus: "M12 5v14M5 12h14",
    arrow: "M5 12h14m-6-6 6 6-6 6",
    dots: "M5 12h.01M12 12h.01M19 12h.01",
    check: "M20 6 9 17l-5-5",
    alert:
      "M12 9v4m0 4h.01M10.3 3.8 2.1 18a2 2 0 0 0 1.7 3h16.4a2 2 0 0 0 1.7-3L13.7 3.8a2 2 0 0 0-3.4 0z",
  };
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.8"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      <path d={paths[name]} />
    </svg>
  );
};
const resetParams = new URLSearchParams(location.hash.slice(1));
if (resetParams.has("reset")) {
  clearSession();
  history.replaceState(null, "", location.pathname + location.search);
}
type LoginMode = "login" | "signup" | "forgot" | "reset" | "activate";
function Login({ onSuccess }: { onSuccess: (role: string) => void }) {
  const [mode, setMode] = useState<LoginMode>(resetParams.has("reset") ? "reset" : "login");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const titles = {
    login: "Welcome to NestStay", signup: "Create your workspace",
    forgot: "Forgot password?", reset: "Choose a new password", activate: "Activate resident access",
  };
  const actions = {
    login: "Sign in", signup: "Sign up", forgot: "Send reset link",
    reset: "Reset password", activate: "Continue",
  };
  const [kind, setKind] = useState<"Owner" | "Resident">("Owner");
  const [email, setEmail] = useState(
    import.meta.env.DEV ? "owner@neststay.local" : "",
  );
  const [password, setPassword] = useState(
    import.meta.env.DEV ? "NestStay@123" : "",
  );
  const [error, setError] = useState("");
  function switchMode(next: LoginMode, message = "") {
    setMode(next);
    setPassword("");
    setError("");
    setNotice(message);
    resetParams.delete("reset");
  }
  function selectLogin(next: "Owner" | "Resident") {
    setKind(next);
    setNotice("");
    setError("");
    setEmail(import.meta.env.DEV ? (next === "Resident" ? "resident@neststay.local" : "owner@neststay.local") : "");
    setPassword(import.meta.env.DEV ? (next === "Resident" ? "Resident@123" : "NestStay@123") : "");
  }
  return (
    <div className="login-screen">
      <div className="login-card">
        <span className="brand-mark">N</span>
        <h1>{titles[mode]}</h1>
        {mode === "forgot" && <p>Enter your account email to request a password reset link.</p>}
        {mode === "activate" && <p>Use the email and temporary password from your PG owner. You’ll choose your own password next.</p>}
        {mode === "login" && <><p>
          {kind === "Resident"
            ? "Sign in to your personal resident portal."
            : "Sign in to your Hyderabad property workspace."}
        </p>
        <div className="tools" role="group" aria-label="Login type" inert={busy}>
          <button
            type="button"
            className={kind === "Owner" ? "primary" : ""}
            onClick={() => selectLogin("Owner")}
          >
            PG Owner / Staff Login
          </button>
          <button
            type="button"
            className={kind === "Resident" ? "primary" : ""}
            onClick={() => selectLogin("Resident")}
          >
            Resident Login
          </button>
        </div></>}
        {notice && <p role="status">{notice}</p>}
        <form
          key={mode}
          onSubmit={async (e) => {
            e.preventDefault();
            if (busy) return;
            const fields = new FormData(e.currentTarget);
            setBusy(true);
            setError("");
            setNotice("");
            try {
              if (mode === "forgot") {
                await request("auth/forgot-password", "POST", { email: email.trim() });
                setNotice("If an account matches, check your inbox and spam folder for a link valid for 30 minutes.");
                return;
              }
              if (mode === "signup" || mode === "reset") {
                if (fields.get("confirm") !== password) throw new Error("Passwords must match.");
                if (mode === "signup") {
                  await request("auth/signup", "POST", {
                    name: fields.get("name"), workspace: fields.get("workspace"), email: email.trim(), password,
                  });
                  switchMode("login", "Workspace created. Sign in with your new password.");
                } else {
                  const account = await request<{ email: string; role: string }>("auth/reset-password", "POST", {
                    id: Number(resetParams.get("id")), token: resetParams.get("reset"), password,
                  });
                  setKind(account.role === "Resident" ? "Resident" : "Owner");
                  setEmail(account.email);
                  switchMode("login", "Password updated. Sign in with your new password.");
                }
                return;
              }
              const result = await login(email.trim(), password);
              if ((kind === "Resident") !== (result.user.role === "Resident")) {
                clearSession();
                throw new Error("Choose the matching login option.");
              }
              onSuccess(result.user.role);
            } catch (error) {
              setError(error instanceof TypeError ? "Cannot reach the NestStay API." : error instanceof Error ? error.message : "Sign-in failed.");
            } finally {
              setBusy(false);
            }
          }}
        >
          {mode === "signup" && <>
            <label>Full name<input name="name" autoComplete="name" maxLength={100} required /></label>
            <label>PG or business name<input name="workspace" autoComplete="organization" maxLength={100} required /></label>
          </>}
          {mode !== "reset" && <label>
            Email
            <input
              type="email"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              required
            />
          </label>}
          {mode !== "forgot" && <label>
            {mode === "activate" ? "Temporary password" : mode === "reset" ? "New password" : "Password"}
            <input
              type="password"
              autoComplete={mode === "signup" || mode === "reset" ? "new-password" : "current-password"}
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              required
            />
          </label>}
          {(mode === "signup" || mode === "reset") && <>
            <small>Use at least 12 characters with uppercase, lowercase, a number and a symbol.</small>
            <label>Confirm password<input type="password" name="confirm" autoComplete="new-password" required /></label>
          </>}
          {error && <div role="alert" className="form-error">{error}</div>}
          <button disabled={busy} className="primary login-button">
            {busy ? "Please wait…" : actions[mode]} <Icon name="arrow" size={15} />
          </button>
        </form>
        <div className="account-links">
          {mode === "login" ? <>
            <button disabled={busy} onClick={() => switchMode(kind === "Owner" ? "signup" : "activate")}>
              {kind === "Owner" ? "Sign up as PG owner" : "Resident sign up"}
            </button>
            <button disabled={busy} onClick={() => switchMode("forgot")}>Forgot password?</button>
          </> : <button disabled={busy} onClick={() => switchMode("login")}>Back to sign in</button>}
        </div>
        {import.meta.env.DEV && (
          <small>Demo: {kind === "Resident" ? "resident@neststay.local / Resident@123" : "owner@neststay.local / NestStay@123"}</small>
        )}
      </div>
    </div>
  );
}
function Kpi({
  label,
  value,
  trend,
  note,
  icon,
  tone,
}: {
  label: string;
  value: string;
  trend: string;
  note: string;
  icon: IconName;
  tone: string;
}) {
  return (
    <div className="kpi">
      <div className={`kpi-icon ${tone}`}>
        <Icon name={icon} size={19} />
      </div>
      <div className="kpi-label">{label}</div>
      <strong className="kpi-value">{value}</strong>
      <div className="kpi-trend">
        {trend ? trend + "\u00a0" : ""}
        {note}
      </div>
    </div>
  );
}

import { moduleSpecs as specs, type Field } from "./specs";
type Row = Record<string, string | number | boolean | null> & { id: number };
type Catalog = Record<string, { fields: string[]; statuses: string[] }>;
const field = (
  key: string,
  label: string,
  type = "text",
  options?: string[],
): Field => ({ key, label, type, options });
const amount = field("amount", "Amount (₹)", "number"),
  rent = field("rent", "Monthly rent", "number");
const contacts = [
  ...specs.Residents.fields.slice(0, 3),
  field("organization", "Organization"),
  field("emergencyContact", "Emergency contact"),
];
const assignment = specs.Residents.fields.slice(3, 5).concat(rent);
specs.Residents.fields = [
  ...contacts,
  ...assignment,
  ...specs.Residents.fields.slice(5),
];
specs.Rooms.fields.push(field("isAc", "Air conditioning", "checkbox"));
specs.Electricity.columns.splice(4, 0, "units", "amount");
specs.Rooms.columns.push("isAc");
specs.Residents.columns = [
  "name",
  "phone",
  "property",
  "room",
  "bed",
  "rent",
  "deposit",
  "status",
];
specs.Payments.columns.splice(2, 0, "dueDate");
function register(
  title: string,
  endpoint: string,
  columns: string[],
  fields: Field[] = [],
) {
  specs[title] = { title, endpoint, columns, fields, subtitle: "" };
}
register(
  "Notices",
  "records/notices",
  ["subject", "details", "status"],
  [field("subject", "Subject"), field("details", "Details", "textarea")],
);
register("Receipts", "payments", [
  "id",
  "resident",
  "invoiceId",
  "amount",
  "method",
  "paidOn",
  "reference",
]);
register("Transfers", "records/transfers", [
  "resident",
  "roomId",
  "bed",
  "reason",
  "status",
]);
register("Ledger", "ledger", ["createdAt", "resident", "kind", "amount"]);
register("Audit", "admin/audit", [
  "createdAt",
  "user",
  "action",
  "entity",
  "entityId",
  "details",
]);
const groups: [string, string[], IconName[]][] = [
  [
    "Workspace",
    [
      "Overview",
      "Floor plan",
      "Properties",
      "Rooms",
      "Residents",
      "Bookings",
      "Move-outs",
      "Transfers",
    ],
    ["grid", "plan", "building", "building", "users", "calendar", "arrow", "arrow"],
  ],
  [
    "Finance",
    ["Payments", "Receipts", "Ledger", "Expenses", "Reports"],
    ["payments", "check", "chart", "payments", "chart"],
  ],
  [
    "Operations",
    [
      "Maintenance",
      "Electricity",
      "Food",
      "Visitors",
      "Housekeeping",
      "Laundry",
      "Staff",
      "Inventory",
      "Notices",
      "Audit",
    ],
    [
      "wrench",
      "sun",
      "calendar",
      "users",
      "check",
      "calendar",
      "users",
      "grid",
      "bell",
      "chart",
    ],
  ],
];
const label = (key: string) =>
  key.replace(/([A-Z])/g, " $1").replace(/^./, (s) => s.toUpperCase());
const money = (n: number) =>
  "₹" +
  n.toLocaleString("en-IN", {
    minimumFractionDigits: Number.isInteger(n) ? 0 : 2,
    maximumFractionDigits: 2,
  });
const today = () =>
  new Date().toLocaleDateString("sv-SE", { timeZone: "Asia/Kolkata" });
function display(key: string, v: Row[string]) {
  if (v == null || v === "") return "—";
  if (typeof v === "boolean") return v ? "Yes" : "No";
  if (key === "createdAt") return new Date(String(v)).toLocaleString("en-IN");
  if (
    typeof v === "number" &&
    /^(rent|deposit|refund|damage|applyRent|income|outstanding|amount|paid|balance)$/.test(
      key,
    )
  )
    return money(v);
  return String(v);
}
const active = (r: Row) => r.status === "Active";
async function snapshot() {
  const [
    dashboard,
    properties,
    rooms,
    residents,
    invoices,
    catalog,
    complaints,
    user,
  ] = await Promise.all([
    request<DashboardData>("dashboard"),
    request<Row[]>("properties"),
    request<Row[]>("rooms"),
    request<Row[]>("residents"),
    request<Row[]>("invoices"),
    request<Catalog>("catalog"),
    request<Row[]>("records/complaints"),
    request<{ role: string }>("auth/me"),
  ] as const);
  return {
    user,
    canAudit: ["Owner", "SuperAdmin"].includes(user.role),
    dashboard,
    properties,
    rooms,
    residents,
    invoices,
    catalog,
    complaints,
  };
}
type ResidentData = Awaited<ReturnType<typeof residentSnapshot>>;
async function residentSnapshot() {
  return await request<any>("resident/dashboard");
}
function pollDashboard<T>(read: () => Promise<T>, apply: (value: T) => void, fail: (error: Error) => void) {
  let active = true;
  let timer: number;
  async function tick() {
    try {
      if (!document.hidden) {
        const value = await read();
        if (active) apply(value);
      }
    } catch (error) {
      if (active) fail(error instanceof Error ? error : new Error("Dashboard refresh failed"));
    } finally {
      if (active) timer = window.setTimeout(tick, 10_000);
    }
  }
  void tick();
  return () => {
    active = false;
    window.clearTimeout(timer);
  };
}
function ResidentPortal({ logout }: { logout: () => void }) {
  const [data, setData] = useState<ResidentData>(),
    [page, setPage] = useState("Home"),
    [error, setError] = useState(""),
    [notice, setNotice] = useState(""),
    [mustChange, setMustChange] = useState<boolean>(),
    [revision, refresh] = useState(0);
  const [oldPassword, setOld] = useState(""),
    [newPassword, setNew] = useState("");
  const module = (
    {
      Complaints: "complaints",
      "Laundry Requests": "laundry",
      "Visitor Requests": "visitors",
      "Vacating Requests": "vacating",
    } as Record<string, string>
  )[page];
  const [subject, setSubject] = useState(""),
    [details, setDetails] = useState(""),
    [priority, setPriority] = useState("Medium"),
    [date, setDate] = useState(new Date().toISOString().slice(0, 10)),
    [transferRooms, setTransferRooms] = useState<any[]>([]),
    [transferRoom, setTransferRoom] = useState(""),
    [transferBed, setTransferBed] = useState("1");
  useEffect(() => {
    if (mustChange === false)
      return pollDashboard(residentSnapshot, setData, e => setError(e.message));
  }, [mustChange, revision]);
  useEffect(() => {
    request<{ mustChangePassword: boolean }>("auth/me")
      .then((x) => {
        setMustChange(x.mustChangePassword);
      })
      .catch((e) => setError(e.message));
  }, []);
  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError("");
    try {
      if (mustChange) {
        await changePassword(oldPassword, newPassword);
        setMustChange(false);
        setNotice("Password changed successfully");
        setOld("");
        setNew("");
        return;
      }
      if (page === "Room Transfer Requests") {
        await request("resident/transfer-requests", "POST", {
          roomId: Number(transferRoom),
          bed: Number(transferBed),
          reason: details,
        });
      } else {
        const payload =
          module === "complaints"
            ? { subject, priority, details }
            : module === "visitors"
              ? { name: subject, phone: details, date }
              : module === "vacating"
                ? { date, details }
                : { subject, date, details };
        await request("resident/requests/" + module, "POST", { data: payload });
      }
      setNotice("Request submitted");
      setSubject("");
      setDetails("");
      refresh(value => value + 1);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Request failed");
    }
  };
  useEffect(() => {
    if (page === "Room Transfer Requests")
      request<any[]>("resident/transfer-rooms")
        .then(setTransferRooms)
        .catch((e) => setError(e.message));
  }, [page]);
  if (!data && !error && !mustChange)
    return (
      <main className="main">
        <section className="card panel">Loading your resident portal…</section>
      </main>
    );
  const pages = [
    "Home",
    "My Profile",
    "My Room & Bed",
    "Rent & Payments",
    "Payment History",
    "Security Deposit",
    "Electricity Charges",
    "Weekly Food Menu",
    "Complaints",
    "Laundry Requests",
    "Room Transfer Requests",
    "Visitor Requests",
    "Announcements",
    "Vacating Requests",
    "Deposit Refund Status",
  ];
  const linked =
    page === "Complaints"
      ? "complaints"
      : page === "Laundry Requests"
        ? "laundry"
        : page === "Vacating Requests"
          ? "vacating"
          : page === "Visitor Requests"
            ? "visitors"
            : null;
  return (
    <div className="app resident-app">
      <aside className="sidebar">
        <div className="brand">
          <span className="brand-mark">N</span>
          <span>NestStay</span>
        </div>
        <div className="nav-label">Resident portal</div>
        <nav>
          {pages.map((p) => (
            <button
              className={page === p ? "active" : ""}
              key={p}
              onClick={() => setPage(p)}
            >
              {p}
            </button>
          ))}
        </nav>
        <button onClick={logout}>Sign out</button>
      </aside>
      <main className="main">
        <header>
          <div className="crumb">
            <select
              aria-label="Resident navigation"
              value={page}
              onChange={(e) => setPage(e.target.value)}
            >
              {pages.map((p) => (
                <option key={p}>{p}</option>
              ))}
            </select>
            <button onClick={logout}>Sign out</button>
            <b>/</b>
            <strong>{page}</strong>
          </div>
        </header>
        <section className="welcome">
          <div>
            <p className="eyebrow">Resident self service</p>
            <h1>{data?.profile.name}</h1>
            <p>
              {data?.room.property} · Room {data?.room.number} · Bed{" "}
              {data?.room.bed}
            </p>
          </div>
        </section>
        {mustChange && (
          <section className="card panel">
            <h2>Set your new password to continue</h2>
            <form className="fields" onSubmit={submit}>
              <label>
                Temporary password
                <input
                  type="password"
                  value={oldPassword}
                  onChange={(e) => setOld(e.target.value)}
                  required
                />
              </label>
              <label>
                New password
                <input
                  type="password"
                  minLength={12}
                  value={newPassword}
                  onChange={(e) => setNew(e.target.value)}
                  required
                />
              </label>
              <button className="primary">Change password</button>
            </form>
          </section>
        )}
        {notice && <p role="status">{notice}</p>}
        {error && <p role="alert">{error}</p>}
        {!mustChange && (
          <section className="card panel">
            <h2>{page}</h2>
            {["Home", "My Profile"].includes(page) && (
              <dl>
                {Object.entries(data?.profile ?? {}).map(([k, v]) => (
                  <div key={k}>
                    <dt>{label(k)}</dt>
                    <dd>{String(v ?? "")}</dd>
                  </div>
                ))}
              </dl>
            )}
            {page === "My Room & Bed" && (
              <p>
                {data?.room.property}, {data?.room.location} · Room{" "}
                {data?.room.number} · Bed {data?.room.bed} · Monthly rent{" "}
                {money(data?.room.rent ?? 0)}
              </p>
            )}
            {["Rent & Payments", "Payment History"].includes(page) && (
              <table>
                <thead>
                  <tr>
                    <th>Month</th>
                    <th>Invoice</th>
                    <th>Paid</th>
                    <th>Balance</th>
                    <th>Receipts</th>
                  </tr>
                </thead>
                <tbody>
                  {data?.invoices.map((i: any) => (
                    <tr key={i.id}>
                      <td>{i.month}</td>
                      <td>{money(i.amount)}</td>
                      <td>{money(i.paid)}</td>
                      <td>{money(i.balance)}</td>
                      <td>
                        {i.payments.map((p: any) => (
                          <button
                            key={p.id}
                            onClick={() =>
                              downloadReceipt(p.id).catch((e) =>
                                setError(e.message),
                              )
                            }
                          >
                            {p.paidOn} · {money(p.amount)} · {p.method} ·
                            Download PDF
                          </button>
                        ))}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
            {["Security Deposit", "Deposit Refund Status"].includes(page) && (
              <p>
                Collected {money(data?.deposit.collected ?? 0)} · Deductions{" "}
                {money(data?.deposit.deductions ?? 0)} · Rent applied{" "}
                {money(data?.deposit.rentApplied ?? 0)} · Refund recorded{" "}
                {money(data?.deposit.refund ?? 0)}
              </p>
            )}
            {["Security Deposit", "Deposit Refund Status"].includes(page) && (
              <>
                <p>
                  Settlement{" "}
                  {data?.profile.status === "Active"
                    ? "pending checkout"
                    : "recorded"}
                </p>
                <table>
                  <thead>
                    <tr>
                      <th>Date</th>
                      <th>Entry</th>
                      <th>Amount</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data?.deposit.ledger.map((entry: any, index: number) => (
                      <tr key={index}>
                        <td>
                          {new Date(entry.createdAt).toLocaleDateString()}
                        </td>
                        <td>{entry.kind}</td>
                        <td>{money(entry.amount)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </>
            )}
            {page === "Electricity Charges" && (
              <ResidentRecords rows={data?.electricity ?? []} />
            )}
            {page === "Weekly Food Menu" && (
              <ResidentRecords rows={data?.menu ?? []} />
            )}
            {page === "Announcements" && (
              <ResidentRecords rows={data?.announcements ?? []} />
            )}
            {page === "Complaints" && (
              <ResidentRecords rows={data?.complaints ?? []} />
            )}
            {page === "Laundry Requests" && (
              <ResidentRecords rows={data?.laundry ?? []} />
            )}
            {page === "Vacating Requests" && (
              <ResidentRecords rows={data?.vacating ?? []} />
            )}
            {page === "Room Transfer Requests" && (
              <>
                <ResidentRecords rows={data?.transfers ?? []} />
                <form className="fields" onSubmit={submit}>
                  <label>
                    Available room
                    <select
                      value={transferRoom}
                      onChange={(e) => setTransferRoom(e.target.value)}
                      required
                    >
                      <option value="">Select room</option>
                      {transferRooms
                        .filter((x) => x.available > 0)
                        .map((x) => (
                          <option key={x.id} value={x.id}>
                            {x.property} · {x.number} · {x.available} beds ·{" "}
                            {money(x.rent)}
                          </option>
                        ))}
                    </select>
                  </label>
                  <label>
                    Bed number
                    <input
                      type="number"
                      min="1"
                      value={transferBed}
                      onChange={(e) => setTransferBed(e.target.value)}
                      required
                    />
                  </label>
                  <label>
                    Reason
                    <input
                      value={details}
                      onChange={(e) => setDetails(e.target.value)}
                      required
                    />
                  </label>
                  <button className="primary">Request transfer</button>
                </form>
              </>
            )}
            {page === "Visitor Requests" && (
              <ResidentRecords rows={data?.visitors ?? []} />
            )}
            {linked && (
              <form className="fields" onSubmit={submit}>
                {module !== "vacating" && (
                  <label>
                    Subject or visitor name
                    <input
                      value={subject}
                      onChange={(e) => setSubject(e.target.value)}
                      required
                    />
                  </label>
                )}
                {module === "complaints" && (
                  <label>
                    Priority
                    <select
                      value={priority}
                      onChange={(e) => setPriority(e.target.value)}
                    >
                      {["Low", "Medium", "High"].map((v) => (
                        <option key={v}>{v}</option>
                      ))}
                    </select>
                  </label>
                )}
                <label>
                  Date
                  <input
                    type="date"
                    value={date}
                    onChange={(e) => setDate(e.target.value)}
                    required={module !== "complaints"}
                  />
                </label>
                <label>
                  {module === "visitors" ? "Contact phone" : "Details"}
                  <input
                    value={details}
                    onChange={(e) => setDetails(e.target.value)}
                    required
                  />
                </label>
                <button className="primary">Submit request</button>
              </form>
            )}
          </section>
        )}
      </main>
    </div>
  );
}
function ResidentRecords({ rows }: { rows: any[] }) {
  if (!rows.length) return <p>No records yet.</p>;
  return (
    <table>
      <thead>
        <tr>
          <th>Date</th>
          <th>Status</th>
          <th>Details</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((r: any) => (
          <tr key={r.id}>
            <td>{r.recordDate}</td>
            <td>{r.status ?? "Published"}</td>
            <td>
              {Object.entries(JSON.parse(r.dataJson)).map(([key, value]) => (
                <div key={key}>
                  <strong>{label(key)}</strong> {String(value)}
                </div>
              ))}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
async function downloadReceipt(paymentId: number) {
  const p = await request<any>("resident/receipts/" + paymentId);
  const { default: Pdf } = await import("jspdf");
  const pdf = new Pdf();
  pdf.text("NestStay rent receipt", 20, 20);
  pdf.text("Resident: " + p.resident, 20, 35);
  pdf.text("Invoice: " + p.invoice, 20, 45);
  pdf.text("Paid: " + money(p.amount), 20, 55);
  pdf.text("Method: " + p.method, 20, 65);
  pdf.text("Date: " + p.paidOn, 20, 75);
  pdf.text("Reference: " + (p.reference || "—"), 20, 85);
  pdf.save("NestStay-receipt-" + p.id + ".pdf");
}

type Data = Awaited<ReturnType<typeof snapshot>>;
type Task = { action: string; row?: Row };
function App() {
  const [role, setRole] = useState(
    sessionStorage.getItem("neststay_role") ?? "",
  );
  const [signed, setSigned] = useState(
    !!sessionStorage.getItem("neststay_token"),
  );
  const ManagementWorkspace = ["Accountant", "Receptionist", "SecurityStaff", "HousekeepingStaff", "KitchenManager", "MaintenanceStaff"].includes(role) ? StaffWorkspace : Workspace;
  return signed ? (
    role === "Resident" ? (
      <ResidentPortal
        logout={async () => {
          try {
            await request("auth/logout", "POST");
          } finally {
            clearSession();
            sessionStorage.removeItem("neststay_role");
            setSigned(false);
            setRole("");
          }
        }}
      />
    ) : (
      <StaffPasswordGate><ManagementWorkspace
        logout={async () => {
          try {
            await request("auth/logout", "POST");
          } catch {
            window.alert(
              "Signed out locally. Server revocation could not be confirmed.",
            );
          } finally {
            clearSession();
            sessionStorage.removeItem("neststay_role");
            setSigned(false);
            setRole("");
          }
        }}
      /></StaffPasswordGate>
    )
  ) : (
    <Login
      onSuccess={(r) => {
        sessionStorage.setItem("neststay_role", r);
        setRole(r);
        setSigned(true);
      }}
    />
  );
}
function Workspace({ logout }: { logout: () => void }) {
  const [page, setPage] = useState("Overview"),
    [mobile, setMobile] = useState(false),
    [dark, setDark] = useState(false);
  const [data, setData] = useState<Data>(),
    [error, setError] = useState(""),
    [revision, refresh] = useState(0),
    [notice, setNotice] = useState(""),
    [task, setTask] = useState<Task>();
  useEffect(() => {
    document.documentElement.dataset.theme = dark ? "dark" : "light";
    return () => {
      delete document.documentElement.dataset.theme;
    };
  }, [dark]);
  useEffect(() => {
    setError("");
    return pollDashboard(snapshot, d => { setData(d); setError(""); }, e => setError(e.message));
  }, [revision]);
  function go(p: string, add = false) {
    setPage(p);
    setMobile(false);
    setNotice("");
    setTask(add ? { action: "Add" } : undefined);
    window.scrollTo(0, 0);
  }
  return (
    <div className="app">
      <aside className={"sidebar " + (mobile ? "mobile-open" : "")}>
        <div className="brand">
          <span className="brand-mark">N</span>
          <span>
            Nest<span>Stay</span>
          </span>
          <button
            className="close-mobile"
            aria-label="Close menu"
            onClick={() => setMobile(false)}
          >
            ×
          </button>
        </div>
        {groups.map(([group, names, icons]) => (
          <React.Fragment key={group}>
            <div className="nav-label">{group}</div>
            <nav>
              {names.map((p, i) =>
                p === "Audit" && !data?.canAudit ? null : (
                  <button
                    key={p}
                    className={p === page ? "active" : ""}
                    onClick={() => go(p)}
                  >
                    <Icon name={icons[i]} />
                    {p}
                  </button>
                ),
              )}
            </nav>
          </React.Fragment>
        ))}
      </aside>
      <main className="main">
        <header>
          <button
            aria-label="Open menu"
            className="mobile-menu"
            onClick={() => setMobile(true)}
          >
            ☰
          </button>
          <div className="crumb">
            <span>Hyderabad</span>
            <b>/</b>
            <strong>{page}</strong>
          </div>
          <div className="top-actions">
            <button
              className="icon-btn"
              aria-label="Toggle theme"
              onClick={() => setDark(!dark)}
            >
              <Icon name={dark ? "sun" : "moon"} />
            </button>
            <button onClick={logout}>Sign out</button>
          </div>
        </header>
        <div className="content">
          {notice && <p role="status">{notice}</p>}
          {error ? (
            <p role="alert">
              {error}{" "}
              <button onClick={() => refresh(revision + 1)}>Retry</button>
            </p>
          ) : !data ? (
            <p>Loading workspace…</p>
          ) : page === "Overview" ? (
            <Overview data={data} go={go} />
          ) : page === "Staff access" && data.canAudit ? (
            <StaffAccess />
          ) : page === "Floor plan" ? (
            <FloorPlan
              data={data.dashboard.floorPlan}
              owner={data.canAudit}
              go={go}
              refresh={() => refresh(value => value + 1)}
            />
          ) : (
            <Module
              key={page}
              {...{ page, data, setTask, task }}
              done={(msg) => {
                setTask(undefined);
                setNotice(msg);
                setData(undefined);
                refresh(revision + 1);
              }}
            />
          )}
        </div>
      </main>
    </div>
  );
}
function Overview({
  data,
  go,
}: {
  data: Data;
  go: (p: string, add?: boolean) => void;
}) {
  const {
    dashboard: d,
    complaints,
    properties,
    rooms,
    residents,
    invoices,
  } = data;
  const unpaid = invoices.filter((i) => Number(i.balance) > 0).length;
  const open = complaints.filter(
    (r) => !/resolved|closed|archived|completed/i.test(String(r.status)),
  );
  return (
    <>
      <div className="welcome">
        <div>
          <p className="eyebrow">
            {new Date().toLocaleDateString("en-IN", { dateStyle: "full" })}{" "}
            <span className="live-dot" /> Hyderabad
          </p>
          <h1>
            {data.user.role} overview <span>✦</span>
          </h1>
          <p className="sub">
            {d.properties} {d.properties === 1 ? "property" : "properties"} ·{" "}
            {d.rooms} {d.rooms === 1 ? "room" : "rooms"} · {d.activeResidents}{" "}
            active {d.activeResidents === 1 ? "resident" : "residents"}
          </p>
        </div>
        <div className="tools">
          <button onClick={() => go("Residents", true)}>
            <Icon name="plus" /> Add resident
          </button>
          <button className="primary" onClick={() => go("Floor plan")}>
            <Icon name="plan" /> Open floor plan
          </button>
        </div>
      </div>
      <section className="kpis">
        <Kpi
          label="Occupancy rate"
          value={d.occupancy + "%"}
          trend={String(d.occupied)}
          note={`of ${d.beds} ${d.beds === 1 ? "bed" : "beds"}`}
          icon="users"
          tone="mint"
        />
        <Kpi
          label="Rent collected"
          value={money(d.monthlyCollections)}
          trend=""
          note="This month"
          icon="payments"
          tone="saffron"
        />
        <Kpi
          label="Pending dues"
          value={money(d.pendingDues)}
          trend={String(unpaid)}
          note={unpaid === 1 ? "unpaid invoice" : "unpaid invoices"}
          icon="alert"
          tone="coral"
        />
        <Kpi
          label="Open complaints"
          value={String(open.length)}
          trend=""
          note="Across all properties"
          icon="wrench"
          tone="indigo"
        />
      </section>
      <OccupancyCharts data={d.floorPlan} />
      <section className="kpis" aria-label="Admissions and departures">
        <Kpi label="Today's admissions" value={String(d.todaysAdmissions)} trend="" note="India Standard Time" icon="users" tone="mint" />
        <Kpi label="Upcoming checkouts" value={String(d.upcomingCheckouts)} trend="" note="Today through the next 7 days" icon="users" tone="saffron" />
      </section>
      <div className="grid-main">
        <section className="card panel">
          <h2>Occupancy by property</h2>
          {!d.properties && <p>No properties yet</p>}
          {properties
            .filter((p) => !p.isArchived)
            .map((p) => {
              const list = rooms.filter(
                  (r) => r.propertyId === p.id && !r.isArchived,
                ),
                sum = (k: string) => list.reduce((s, r) => s + Number(r[k]), 0);
              return (
                <div key={p.id} className="bar">
                  <strong>{p.name}</strong>
                  <span>
                    {sum("occupied")} / {sum("capacity")} beds
                  </span>
                  <progress
                    value={sum("occupied")}
                    max={sum("capacity") || 1}
                  />
                </div>
              );
            })}
          <button className="link" onClick={() => go("Floor plan")}>
            View rooms →
          </button>
        </section>
        <section className="card panel">
          <h2>Quick access</h2>
          {[
            ["Payments", money(d.pendingDues) + " due"],
            ["Maintenance", open.length + " open"],
            ["Residents", residents.filter(active).length + " active"],
            ...(data.canAudit ? [["Audit", "Activity history"], ["Staff access", "Manager property access"]] : []),
          ].map(([p, v]) => (
            <button className="jump" key={p} onClick={() => go(p)}>
              {p}
              <span>{v} →</span>
            </button>
          ))}
        </section>
      </div>
    </>
  );
}

function exportCsv(page: string, rows: Row[], columns: string[]) {
  const cell = (v: unknown) =>
    '"' +
    String(v ?? "")
      .replace(/^[=+@-]/, "'$&")
      .split('"')
      .join('""') +
    '"';
  const blob = new Blob(
    [
      "\uFEFF" +
        [columns, ...rows.map((r) => columns.map((c) => r[c]))]
          .map((line) => line.map(cell).join(","))
          .join("\r\n"),
    ],
    { type: "text/csv" },
  );
  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob);
  a.download = page + ".csv";
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
}
async function receipt(row: Row, invoice?: Row) {
  const { jsPDF } = await import("jspdf");
  const pdf = new jsPDF();
  pdf
    .setTextColor("#14213d")
    .setFontSize(22)
    .text("NestStay   /   Payment receipt", 20, 25);
  pdf.setFontSize(13).text("Hyderabad    |    Receipt #" + row.id, 20, 38);
  pdf.setDrawColor("#ef6a5b").line(20, 45, 190, 45);
  let y = 60;
  for (const line of [
    "Resident: " + row.resident,
    "Invoice: #" + row.invoiceId + "   " + (invoice?.month ?? ""),
    "Paid on: " + row.paidOn,
    "Method: " + row.method,
    "Reference: " + (row.reference || "-"),
    "Amount received: INR " + Number(row.amount).toFixed(2),
  ]) {
    const lines = pdf.splitTextToSize(line, 165);
    pdf.text(lines, 20, y);
    y += 8 * lines.length + 5;
  }
  pdf.save("NestStay-receipt-" + row.id + ".pdf");
}
type Props = {
  page: string;
  data: Data;
  task?: Task;
  setTask: (task?: Task) => void;
  done: (msg: string) => void;
};
function Module(props: Props) {
  const { page, data, task, setTask } = props,
    spec = specs[page],
    path = spec.endpoint,
    record = path.startsWith("records/"),
    audit = page === "Audit";
  const [search, query] = useState(""),
    [status, filter] = useState(""),
    [action, setAction] = useState(""),
    [module, setModule] = useState(""),
    [index, move] = useState(1);
  const [result, setResult] = useState<{ items: Row[]; total: number }>(),
    [error, setError] = useState(""),
    [retry, reload] = useState(0);
  const size = 10,
    endpoint = audit
      ? path +
        "?" +
        new URLSearchParams({
          page: String(index),
          pageSize: String(size),
          search,
          action,
          module,
        })
      : path;
  useEffect(() => {
    let live = true;
    setResult(undefined);
    setError("");
    async function load() {
      if (audit) return request<{ items: Row[]; total: number }>(endpoint);
      const cached: Record<string, Row[]> = {
        properties: data.properties,
        rooms: data.rooms,
        residents: data.residents,
        invoices: data.invoices,
        "records/complaints": data.complaints,
      };
      const rows =
        cached[path] ??
        (page === "Reports"
          ? [await request<Row>(path)]
          : await request<Row[]>(path));
      const items = rows.map((r) => {
        const row: Row = {
          ...r,
          ...(r.dataJson ? JSON.parse(String(r.dataJson)) : (r.data ?? {})),
        };
        if (row.isArchived != null)
          row.status = row.isArchived ? "Archived" : "Active";
        if (page === "Payments")
          row.status = !row.balance ? "Paid" : row.paid ? "Partial" : "Unpaid";
        if (row.residentId && !row.resident)
          row.resident =
            data.residents.find((x) => x.id === row.residentId)?.name ??
            row.residentId;
        return row;
      });
      return { items, total: items.length };
    }
    load()
      .then((r) => {
        if (live) setResult(r);
      })
      .catch((e) => {
        if (live) setError(e.message);
      });
    return () => {
      live = false;
    };
  }, [data, endpoint, retry]);
  const all = result?.items ?? [],
    filtered = audit
      ? all
      : all.filter(
          (r) =>
            (!status || r.status === status) &&
            Object.values(r)
              .join(" ")
              .toLowerCase()
              .includes(search.trim().toLowerCase()),
        );
  const rows = audit
      ? filtered
      : filtered.slice((index - 1) * size, index * size),
    total = audit ? (result?.total ?? 0) : filtered.length;
  const columns = [
    ...(page === "Move-outs" ? ["resident"] : []),
    ...spec.columns,
    ...(["Properties", "Rooms"].includes(page) ? ["status"] : []),
    ...(page === "Maintenance" ? ["assignee"] : []),
  ];
  const statuses = Array.from(
    new Set(all.map((r) => String(r.status ?? "")).filter(Boolean)),
  );
  function actions(row: Row) {
    const locked = row.status === "Archived" || row.isArchived;
    const names = ["Details"];
    if (!locked) {
      if (page === "Residents" && active(row))
        names.push(
          "Edit",
          "Transfer",
          "Deposit",
          "Checkout",
          ...(data.canAudit ? ["Manage login"] : []),
        );
      if (page === "Properties" || (page === "Rooms" && data.canAudit))
        names.push("Edit", "Archive");
      if (page === "Transfers") {
        if (row.status === "Requested") names.push("Status");
      } else if (record) {
        const list = data.catalog[path.split("/")[1]].statuses;
        if (
          page !== "Expenses" &&
          (row.status === list[0] ||
            (page === "Maintenance" &&
              ["Assigned", "In progress"].includes(String(row.status))))
        )
          names.push("Edit");
        if (transitions(list, page, row).length) names.push("Status");
        if (
          page !== "Expenses" &&
          row.status !== "Completed" &&
          (page !== "Electricity" || row.status === "Recorded")
        )
          names.push("Archive");
      }
      if (page === "Payments" && Number(row.balance) > 0) names.push("Collect");
      if (page === "Receipts") names.push("Receipt PDF");
    }
    return names.map((a) => (
      <button
        className="link"
        key={a}
        onClick={() =>
          a === "Receipt PDF"
            ? receipt(
                row,
                data.invoices.find((i) => i.id === row.invoiceId),
              ).catch((e) => setError(e.message))
            : setTask({ action: a, row })
        }
      >
        {a}
      </button>
    ));
  }
  return (
    <>
      <div className="welcome">
        <div>
          <p className="eyebrow">NestStay · Hyderabad</p>
          <h1>{spec.title}</h1>
        </div>
        <div className="tools">
          <button
            className="link"
            disabled={!filtered.length}
            onClick={() => exportCsv(page, filtered, columns)}
          >
            {audit ? "Export page" : "Export CSV"}
          </button>
          {!!spec.fields.length && (page !== "Rooms" || data.canAudit) && (
            <button
              className="primary"
              onClick={() => setTask({ action: "Add" })}
            >
              <Icon name="plus" />
              {page === "Payments"
                ? "Generate invoices"
                : page === "Residents"
                  ? "Add resident"
                  : "Add new"}
            </button>
          )}
        </div>
      </div>
      {task && (
        <Editor key={task.action + task.row?.id} {...props} task={task} />
      )}
      <section className="card panel">
        <div className="tools">
          <input
            type="search"
            placeholder={"Search " + page.toLowerCase()}
            value={search}
            onChange={(e) => {
              query(e.target.value);
              move(1);
            }}
          />
          {audit ? (
            <>
              <input
                placeholder="Action"
                value={action}
                onChange={(e) => {
                  setAction(e.target.value);
                  move(1);
                }}
              />
              <input
                placeholder="Module"
                value={module}
                onChange={(e) => {
                  setModule(e.target.value);
                  move(1);
                }}
              />
            </>
          ) : (
            !!statuses.length && (
              <select
                aria-label="Filter status"
                value={status}
                onChange={(e) => {
                  filter(e.target.value);
                  move(1);
                }}
              >
                <option value="">All statuses</option>
                {statuses.map((s) => (
                  <option key={s}>{s}</option>
                ))}
              </select>
            )
          )}
        </div>
        {error ? (
          <p role="alert">
            {error}
            <button onClick={() => reload(retry + 1)}>Retry</button>
          </p>
        ) : !result ? (
          <p>Loading…</p>
        ) : (
          <>
            <div className="scroll">
              <table>
                <thead>
                  <tr>
                    {columns.map((k) => (
                      <th key={k}>{label(k)}</th>
                    ))}
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((r, i) => (
                    <tr key={r.id ?? i}>
                      {columns.map((k) => (
                        <td key={k}>{display(k, r[k])}</td>
                      ))}
                      <td>
                        <div className="tools">{actions(r)}</div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            {!rows.length && <p>No matching records</p>}
            <footer>
              {total} {total === 1 ? "result" : "results"} · Page {index}
              <button disabled={index === 1} onClick={() => move(index - 1)}>
                Previous
              </button>
              <button
                disabled={index * size >= total}
                onClick={() => move(index + 1)}
              >
                Next
              </button>
            </footer>
          </>
        )}
      </section>
    </>
  );
}

createRoot(document.getElementById("root")!).render(<App />);

function transitions(statuses: string[], page: string, row: Row) {
  return statuses.filter(
    (s, i) =>
      s !== row.status &&
      (["Staff", "Inventory"].includes(page) ||
        i > statuses.indexOf(String(row.status))) &&
      row.status !== "Completed",
  );
}
function Editor({
  page,
  data,
  task: { action, row },
  setTask,
  done,
}: Props & { task: Task }) {
  const spec = specs[page],
    path = spec.endpoint,
    module = path.split("/")[1],
    catalog = data.catalog[module],
    isRecord = path.startsWith("records/");
  const [error, fail] = useState(""),
    [busy, setBusy] = useState(false);
  const paise = (v: unknown) => Math.round(Number(v) * 100);
  const due = data.invoices
    .filter((i) => i.residentId === row?.id)
    .reduce((sum, i) => sum + paise(i.balance), 0);
  const deposit = paise(row?.deposit ?? 0);
  const [values, set] = useState<Record<string, string>>(() => ({
    joinedOn: today(),
    paidOn: today(),
    month: today().slice(0, 7),
    dueDate: today(),
    checkoutDate: today(),
    date: today(),
    deposit: "0",
    portalEnabled: "false",
    ...Object.fromEntries(
      Object.entries(row ?? {}).map(([k, v]) => [k, String(v ?? "")]),
    ),
    ...(action === "Collect" ? { amount: String(row?.balance) } : {}),
    ...(action === "Transfer" ? { roomId: "", bed: "", rent: "" } : {}),
    ...(action === "Status" ? { status: "" } : {}),
    ...(action === "Checkout"
      ? {
          checkoutDate: today(),
          damage: "0",
          refund: String(Math.max(0, deposit - due) / 100),
          applyRent: String(due / 100),
        }
      : {}),
  }));
  useEffect(() => {
    document.getElementById("editor")?.scrollIntoView({ block: "nearest" });
  }, []);
  let fields = spec.fields;
  if (isRecord) {
    fields = catalog.fields.map(
      (key) => spec.fields.find((f) => f.key === key) ?? field(key, label(key)),
    );
    if (page === "Maintenance") fields.push(field("assignee", "Assignee"));
    fields.unshift(field("propertyId", "Property"));
    if (page === "Move-outs" || page === "Electricity")
      fields.unshift(field("residentId", "Resident"));
  }
  if (action === "Edit" && page === "Residents") fields = contacts;
  if (action === "Add" && page === "Residents")
    fields = [
      ...fields,
      ...(data.canAudit
        ? [field("portalEnabled", "Enable resident login", "checkbox")]
        : []),
      ...(values.portalEnabled === "true"
        ? [field("temporaryPassword", "Temporary password", "password")]
        : []),
    ];
  if (action === "Manage login")
    fields = [
      field("loginAction", "Account action", "text", [
        "Activate or reset",
        "Deactivate",
      ]),
      ...(values.loginAction === "Activate or reset"
        ? [field("temporaryPassword", "Temporary password", "password")]
        : []),
    ];
  if (action === "Transfer") fields = assignment;
  if (action === "Deposit") fields = [amount];
  if (action === "Checkout")
    fields = [
      field("checkoutDate", "Checkout date", "date"),
      field("applyRent", "Apply to rent", "number"),
      field("damage", "Damage", "number"),
      field("refund", "Refund", "number"),
    ];
  if (action === "Collect")
    fields = [
      amount,
      field("method", "Method", "text", [
        "UPI",
        "Cash",
        "Bank transfer",
        "Card",
      ]),
      field("paidOn", "Paid on", "date"),
      field("reference", "Reference"),
    ];
  if (action === "Status" && row)
    fields = [
      field(
        "status",
        "Status",
        "text",
        page === "Transfers"
          ? ["Approved", "Rejected"]
          : transitions(catalog.statuses, page, row),
      ),
    ];
  if (action === "Archive" || action === "Details") fields = [];
  const room = data.rooms.find((r) => r.id === Number(values.roomId));
  function input({ key, label: caption, type, options }: Field) {
    let choices = options?.map((v) => [v, v]);
    if (key === "propertyId") {
      caption = "Property";
      choices = data.properties
        .filter((p) => !p.isArchived)
        .map((p) => [String(p.id), String(p.name)]);
    }
    if (key === "roomId") {
      caption = "Room";
      choices = data.rooms
        .filter((r) => !r.isArchived && Number(r.available) > 0)
        .map((r) => [String(r.id), r.property + " · " + r.number]);
    }
    if (key === "residentId")
      choices = data.residents
        .filter(active)
        .map((r) => [
          String(r.id),
          r.name + " · " + r.property + " / " + r.room + " / " + r.bed,
        ]);
    if (key === "bed")
      choices = (data.dashboard.floorPlan.rooms.find(r => r.id === room?.id)?.beds ?? [])
        .filter(bed => bed.status === "Available")
        .map(bed => [String(bed.number), String(bed.number)]);
    const required =
      ![
        "email",
        "organization",
        "emergencyContact",
        "reference",
        "isAc",
      ].includes(key) &&
      !(isRecord && key === "propertyId" && data.canAudit) && !(
        key === "assignee" &&
        page === "Maintenance" &&
        row?.status !== "Assigned"
      );
    const common = {
      name: key,
      required,
      value: values[key] ?? "",
      onChange: (
        e: React.ChangeEvent<
          HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement
        >,
      ) => {
        const v = e.target.value;
        set({
          ...values,
          [key]: v,
          ...(key === "roomId"
            ? {
                bed: "",
                rent: String(
                  data.rooms.find((r) => r.id === Number(v))?.rent ?? "",
                ),
              }
            : {}),
          ...(key === "damage"
            ? { refund: String(Math.max(0, deposit - due - paise(v)) / 100) }
            : {}),
        });
      },
    };
    return (
      <label key={key}>
        {caption}
        {!required && type !== "checkbox" ? " (optional)" : ""}
        {choices ? (
          <select
            {...common}
            disabled={key === "propertyId" && action === "Edit"}
          >
            <option value="">
              {choices.length ? "Select…" : "None available"}
            </option>
            {choices.map(([id, name]) => (
              <option key={id} value={id}>
                {name}
              </option>
            ))}
          </select>
        ) : type === "textarea" ? (
          <textarea {...common} />
        ) : type === "checkbox" ? (
          <input
            name={key}
            type="checkbox"
            checked={values[key] === "true"}
            onChange={(e) =>
              set({ ...values, [key]: String(e.target.checked) })
            }
          />
        ) : (
          <input
            {...common}
            type={type}
            readOnly={key === "applyRent"}
            min={
              type === "number"
                ? key === "amount"
                  ? 0.01
                  : ["quantity", "capacity"].includes(key)
                    ? 1
                    : 0
                : key === "checkoutDate"
                  ? String(row?.joinedOn)
                  : undefined
            }
            max={
              action === "Collect" && key === "amount"
                ? Number(row?.balance)
                : key === "capacity"
                  ? 10
                  : ["paidOn", "joinedOn", "checkoutDate"].includes(key)
                    ? today()
                    : undefined
            }
            step={
              type === "number" &&
              !["capacity", "floor", "quantity"].includes(key)
                ? "0.01"
                : undefined
            }
          />
        )}
      </label>
    );
  }
  async function submit(e: React.FormEvent) {
    e.preventDefault();
    fail("");
    setBusy(true);
    try {
      let url = path,
        method = "POST",
        body: Record<string, unknown> | undefined = {};
      for (const f of fields) {
        const v = values[f.key]?.trim() ?? "";
        body[f.key] =
          f.type === "checkbox"
            ? v === "true"
            : (!isRecord && f.type === "number") || f.key === "residentId"
              ? Number(v)
              : v;
      }
      if (isRecord && ["Add", "Edit"].includes(action)) {
        const { residentId, propertyId, ...payload } = body;
        if (!payload.assignee) delete payload.assignee;
        body = {
          data: payload,
          residentId: residentId ?? row?.residentId ?? null,
          propertyId: propertyId ? Number(propertyId) : row?.propertyId ?? null,
          recordDate: row?.recordDate ?? today(),
        };
      }
      if (action === "Manage login") {
        url = path + "/" + row?.id + "/portal";
        body = {
          enabled: values.loginAction === "Activate or reset",
          temporaryPassword: values.temporaryPassword,
        };
      }
      if (action === "Archive") {
        url = "admin/" + path + "/" + row?.id;
        method = "DELETE";
        body = undefined;
      }
      if (action === "Edit") {
        url = (isRecord ? "" : "admin/") + path + "/" + row?.id;
        method = isRecord ? "PUT" : "PATCH";
      }
      if (
        page === "Residents" &&
        action === "Add" &&
        body?.portalEnabled === false
      )
        delete body.temporaryPassword;
      if (action === "Status") {
        if (values.status === "Assigned" && !row?.assignee)
          throw Error("Edit the complaint and add an assignee first.");
        url = path + "/" + row?.id;
        method = "PATCH";
      }
      if (page === "Payments") {
        if (action === "Collect") {
          url = "payments";
          body = { ...body, invoiceId: row?.id };
        } else url = "invoices/generate";
      }
      if (["Checkout", "Deposit", "Transfer"].includes(action))
        url = path + "/" + row?.id + "/" + action.toLowerCase();
      if (
        action === "Checkout" &&
        due + paise(values.refund) + paise(values.damage) !== deposit
      )
        throw Error(
          "Rent, damage and refund must equal the deposit. Pay excess dues first.",
        );
      const result = await request<{ added?: number }>(url, method, body);
      done(
        result?.added != null
          ? result.added + " invoices generated"
          : action === "Archive"
            ? "Archived successfully"
            : "Saved successfully",
      );
    } catch (e) {
      fail(e instanceof Error ? e.message : "Could not save");
      setBusy(false);
    }
  }
  return (
    <section id="editor" className="card panel">
      <h2>
        {action} · {row?.name || row?.resident || row?.subject || spec.title}{" "}
        {row?.id && "#" + row.id}
      </h2>
      {action === "Details" && (
        <dl>
          {Object.entries(row ?? {})
            .filter(([k, v]) => k !== "dataJson" && typeof v !== "object")
            .map(([k, v]) => (
              <div key={k}>
                <dt>{label(k)}</dt>
                <dd>{display(k, v)}</dd>
              </div>
            ))}
        </dl>
      )}
      {action === "Archive" && (
        <p>Archive this record? It will leave active operations.</p>
      )}
      {action === "Checkout" && (
        <p>
          Deposit {money(deposit / 100)} · Outstanding rent {money(due / 100)}
        </p>
      )}
      {action === "Collect" && <p>Outstanding {money(Number(row?.balance))}</p>}
      <form onSubmit={submit}>
        <div className="fields">{fields.map(input)}</div>
        {error && <p role="alert">{error}</p>}
        <div className="tools">
          {action !== "Details" && (
            <button disabled={busy} className="primary">
              {busy
                ? "Saving…"
                : action === "Archive"
                  ? "Confirm archive"
                  : action === "Checkout"
                    ? "Confirm checkout"
                    : "Save"}
            </button>
          )}
          {action === "Checkout" && (
            <strong aria-live="polite">
              Refund {money(Number(values.refund))}
            </strong>
          )}
          <button
            type="button"
            disabled={busy}
            onClick={() => setTask(undefined)}
          >
            {action === "Details" ? "Close" : "Cancel"}
          </button>
        </div>
      </form>
    </section>
  );
}
