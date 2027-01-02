# NestStay Phase 6 implementation report

2027-01-02. Everything ran on local, throwaway databases. Nothing was committed, pushed or deployed. No hosted database was contacted, no real message was sent and no money moved.

[PHASE_6_TRACKER.md](PHASE_6_TRACKER.md) lists each requirement with its test, the known limits and the blocked items. [SAAS_CONFIGURATION_GUIDE.md](SAAS_CONFIGURATION_GUIDE.md) says how to set the platform up.

## Result

Everything in the brief that can be built inside this project is done and tested. **No live integration has been proven**, because no provider accounts were available. Subscription payments were tested against a local stand-in for Razorpay.

| Check | Result |
|---|---|
| Backend tests, PostgreSQL | 249 passed, 0 failed, 0 skipped (222 passed and 2 skipped before Phase 6) |
| Backend tests, SQL Server | 249 passed, 0 failed, 0 skipped. Run before the last changes to messages and logging |
| Browser tests | 107 passed, 0 failed, with three in parallel |
| Frontend unit tests | 42 passed (34 before Phase 6) |
| TypeScript check and production build | Passed |
| Production image | 17 checks passed, including a backup and restore |

Two earlier full browser runs, with five in parallel, had one and three tests that ran out of time. No assertion failed in them. The computer was short of memory. One of those tests needed 52 of its 60 seconds even on its own, because Phase 6 added screens to it, so it now has two minutes. The others take about 20 seconds and were not changed.

## What was added

| Area | Result |
|---|---|
| Platform portal | A separate area for the people who run NestStay, with a permission for each part and compulsory two-step verification |
| Businesses | Approval, verification, suspension, reactivation, archive and history. Nothing is deleted |
| Customer records | Seen by support only while the owner allows it, for at most 72 hours, and every look is recorded. Nobody can sign in as a customer |
| Registration | Website to working trial in one visit, and a setup guide that can be left and resumed |
| Plans | Prices, limits and modules are data, not code. A customer keeps the terms they accepted until they accept new ones |
| Subscriptions | Trial, renewal, upgrade with credit for unused days, downgrade at the next period, cancellation, days of grace, and read-only access after the end |
| Subscription billing | Invoices, payments, receipts, promo codes, credit and refunds, in their own tables. Nothing touches a resident's ledger |
| Limits | One service decides what a workspace may do. The API enforces it, also when requests arrive together |
| Branding | The owner's name, logo and colours on the portal, property pages and emails, and the name and colours on documents |
| Business analytics | Occupancy, rent, costs and residents, compared with an earlier period. Estimates are marked. Excel, PDF and a monthly email |
| Platform analytics | Recurring revenue, growth and churn, each with its written definition. Resident rent is never counted |
| Support | Tickets with files, private notes, target times, escalation and a rating |
| System health | What works, what failed and a retry, without showing any key |
| Announcements, offers, referrals | Sent once to each chosen owner. Referral rewards stay off until you approve the rules |
| Public website | Features, published plans, questions and demo requests. It makes no claims about customers or numbers |

Existing workspaces become "Founding customers" without limits, so nothing changes for them.

## Problems found and fixed

Found by the Phase 6 tests:

- The support form offered file types that the server refuses.
- An owner whose workspace was suspended was not told the reason.
- Signing in made seven requests, over the limit of five. The account state and branding now come with the sign-in answer.
- Several buttons had a spoken name that did not match their visible text.
- The account banner was announced in the same way as short messages, so a screen reader could confuse them.

Found by the deployment check. Both were already there before Phase 6:

- **`--migrate` refused every hosted database**, although the guide said to use it. A guard had been added that also needs `Database__AutoMigrate=true`. The guard is kept, because it protects the hosted database. The messages and [the guide](docs/DEPLOYMENT.md) now say what is needed, and the check proves both answers.
- **Production logs had lost their correlation ids**, so an error that a user reports could not be looked up. The id is now part of each request line. The setting that used to add it was not brought back, because it also writes full addresses, which can contain private links.

## Security verification

| Check | Result |
|---|---|
| Every endpoint called as every role, and without signing in | Passed |
| A platform account without two-step verification, or without the permission for an area | Refused |
| A platform account opening a customer's records without permission, or after it ended | Refused, and recorded |
| One business reaching another's subscription, invoices, tickets, files or branding | Refused |
| Limits passed by sending requests together | Not possible |
| A subscription payment repeated, changed, or confirmed without the provider's agreement | Counted once, or refused |
| Keys in the health page, responses or logs | None found |
| Full addresses, names, emails or passwords in production logs | None found |

This is automated testing, not an independent penetration test.

## Database

One migration, `Phase6Saas`, for PostgreSQL and for SQL Server. It only adds tables, columns and indexes. [DATABASE_DESIGN.md](DATABASE_DESIGN.md) describes them. The deployment check backed up and restored all 115 tables with identical contents.

## API

The Phase 6 controllers have 101 endpoints, listed in [API_SPECIFICATION.md](API_SPECIFICATION.md) and [docs/API.md](docs/API.md). For existing callers:

- `402` is a new answer. The plan does not allow the change, and the message says why.
- `auth/me` also returns `account` and `brand`.
- No endpoint was removed.

## Performance

Production image with 2 processors and 1 GB, PostgreSQL with the same, 4,000 residents and 14,400 invoices in eight workspaces.

Phase 5 and Phase 6 ran side by side with the same data, and took turns at 100 users for 15 seconds.

| Round | Phase 5 | Phase 6 |
|---|---|---|
| 1 | 44.0 requests/s, median 450 ms, p95 2,726 ms | 39.3 requests/s, median 480 ms, p95 3,652 ms |
| 2 | 46.3 requests/s, median 401 ms, p95 2,531 ms | 50.8 requests/s, median 278 ms, p95 2,092 ms |
| 3 | 52.4 requests/s, median 263 ms, p95 1,892 ms | 51.5 requests/s, median 308 ms, p95 1,964 ms |

- **Phase 6 did not make the application measurably slower.** The differences go both ways and are smaller than those between rounds.
- No request failed, and no invoice was paid beyond its amount.
- **Both versions miss the script's own target** of 1,000 ms for p95 at 100 users. At 25 users, p95 was 130 ms for Phase 5 and 175 ms for Phase 6, in separate runs. The database's processors are the limit, and the action centre is the slowest screen. This was already so in Phase 5 and is worth its own work before many people use the system at once.
- Business analytics for a year, compared with the year before: about 0.35 s, and 0.9 s the first time. Usage: about 0.06 s, and 0.2 s the first time.

The computer had 2.5 GB of free memory during these runs. The figures compare versions. They do not predict production capacity.

## Existing tests that changed

None was removed or loosened.

| Test | Change |
|---|---|
| `EndpointAccess` | New endpoints, and a group for platform permissions |
| `Operating`, `ListsAndFigures`, `Workflows`, `Hardening`, `Accounts` | Follow the subscription every workspace now has, and two-step verification for platform accounts |
| `src/lib/api.test.ts` | Covers the new answers |
| `e2e/accounts` | New owners land on the setup guide. New platform menu |
| `e2e/quality` | Covers the new screens. The setup guide, subscription, account and branding pages are forms, so they are left out of the empty-list check, like similar pages before. The test that opens every screen may take two minutes instead of one |
| `scripts/verify-deployment.sh` | `--migrate` must refuse without permission. Logs may not contain full addresses |
| `scripts/load-test.sh` | Can test another image, and times analytics and usage |

## Files

| Part | Where |
|---|---|
| Server | `src/NestStay.Api/Modules/Saas`, `Modules/Insights/BusinessAnalytics.cs` and `AnalyticsController.cs`, `Common/Brand.cs` and `RecentErrors.cs` |
| Entities and mapping | `src/NestStay.Domain/Saas.cs`, `src/NestStay.Infrastructure/SaasModel.cs` |
| Migrations | `src/NestStay.PostgresMigrations/Migrations/20270102022730_Phase6Saas.cs`, `src/NestStay.Infrastructure/Migrations/20270102022743_Phase6Saas.cs` |
| Screens | `src/features/platform`, `account`, `insights/AnalyticsPage.tsx`, `public/Website.tsx`, `auth/TwoStepGate.tsx`, `src/ui/Chart.tsx` |
| Tests | `tests/NestStay.Tests/Phase6Platform.cs`, `src/features/phase6.test.tsx`, `e2e/phase6.spec.ts`, `e2e/platform-setup.ts` |

Existing files were changed where a limit, a module, branding or the new navigation applies:

- **Startup and shared code:** `Program.cs`, `Persistence.cs`, `Entities.cs`, `StaffPermissions.cs`, and `Access`, `MailText`, `Messaging`, `DatabaseStartup`, `Errors` and `Platform` in `Common`.
- **Server modules:** Properties, Imports, Admin, Residents, Agreements, Onboarding, Operations, Billing, PublicSite, Identity, Push, Payments and Automation, and `Files/Pdf.cs` and `StorageReport.cs`.
- **Screens:** `App`, `Shell`, `workspace`, `Login`, `Security`, `Portal`, `AdminPages`, `IntegrationsPage`, `PropertiesPage`, `PropertySetup`, `PropertySite`, and `api`, `hooks`, `format` and `checkout` in `src/lib`.

## Screenshots

In [screenshots/phase6](screenshots/phase6):

| Area | Screens |
|---|---|
| Platform | [Overview](screenshots/phase6/platform.png), [dark](screenshots/phase6/platform-dark.png), [analytics](screenshots/phase6/platform-analytics.png), [businesses](screenshots/phase6/businesses.png), [one business](screenshots/phase6/business.png) |
| Plans and money | [Plans](screenshots/phase6/plans.png), [billing](screenshots/phase6/subscription-billing.png), [offers](screenshots/phase6/offers.png) |
| Platform care | [Ticket desk](screenshots/phase6/ticket-desk.png), [announcements](screenshots/phase6/news.png), [enquiries](screenshots/phase6/enquiries.png), [system health](screenshots/phase6/system-health.png), [team](screenshots/phase6/team.png), [settings](screenshots/phase6/platform-settings.png), [audit](screenshots/phase6/platform-audit.png), [two-step verification](screenshots/phase6/two-step.png) |
| Owner's start | [Setup guide](screenshots/phase6/setup.png), [on a phone](screenshots/phase6/setup-mobile.png) |
| Owner's plan | [Subscription](screenshots/phase6/subscription.png), [on a phone](screenshots/phase6/subscription-mobile.png), [order](screenshots/phase6/order.png), [invoices](screenshots/phase6/invoices.png), [usage](screenshots/phase6/usage.png), [suspended](screenshots/phase6/suspended.png) |
| Owner's account | [Account](screenshots/phase6/account.png), [support](screenshots/phase6/support.png), [ticket](screenshots/phase6/ticket.png) |
| Branding | [Settings](screenshots/phase6/branding.png), [resident portal](screenshots/phase6/portal-brand.png), [property page](screenshots/phase6/site-brand.png) |
| Analytics | [Business](screenshots/phase6/analytics.png), [dark](screenshots/phase6/analytics-dark.png) |
| Website | [Computer](screenshots/phase6/website.png), [phone](screenshots/phase6/website-mobile.png) |

## Before releasing

1. Change the password of the hosted database, and remove its connection from `.env`. This is still open from Phase 5.
2. Back up, then release as described in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). The migrations for Phases 2 to 6 have not been applied to any hosted database by this work.
3. Create the first platform account, switch on two-step verification, and keep the recovery codes somewhere safe.
4. Decide prices and tax, then publish the plans. They are drafts without prices until you do.
5. Connect Razorpay with test keys first. Live keys are refused until you allow them in the settings.
6. Write the terms of service, privacy and refund policies before selling.
7. Commit the new files together with the removals. The staged part alone removes old screens without adding their replacements.
