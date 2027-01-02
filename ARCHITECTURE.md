# NestStay architecture

A modular monolith: one ASP.NET Core 10 API, one React and TypeScript app, one relational database. PostgreSQL is used in production; SQL Server is also supported.

## API

```
src/NestStay.Domain            Entities and staff permissions
src/NestStay.Application       ITenantContext
src/NestStay.Infrastructure    DbContext, workspace lock, file storage, SQL Server migrations
src/NestStay.PostgresMigrations
src/NestStay.Api
  Program.cs                   Composition only
  Common/                      Errors, paging, access rules, transactions, startup, mail and SMS
  Files/                       File checks, storage, PDF
  Modules/
    Identity                   Sign-in, sessions, two-step verification, mobile codes, activation
    Properties                 Properties, setup, floors, rooms, beds, bulk changes, bed board, photos
    Residents                  Admission to settlement, moves, notices, vacancies, documents, resident portal
    Bookings                   Enquiry pipeline, bed holds, advances, waiting list, conversion report
    Onboarding                 Registration links, the applicant's form, review, check-in
    PublicSite                 Published property pages and their forms
    Imports                    Excel and CSV files: reading, checking, importing
    Billing                    Invoices, payments, deposits, receipts
    Operations                 Records, maintenance, public enquiries
    Insights                   Dashboard, action center, daily summary
    Automation                 Scheduler, automations, events, templates, message queue, integrations
    Payments                   Online payments and their webhooks
    Agreements                 Rental agreements, identity checks, points for outside providers
    Push                       Devices that may be notified
    Admin                      Staff accounts, audit, platform
```

Controllers map HTTP to services and hold no rules or queries. A test fails if a controller takes the `DbContext` or an action has no access rule. Services refuse with `ApiException`, which becomes the standard error response.

### Changing data

`[Transactional]` runs an action in one transaction, under a lock on the caller's workspace, and writes the audit entry in the same commit. The lock makes "check, then save" safe: writes in one workspace queue briefly, and workspaces never wait for each other. Code with its own transaction, including automations, uses `BeginExclusive` for the same lock.

Beds have three guards: one active resident, one hold and one open `Occupancy` per bed, each a unique index. `BedInventory` is the only code that changes them.

`ConflictRetry` reruns an action after a deadlock or duplicate. Unique indexes are the last guard: one active resident per bed, one invoice per resident per month, one payment per idempotency key.

*Why not serializable isolation?* It was used before. Under load the database refused unrelated workspaces whose transactions overlapped, and users saw false conflicts.

### Reading data

`DbContext` filters limit every query to the workspace, and staff to their properties. Lists build one query from `ListQuery` and page it in the database.

### Records

Eighteen simple modules share the `Records` table, with their fields as JSON. `RecordCatalog` defines each module's fields and status steps. `SearchText` holds the searchable values. Money, residents, beds and maintenance tracking have their own tables.

Bookings, transfers and move-outs are still records, so lists, search, exports and permissions work as before. What needs types or dates has its own table beside the record (`BookingDetail`, `TransferDetail`), and `RecordEvent` keeps their history. `RecordService` passes every change to `BookingService` or `MoveService`, so the general endpoint and the dedicated ones cannot disagree.

### Holds that end

A hold past its `ExpiresAt` is invisible through the query filter, so the bed is free for everyone at that moment. The `reservation-expiry` job only tidies up: it removes the row, writes the history and returns the booking to follow-up.

### People without an account

Applicants, former residents and visitors have no tenant. Their link or web address is matched to one row, and the work then runs in `WorkspaceScopes.For(tenant)`, where the normal filters apply. Nothing they send chooses the workspace.

### Resident accounts

`MobileAccounts` makes and converts accounts that sign in by mobile. They have no email or password, and their user name is built from the number, so the database's unique index allows one per number in any workspace. `EmailRule` still requires a unique email address for everyone else.

### Files

`FileStore` puts bytes in the configured provider and gives back a key, or leaves them in the row when the provider is the database. Each row knows where its own bytes are, so files stored under an earlier provider still open.

### Automation

`AutomationScheduler` wakes every five minutes. For each enabled automation it claims the current window (month, day or quarter hour) through a unique index, so each window runs once even with several instances. The work and its success marker commit together. Failures retry after 5 and 10 minutes, three attempts in all, and then wait for a person. A setting covers the workspace or one property, in its own time zone.

`EventNotices` looks for new invoices, payments, complaints and so on after they are committed, and `ProcessedEvent` stops a second announcement. `CommunicationService` applies the template and the person's preferences, and writes one `NotificationDelivery` for each channel. `DeliveryService` sends them, five attempts each, checks consent again first, and starts the second channel when the first fails. Because sending happens later, no provider can undo a payment.

To add a channel, implement it in `MessageProviders`.

Automations are off until the owner turns them on. The two marked `Always` (reservation expiry and scheduled moves) need no setting and run for any workspace that has work waiting.

To add an automation: add a definition and a case in `AutomationService`.

### The platform

Code for running NestStay as a business is in `Modules/Saas`.

| Part | Does |
|---|---|
| `PlanCatalog` | Names the modules and extras, and says which endpoint belongs to which module. Add a new module here |
| `EntitlementService` | The only place that decides what a workspace may do |
| `WorkspaceGate` | Runs before every action: two-step verification and permissions for platform accounts, then suspended, read-only and plan checks for workspaces. `[AlwaysOpen]` marks what a closed workspace still needs |
| `SubscriptionService`, `SubscriptionBilling` | Plan changes and dates; invoices, payments and refunds. They share the payment gateway code with rent, and no tables or keys |
| `PlatformPass` | Runs with the automation worker: renewals, unfinished payments, announcements, usage and tickets. A failure for one business does not stop the others |
| `PlatformBusinesses`, `PlatformAnalytics`, `PlatformHealth` | The platform's own screens. Only these look across workspaces |

To limit something new, count it under the workspace lock with `EntitlementService`. Do not check plan names in other code.

## App

```
src/lib        API client, formatting, hooks
src/ui         Shared components: buttons, fields, forms, table, dialogs, states
src/app        Session, shell, navigation, workspace context
src/features   One folder per area
src/styles     Design tokens and all shared styles
```

- Screens use `DataTable` for lists, `Form` for every save and `Remote` for loading, failure and retry.
- `Form` gives each opened form one idempotency key, so pressing Save again after a lost reply cannot record something twice.
- Nothing polls. Screens refresh after a save, and when someone returns to the tab after a minute away.
- `src/app/workspace.ts` lists every page and who sees it. The server still decides what each role may do.
- Colours come only from the tokens at the top of `app.css`, for both themes.

## Schema changes

Add a migration for **both** providers. Do not edit one that has been released.

```bash
Database__Provider=PostgreSQL dotnet ef migrations add Name -p src/NestStay.PostgresMigrations -s src/NestStay.Api
Database__Provider=SqlServer ConnectionStrings__Default="Server=localhost;Database=x;Integrated Security=true" dotnet ef migrations add Name -p src/NestStay.Infrastructure -s src/NestStay.Api
```

Only a local database is migrated automatically. See [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md).

## Phase 1 security and integration notes

- Owner sign-up uses a durable, hashed `SignupChallenge` when mail is configured. The challenge is single-use, expires after 30 minutes, and is consumed atomically before the owner and tenant are created. The local no-mail path remains available for isolated development and tests.
- `AfterCommit` runs mail and other provider work after the database transaction and workspace lock have been released. A provider failure therefore does not roll back an already committed admission, payment, or maintenance record.
- Resident admission and activation check normalized email ownership across all tenants. File downloads always pass through tenant/role authorization before `FileStore` reads a private database, local, or S3-compatible object.
- OTP uses `ISmsSender`; local development uses `MockSmsSender`, while Twilio is a configured provider. S3 uses `IFileStorage` with a private, path-style-compatible client. Live Twilio/S3 credentials were unavailable during Phase 1 verification and are documented as external blockers.
- Database startup refuses pending migrations for hosted-looking connections unless `Database__AutoMigrate=true` or `--migrate` is explicit. The Docker load image was built and exercised only with disposable local databases.

## Phase 1 verification snapshot

The final isolated verification run recorded 125/125 backend tests, 11/11 frontend unit tests, a successful TypeScript check and production build, and 47/47 browser tests. The browser suite covered desktop/mobile layouts, light/dark themes, accessibility checks, empty/error/loading states and the admission-to-settlement, maintenance, storage, automation and public-enquiry workflows. Load stages at 10/25/50/100 users all had zero failed checks; see `TESTING_REPORT.md` for exact measurements.
