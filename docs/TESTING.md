# Testing

Tests use only local, throwaway databases and refuse to run against anything else. No test contacts a real email, SMS, WhatsApp, push, payment or storage service.

```bash
npm run db:test          # PostgreSQL in memory, and a stand-in for S3
npm test                 # app unit tests
npm run test:api         # API tests in parallel groups
npm run test:e2e         # browser tests; needs Chrome
npm run test:load        # 10 to 250 users, then everybody at once on the same bed, invoice and stock
bash scripts/verify-deployment.sh    # one image: migrations, guards, backup, restore
bash scripts/verify-production.sh    # the whole server: HTTPS, isolation, release, rollback, encrypted backup
node scripts/verify-upgrade.mjs <old version>    # upgrade a filled database, go back, upgrade again
```

| To | Do this |
|---|---|
| Include the S3 case | `NESTSTAY_TEST_S3=http://127.0.0.1:59000 npm run test:api` |
| Use SQL Server | `NESTSTAY_TEST_PROVIDER=SqlServer ConnectionStrings__Default="Server=localhost;Integrated Security=true;TrustServerCertificate=true" npm run test:api` |
| Prove that no request needs two connections | `NESTSTAY_TEST_POOL=1 npm run test:api` |
| Run some API tests | `bash scripts/test-backend.sh 3 "FullyQualifiedName~Payment"` |
| Run some browser tests | `bash scripts/e2e.sh workflows` |
| Use less memory | `WORKERS=2 npm run test:e2e`. Do not run the SQL Server tests and the browser tests together on a computer with 16 GB |
| Keep OneDrive away from traces | `bash scripts/e2e.sh --output=<folder outside OneDrive>` |
| Look at the production site | `KEEP=1 bash scripts/verify-production.sh`, then https://localhost |

## What is covered

| File | Covers |
|---|---|
| `EndpointAccess.cs` | Every endpoint as every role; every module as every role; error format. **Add new endpoints to its table or it fails** |
| `Isolation.cs` | Reads and writes across workspaces, properties and residents |
| `Accounts.cs` | Sessions, two-step verification, activation, SMS, links, migration guard |
| `MoneyAndBeds.cs` | Repeated and simultaneous payments, admissions, checkouts and invoice runs |
| `ListsAndFigures.cs` | Paging, search and sorting; dashboard figures recalculated from the tables |
| `Operating.cs` | Maintenance, all automations, message queue, file storage, upgrade from the released schema |
| `Phase2Property.cs` | Property setup, floors, bulk changes, bed board, timed holds, per-property module limits, database bed safeguards |
| `Phase2Stays.cs` | Booking pipeline, simultaneous reservations, expiry, waiting list, transfers, notices, vacancy forecast, billing preferences |
| `Phase2Intake.cs` | Online registration, documents, notes, mobile change, receipts, public page, spam limits, imports, isolation of everything new |
| `Phase3Money.cs`, `Phase3Books.cs` | Billing, receipts, deposits, settlements, online payments, meters, cashbook, reconciliation, finance reports |
| `Phase4Work.cs` | Complaints, servicing, cleaning, laundry, visitor passes, attendance, leave, salaries, private tasks, retries |
| `Phase4Supplies.cs` | Meals, stock, assets, vendors, operations reports and alerts, isolation of everything new |
| `Phase5Engine.cs` | Schedules, retries, several workers, events, templates, consent, quiet hours, WhatsApp, email, signed webhooks |
| `Phase5Connections.cs` | Integrations, logs without secrets, private links, scanning, storage report, summaries, agreements, identity checks, push |
| `Phase6Platform.cs` | Platform roles, registration, trials, plan changes, subscription payments, limits under simultaneous requests, suspension, support, branding, analytics, health, announcements |
| `Phase7Money.cs` | Exact amounts for what Phase 7 corrected: unused rent, deposits, room changes, moves, cheap stock, subscriptions |
| `Phase7Security.cs` | Limits over many accounts, temporary passwords, staff lists, domains, ticket privacy |
| `Phase7Automation.cs` | Fair sending, unknown results, work after a restart, late entries, imports, files nobody confirmed |
| `MobileFirst.cs` | Residents without email: activation, one account per number, moving out, corrected numbers, existing accounts |
| `Workflows.cs`, `ResidentServices.cs`, `Phase1.cs` | Earlier workflow tests |
| `e2e/lifecycle` | One customer on the real screens: registration, plan, property, booking, online registration, bed, rent, payment, receipt, repair, room change, notice, settlement, refund |
| `e2e/workflows`, `owner`, `floor-plan` | Admission to settlement, repairs, lost connections, automations, gallery and enquiries |
| `e2e/phase2` | Setup wizard to public visit, lead to check-in, phone registration to portal login, planned move and notice, import, receipts |
| `e2e/phase6` | Website to trial, plan purchase against `e2e/bank.mjs`, support tickets, branding, suspension, support access, analytics |
| `src/features/phase6.test.tsx` | Page permissions, chart axes, plan wording, contrast, website plans, sign-up links |
| `e2e/phase5` | Autopilot, communications and preferences, integrations, agreements, identity checks, summaries, installing and offline |
| `e2e/phase4` | Complaints, servicing, meals, laundry, visitor passes, supplies and vendors, attendance and salaries, cleaning, damage at checkout |
| `e2e/phase3` | Billing, payments, meters, settlement and refund, online payment against `e2e/bank.mjs`, books and reports, accountant limits |
| `e2e/mobile-first` | Access by mobile only, from admission to portal, and a resident's own request |
| `e2e/accounts`, `session`, `portal` | Sign-up, two-step verification, reset, activation, mobile code |
| `e2e/quality` | Every screen: WCAG 2.2 AA rules, three widths, light and dark, failures, empty states, duplicate requests |

Automated accessibility checks find only some problems. Try new screens with a keyboard and a screen reader too.

Results are in [TESTING_REPORT.md](../TESTING_REPORT.md).
