import { lazy, Suspense, useCallback, useEffect, useMemo, useState, type ComponentType } from "react";
import { hasSession, signOut, type SessionUser } from "../lib/api";
import { useResource } from "../lib/hooks";
import { Alert, Button, Problem, Skeleton, ToastProvider } from "../ui";
import Login from "../features/auth/Login";
import PasswordGate from "../features/auth/PasswordGate";
import { AccountBanner, AccountProvider, useAccountState, useBrand } from "../features/account/state";
import Overview from "../features/dashboard/Overview";
import { Connection, releaseDevice } from "./Device";
import RecordsPage from "../features/operations/RecordsPage";
import { MODULES } from "../features/operations/modules";
import Shell, { Bell, Notifications, PropertySelector } from "./Shell";
import { isPlatform, OPEN_WHEN_CLOSED, pagesFor, WorkspaceProvider, type Go, type Property, type Workspace } from "./workspace";

// Opened less often, so each group loads when first used.
const group = <K extends string>(load: () => Promise<Record<K, ComponentType>>, name: K) => lazy(async () => ({ default: (await load())[name] }));
const properties = () => import("../features/properties/PropertiesPage"), billing = () => import("../features/billing/BillingPages"), admin = () => import("../features/admin/AdminPages"), accounts = () => import("../features/finance/AccountsPage"), books = () => import("../features/finance/BooksPages"), reports = () => import("../features/finance/ReportsPages"), moves = () => import("../features/stays/MovesPages"), work = () => import("../features/operations/WorkPages");
const dashboard = () => import("../features/platform/Dashboard"), commerce = () => import("../features/platform/Commerce"), care = () => import("../features/platform/Care"), system = () => import("../features/platform/System");
const Portal = lazy(() => import("../features/portal/Portal"));
const PUBLIC: Record<string, ComponentType<{ value: string }>> = {
  p: lazy(async () => { const { default: Page } = await import("../features/public/EnquiryPage"); return { default: ({ value }: { value: string }) => <Page slug={value} /> }; }),
  stay: lazy(() => import("../features/public/PropertySite")), join: lazy(() => import("../features/public/JoinPage")), receipts: lazy(() => import("../features/public/ReceiptsPage")),
  welcome: lazy(() => import("../features/public/Website")),
};
const Security = lazy(() => import("../features/auth/Security")), TwoStepGate = lazy(async () => ({ default: (await import("../features/auth/TwoStepGate")).TwoStepGate }));
const autopilot = () => import("../features/admin/Autopilot");
const SCREENS: Record<string, ComponentType> = {
  Overview, "Daily Summary": group(autopilot, "SummaryPage"), "Floor plan": lazy(() => import("../features/properties/FloorPlan")), "Photo library": lazy(() => import("../features/properties/Gallery")), Residents: lazy(() => import("../features/residents/ResidentsPage")),
  Automations: group(autopilot, "AutomationsPage"), Integrations: lazy(() => import("../features/admin/IntegrationsPage")),
  Agreements: group(() => import("../features/agreements"), "AgreementsPage"), Communications: group(() => import("../features/communications"), "CommunicationsPage"),
  Bookings: lazy(() => import("../features/bookings/BookingsPage")), Onboarding: lazy(() => import("../features/onboarding/OnboardingPage")), "Bed board": lazy(() => import("../features/stays/BedBoard")), Vacancies: lazy(() => import("../features/stays/VacanciesPage")), "Import data": lazy(() => import("../features/imports/ImportPage")),
  Transfers: group(moves, "TransfersPage"), "Move-outs": group(moves, "MoveOutsPage"),
  Work: group(work, "WorkPage"), "My work": group(work, "MyWorkPage"), Servicing: group(work, "ServicingPage"), Housekeeping: group(work, "HousekeepingPage"), Laundry: group(work, "LaundryPage"),
  Visitors: lazy(() => import("../features/operations/GatePage")), Kitchen: lazy(() => import("../features/operations/KitchenPage")), Inventory: lazy(() => import("../features/operations/StockPage")), Assets: lazy(() => import("../features/operations/AssetsPage")),
  Vendors: lazy(() => import("../features/operations/VendorsPage")), Staff: lazy(() => import("../features/operations/StaffPage")), "Operations reports": group(reports, "OperationsReportsPage"),
  Maintenance: lazy(() => import("../features/operations/MaintenancePage")), Properties: group(properties, "default"), Rooms: group(properties, "RoomsPage"),
  Payments: group(billing, "PaymentsPage"), Receipts: group(billing, "ReceiptsPage"), Ledger: group(billing, "LedgerPage"), Reports: group(billing, "ReportsPage"), "Dues follow-up": group(billing, "DuesPage"), "Deposit register": group(accounts, "DepositsPage"), "Resident accounts": group(accounts, "default"),
  "Finance overview": group(reports, "FinanceOverview"), "Financial reports": group(reports, "FinanceReportsPage"), Billing: lazy(() => import("../features/finance/BillingPage")), Settlements: lazy(() => import("../features/finance/SettlementsPage")), Meters: lazy(() => import("../features/finance/MetersPage")),
  Expenses: group(books, "ExpensesPage"), Income: group(books, "IncomePage"), Cashbook: group(books, "CashbookPage"), Reconciliation: group(books, "ReconciliationPage"), "Online payments": lazy(() => import("../features/finance/GatewayPage")),
  "Account activation": group(admin, "ActivationPage"), "Staff access": group(admin, "StaffAccessPage"), Audit: group(admin, "AuditPage"), Security: () => <Security />,
  Analytics: lazy(() => import("../features/insights/AnalyticsPage")), "Setup guide": lazy(() => import("../features/account/SetupPage")), Subscription: lazy(() => import("../features/account/SubscriptionPage")), Account: lazy(() => import("../features/account/AccountPage")), Branding: lazy(() => import("../features/account/BrandingPage")), Support: lazy(() => import("../features/account/SupportPage")),
  Platform: group(dashboard, "DashboardPage"), "Platform analytics": group(dashboard, "PlatformAnalyticsPage"), Businesses: group(() => import("../features/platform/Businesses"), "BusinessesPage"), "Subscription billing": group(commerce, "PlatformBillingPage"), Plans: group(commerce, "PlansPage"), Offers: group(commerce, "OffersPage"),
  Tickets: group(care, "TicketsPage"), "Platform news": group(care, "PlatformNewsPage"), Enquiries: group(care, "EnquiriesPage"), "System health": group(system, "HealthPage"), "Platform audit": group(system, "PlatformAuditPage"), Team: group(system, "TeamPage"), "Platform settings": group(system, "PlatformSettingsPage"),
};

// Pages that need no account: a workspace's enquiry page, a property's site, a registration and a former resident's receipts.
// The website is at #/welcome. A build with VITE_LANDING=website also shows it to visitors who arrive without an address of their own.
const landing = import.meta.env.VITE_LANDING === "website";
const publicPage = () => { if (location.hash === "#/welcome" || landing && !hasSession() && location.hash.length < 2) return { page: "welcome", value: "" }; const [, page, value] = /^#\/(p|stay|join|receipts)\/([\w-]+)$/.exec(location.hash) ?? []; return page ? { page, value } : undefined; };

export default function App() {
  const [open, setOpen] = useState(publicPage);
  useEffect(() => { const change = () => setOpen(publicPage()); window.addEventListener("hashchange", change); return () => window.removeEventListener("hashchange", change); }, []);
  const Page = open && PUBLIC[open.page];
  return <ToastProvider><Connection /><Problem><Suspense fallback={<Skeleton rows={6} />}>{Page ? <Page key={open.value} value={open.value} /> : <Session />}</Suspense></Problem></ToastProvider>;
}

function Session() {
  const [signedIn, setSignedIn] = useState(hasSession);
  const [notice, setNotice] = useState("");
  useEffect(() => {
    const ended = () => { void releaseDevice(); setNotice("You have been signed out. Sign in to continue."); setSignedIn(false); };
    window.addEventListener("neststay:signed-out", ended);
    return () => window.removeEventListener("neststay:signed-out", ended);
  }, []);
  const leave = useCallback(async () => { void releaseDevice(); await signOut(); setNotice(""); setSignedIn(false); }, []);
  if (!signedIn) return <Login notice={notice} onSignedIn={() => setSignedIn(true)} />;
  return <Account onSignOut={leave} />;
}

function Account({ onSignOut }: { onSignOut: () => void }) {
  const me = useResource<SessionUser>("auth/me");
  if (me.error) return <main className="gate"><Alert onRetry={me.reload}>{me.error}</Alert><Button onClick={onSignOut}>Sign out</Button></main>;
  if (!me.data) return <main className="gate"><Skeleton rows={4} label="Loading your account…" /></main>;
  const user = me.data;
  return <PasswordGate user={user} onChanged={me.reload} onSignOut={onSignOut}>{isPlatform(user.role) && !user.twoFactorEnabled ? <TwoStepGate user={user} onChanged={me.reload} onSignOut={onSignOut} /> : user.role === "Resident" ? <Portal user={user} onSignOut={onSignOut} /> : <WorkspaceApp user={user} onSignOut={onSignOut} />}</PasswordGate>;
}

function WorkspaceApp({ user, onSignOut }: { user: SessionUser; onSignOut: () => void }) {
  const platform = isPlatform(user.role), owner = user.role === "Owner", management = owner || user.role === "Manager";
  const catalog = useResource<Record<string, unknown>>(platform ? null : "catalog");
  const list = useResource<Property[]>(platform ? null : "properties");
  const account = useAccountState(!platform, user.account), brand = useBrand(!platform, user.brand), closed = account.data?.mode === "Closed";
  const [place, setPlace] = useState<{ page: string; entry: Workspace["entry"]; visit: number }>({ page: platform ? "Platform" : management ? "Overview" : "My work", entry: {}, visit: 0 });
  const [propertyId, setPropertyId] = useState<number>();
  const [revision, setRevision] = useState(0);
  // Notices about a person's own tasks open the page where that person sees them.
  const go: Go = useCallback((page, entry = {}) => { setPlace((p) => ({ page: page === "My tasks" ? (management ? "Work" : "My work") : page, entry, visit: p.visit + 1 })); window.scrollTo(0, 0); }, [management]);
  const changed = useCallback(() => setRevision((r) => r + 1), []);
  const { reload: reloadProperties } = list;
  const value = useMemo<Workspace>(() => ({ user, owner, management, properties: list.data ?? [], propertyId, setPropertyId, go, revision, changed, reloadProperties, entry: place.entry }), [user, owner, management, list.data, propertyId, go, revision, changed, reloadProperties, place.entry]);
  const pages = useMemo(() => pagesFor(user.role, new Set(Object.keys(catalog.data ?? {})), user.permissions).filter((p) => closed ? OPEN_WHEN_CLOSED.includes(p.name) : p.name !== "Setup guide" || account.data?.onboarding), [user.role, user.permissions, catalog.data, closed, account.data?.onboarding]);
  const accountValue = useMemo(() => ({ state: account.data, reload: () => { account.reload(); brand.reload(); } }), [account.data, account.reload, brand.reload]);
  useEffect(() => {
    if (!list.data || !catalog.data) return;
    function followLink() {
      const parts = /^#\/workspace\/([^?]+)(.*)$/.exec(location.hash);
      if (!parts) return;
      const page = pages.find(p => encodeURIComponent(p.name) === parts[1]);
      const id = Number(new URLSearchParams(parts[2]).get("propertyId"));
      history.replaceState(null, "", location.pathname + location.search);
      if (page && (!id || list.data?.some(p => p.id === id))) {
        setPropertyId(id || undefined);
        go(page.name);
      }
    }
    followLink();
    window.addEventListener("hashchange", followLink);
    return () => window.removeEventListener("hashchange", followLink);
  }, [pages, list.data, catalog.data, go]);
  const failed = !closed && (catalog.error || list.error), ready = platform || closed || (catalog.data && list.data && (account.data || account.error));
  // A workspace with nothing in it starts with the guide. A closed one shows what can still be done, and platform staff their first permitted page.
  const start = owner && place.visit === 0 && account.data?.onboarding && list.data?.length === 0 ? "Setup guide" : place.page;
  // A notice can name a page that this version does not have.
  const page = (closed || platform || !SCREENS[start] && !MODULES[start]) && !pages.some((p) => p.name === start) ? pages[0].name : start;
  const Screen = SCREENS[page];
  return (
    <WorkspaceProvider value={value}><AccountProvider value={accountValue}>
      <Shell pages={pages} page={page} brand={brand.own && { name: brand.own.name, logo: brand.logo }} open={go} name={user.name} email={user.email ?? ""} role={user.role} onSignOut={onSignOut} tools={closed ? undefined : management ? <><PropertySelector value={propertyId} onChange={setPropertyId} /><Notifications /></> : !platform && <Bell go={go} revision={revision} />}>
        <AccountBanner page={page} />
        {failed ? <Alert onRetry={() => { catalog.reload(); list.reload(); }}>{failed}</Alert> : !ready ? <Skeleton rows={6} /> : (
          <Problem key={place.visit}><Suspense fallback={<Skeleton rows={6} />}>{Screen ? <Screen /> : MODULES[page] ? <RecordsPage page={page} /> : null}</Suspense></Problem>
        )}
      </Shell>
    </AccountProvider></WorkspaceProvider>
  );
}
