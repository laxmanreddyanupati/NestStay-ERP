# NestStay Phase 2 implementation report

2027-01-01. Everything ran on local, throwaway databases. Nothing was committed, pushed or deployed, and no hosted database was contacted.

[PHASE_2_TRACKER.md](PHASE_2_TRACKER.md) has the requirement-by-requirement matrix, known limits and blocked items.

## Result

Every requirement that can be built inside this project is done and tested. Four things wait for accounts: live SMS, S3 or R2 storage, real email, and digital KYC.

| Check | Result |
|---|---|
| Backend tests, PostgreSQL | 161 passed, 0 failed, 0 skipped (125 before Phase 2) |
| Backend tests, SQL Server (Phase 2, mobile sign-in and upgrade) | 35 passed, 0 failed |
| Browser tests | 59 passed, 0 failed (47 before Phase 2) |
| Frontend unit tests | 17 passed (11 before) |
| TypeScript and production build | Passed |
| Production image: migration guard, startup, backup, restore, restart | 17 checks passed |
| Load, 10 to 100 users | 0 failed requests, 0 invoices overpaid |

## Final stabilization

### Mobile-first resident access

No step needs a resident's email address any more. The owner approves access, and the resident activates it with a code sent to their mobile number. Accounts that use email work as before. No database change was needed.

Until an SMS provider is configured, turning on mobile access is refused with an explanation. The mock works only in Development with a local database.

A flaw was found and closed on the way: an account without a password would have accepted a fixed text from the source code as its password. A test covers it, and was seen to fail with the fix removed.

### Review of the 6,538 staged changes

6,523 are generated files: installed packages, build output, compiled pages, logs and test output. The other 15 are source files:

| Files | Finding |
|---|---|
| 4 screen files | Moved into `src/features/properties` |
| 11 old files in `src`: `api.ts`, `specs.ts`, 5 screens and 4 style sheets | Replaced by `src/lib`, `src/ui`, `src/styles` and `src/features` |

Another 22 source files are removed but not staged: 18 old API files, 3 empty templates and an old load test.

How it was checked:

- All 70 routes in the old API exist in the new one.
- No image, configuration file or migration is missing.
- A copy holding only what a commit would contain was built from nothing, backend and frontend, with no errors.

### Secrets and database safety

- No password, key or hosted address is in the files to be committed or anywhere in the git history. `.env` and database dumps are ignored and were never committed.
- `dotnet ef` could have migrated a hosted database named in the environment. It is now refused, like startup.
- A development API on a hosted database now starts with a warning.
- `public/residence/sheet.b64` is a damaged image that nothing uses, and would have been published with the site. It is now ignored by git. The file was not deleted.

## What was added

| Area | Result for the owner |
|---|---|
| Property setup | A guided wizard, bulk creation and changes with a preview, and a page of figures for each property |
| Bed board | Every bed with its status, filters and the actions that apply to it |
| Bookings | One pipeline from enquiry to check-in, as a list or a board, with holds, advances, a waiting list and a conversion report |
| Public page | A website for each property that takes questions, visits and booking requests |
| Registration | People fill in their own details and documents by link or QR code. Staff check and approve |
| Moves and notices | Cost shown before a move, moves planned for a later day, notices with dates, and a vacancy calendar |
| Import | Properties, floors, rooms, beds, residents and opening balances from Excel or CSV |
| Automations | Nine more. Reservation expiry and planned moves always run; the rest are off until turned on |

## Database

One migration for each provider, `Phase2Operations`. It adds 14 tables and new columns and indexes, and drops nothing. [DATABASE_DESIGN.md](DATABASE_DESIGN.md) explains each table and the two things it fills in from existing data.

## API

The API now has 188 operations. [API_SPECIFICATION.md](API_SPECIFICATION.md) explains the new ones, [docs/API.md](docs/API.md) lists all by role, and [docs/openapi.json](docs/openapi.json) has every field.

## Performance

Production image with 2 CPUs and 1 GB, PostgreSQL with the same, on one computer. Data: 4,000 residents, 14,400 invoices and 16,104 records in 8 workspaces. Each stage ran for 15 seconds.

| Users | Requests a second | Median | p95 | p99 | Failed |
|---:|---:|---:|---:|---:|---:|
| 10 | 9.7 | 18 ms | 90 ms | 175 ms | 0 of 132 |
| 25 | 20.6 | 13 ms | 60 ms | 66 ms | 0 of 315 |
| 50 | 41.0 | 13 ms | 61 ms | 67 ms | 0 of 665 |
| 100 | 79.6 | 12 ms | 59 ms | 64 ms | 0 of 1,335 |

p95 for the new screens at 100 users: bed board 19 ms, booking board 18 ms, vacancies 15 ms, resident profile 15 ms, bookings list 13 ms. The first stage includes warm-up. These figures compare one version with another; they do not predict production capacity.

After stabilization, three more runs at 100 users gave a p95 of 63, 91 and 238 ms, with no failed requests. OneDrive was syncing at the time, and the code behind these requests had not changed.

## Security

| Risk | How it was checked |
|---|---|
| Wrong role | Every endpoint called as 12 kinds of user |
| Another workspace, or an unassigned property | Every new read and write tried from outside, and the data compared before and after |
| Private data on public pages | Planted names, phones, notes, room numbers and deposits searched for in the response |
| Stolen or reused links | Wrong, replaced, expired, finished and cancelled links refused. Only hashes are stored |
| Dangerous files | Wrong content, types, sizes, workbooks and spreadsheet formulas refused or made harmless |
| Spam | Hidden field, minimum time, limits per address and phone |

Uploads are not scanned for viruses, and rate limits are counted per API instance. Both were already listed in [docs/SECURITY.md](docs/SECURITY.md).

## Problems found and fixed on the way

- Parallel requests for a sign-in code could each send a message. Counting now happens under the workspace lock.
- In the setup wizard, a list that loaded late could clear what had been typed.
- Verifying one document could close the dialog open for another.
- A public page without photos showed a stock building. It now shows a plain header, so nobody mistakes it for the property.

## Existing tests that changed

None was removed or loosened.

| Test | Change |
|---|---|
| `EndpointAccess` | New endpoints added to the table |
| `DashboardFiguresMatchTheDatabase` | Expects 11 alerts instead of 9, and checks the two new ones |
| `AllAutomationsRunOncePerWindow…` | Includes the nine new automations |
| `Isolation` | Rejecting a document now sends the reason it requires |
| `UpgradingAReleasedDatabaseKeepsItsData` | Also checks the filled-in history |
| `e2e/quality` | Covers the new screens, dialogs and public pages |

## Changed files

| Where | New | Changed |
|---|---|---|
| `src/NestStay.Domain` | `Stays`, `Bookings`, `Onboarding`, `Imports` | `Entities`, `BedManagement`, `PropertyPhoto`, `PropertyMembership`, `Automation` |
| `src/NestStay.Infrastructure`, `src/NestStay.PostgresMigrations` | `Phase2Operations` migrations | `Persistence`, model snapshots |
| `src/NestStay.Api/Common` | `Tokens` | `Access`, `DatabaseStartup` |
| `src/NestStay.Api/Modules` | `Bookings/`, `Onboarding/`, `Imports/`, `PublicSite/`; in `Properties`: `BedInventory`, `PropertySetupService`, `BulkService`, `BedBoardService`; in `Residents`: `MoveService`, `MovesController`, `ResidentAccessService`, `DocumentKinds` | Services and controllers in `Properties`, `Residents`, `Operations`, `Insights`, `Automation`, `Billing`, `Identity`, `Admin` |
| `src/features` | `bookings/`, `onboarding/`, `stays/`, `imports/`, `properties/PropertySetup`, `residents/Profile`, `public/PropertySite`, `JoinPage`, `ReceiptsPage`, `phase2.test` | `properties/`, `residents/`, `operations/`, `portal/`, `admin/`, `public/EnquiryPage` |
| `src/app`, `src/ui`, `src/lib`, `src/styles` | `ui/Qr` | `App`, `workspace`, `ui/index`, `lib/api`, `app.css` |
| Tests and scripts | `Phase2Property`, `Phase2Stays`, `Phase2Intake`, `e2e/phase2` | As listed above, `performance/`, `scripts/load-test.sh`, `scripts/verify-deployment.sh` |

One package was added: ClosedXML 0.105.0 (MIT), to read and write Excel files.

## Screenshots

In [screenshots/phase2](screenshots/phase2):

| Desktop | Phone and dark |
|---|---|
| [Public page](screenshots/phase2/public-site.png) | [Public page, phone](screenshots/phase2/public-site-mobile.png), [dark](screenshots/phase2/public-site-dark.png) |
| [Setup wizard](screenshots/phase2/setup-wizard-rooms.png) | [Registration, phone](screenshots/phase2/registration-mobile.png) |
| [Bed board](screenshots/phase2/bed-board.png) | [Bed board, phone](screenshots/phase2/bed-board-mobile.png), [dark](screenshots/phase2/bed-board-dark.png) |
| [Booking board](screenshots/phase2/booking-board.png), [details](screenshots/phase2/booking-details.png), [report](screenshots/phase2/booking-report.png) | |
| [Registration link](screenshots/phase2/registration-invite.png), [checked in](screenshots/phase2/registration-checked-in.png) | |
| [Transfer](screenshots/phase2/transfer-preview.png), [vacancies](screenshots/phase2/vacancy-forecast.png) | [Vacancies, phone](screenshots/phase2/vacancies-mobile.png) |
| [Import](screenshots/phase2/import-check.png) | |
| [Admission with mobile login](screenshots/phase2/mobile-admission.png) | [Resident sign-in, phone](screenshots/phase2/mobile-sign-in.png) |

## Before releasing

1. Back up the database, then follow [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). The migration has not been applied to any hosted database.
2. Commit the new files together with the removals. The staged part alone removes old screens without adding their replacements, which are still untracked.
