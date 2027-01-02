# NestStay testing report

The newest phase comes first. Earlier sections describe their own time, and later phases closed most of what they list as open.

## Phase 7, 2027-01-02, release 7.0.0

| Check | Command | Result |
|---|---|---|
| Backend, PostgreSQL with S3 | `NESTSTAY_TEST_S3=http://127.0.0.1:59000 npm run test:api` | 278 passed, 0 failed, 0 skipped |
| The same with one database connection | `NESTSTAY_TEST_POOL=1` added | 278 passed, 0 failed, 0 skipped |
| Backend, SQL Server with S3 | `NESTSTAY_TEST_PROVIDER=SqlServer` added | 278 passed, 0 failed, 0 skipped |
| Browser | `WORKERS=3 npm run test:e2e` | 108 passed, 0 failed, 0 skipped |
| Frontend | `npm test`, type check, production build | 46 passed, no errors, build passed |
| The whole production server | `bash scripts/verify-production.sh` | 19 checks passed |
| One production image | `bash scripts/verify-deployment.sh` | 17 checks passed |
| Upgrade from Phase 6, back, and again | `node scripts/verify-upgrade.mjs <phase 6>` | PostgreSQL 6 checks and SQL Server 5 checks passed. All 114 tables kept their rows |
| Production build in Chrome | By hand, with the content security policy on | About 63 pages, exports, offline page and a stored PDF without an error |
| 10 to 250 people at once | `npm run test:load` | 0 failed requests: [PERFORMANCE_REPORT.md](PERFORMANCE_REPORT.md) |
| Packages with known weaknesses | `npm audit`, `dotnet list package --vulnerable` | None |

The first complete browser run on the final code had 105 passes and 3 timeouts, because the computer went to sleep during it. The result above is a second complete run without an interruption.

**Tests that changed because the product changed.** None was loosened.

| Test | Change |
|---|---|
| `e2e/phase3`, two in `e2e/quality` | A window with typed text now asks before it closes. The tests answer that question, and one checks both answers |
| `e2e/workflows` | The older enquiry form now refuses an answer in under two seconds, as a robot would give. The test waits like a person |

**The customer's whole stay** is one browser test, `e2e/lifecycle.spec.ts`: registration, plan, property, booking, online registration, bed, rent, payment, receipt, repair, room change, notice, settlement and refund, with exact amounts.

## Phase 6, 2027-01-02

| Check | Command | Result |
|---|---|---|
| Backend, PostgreSQL | `NESTSTAY_TEST_S3=http://127.0.0.1:59000 bash scripts/test-backend.sh 7` | 249 passed, 0 failed, 0 skipped |
| Backend, SQL Server | The same script with `NESTSTAY_TEST_PROVIDER=SqlServer` | 249 passed, 0 failed, 0 skipped |
| Browser | `WORKERS=3 bash scripts/e2e.sh` | 107 passed, 0 failed |
| Frontend | `npm test`, type check, production build | 42 passed, build passed |
| Production image | `bash scripts/verify-deployment.sh` | 17 checks passed |
| Load | Phase 5 and Phase 6 in turn, 100 users | 0 failed requests, no measurable difference |

[PHASE_6_IMPLEMENTATION_REPORT.md](PHASE_6_IMPLEMENTATION_REPORT.md) has the details and the measurements.

## Phase 2, 2027-01-01

| Check | Command | Result |
|---|---|---|
| Backend, PostgreSQL | `NESTSTAY_TEST_S3=http://127.0.0.1:59000 bash scripts/test-backend.sh 8` | 161 passed, 0 failed, 0 skipped |
| Backend, SQL Server | The same script with `NESTSTAY_TEST_PROVIDER=SqlServer`, Phase 2, mobile sign-in and upgrade tests | 35 passed, 0 failed |
| Browser | `WORKERS=4 bash scripts/e2e.sh` | 59 passed, 0 failed (47 before Phase 2) |
| Frontend | `npm test`, `npm run build` | 17 passed, build passed |
| Production image | `bash scripts/verify-deployment.sh` | 17 checks passed |
| Load | `SECONDS_PER_STAGE=15 bash scripts/load-test.sh` | 0 failed requests; p95 59 to 238 ms at 100 users over four runs |

[PHASE_2_IMPLEMENTATION_REPORT.md](PHASE_2_IMPLEMENTATION_REPORT.md) has the measurements and what each test covers. The deployment rehearsal that Phase 1 could not finish is included above and passed.

On a computer that syncs this folder with OneDrive, add `--output=<a folder outside OneDrive>` to the browser command. OneDrive can lock a trace file and fail a test that passed.

# Phase 1 verification report

Verification date: 2027-01-01 (Asia/Kolkata)

This report reflects actual local runs. No commit, push, deploy, hosted database, or customer data was used.

## Completion matrix

| Requirement | Implementation status | Verification evidence | Test result | Remaining blockers |
|---|---|---|---|---|
| Service-layer organization and module boundaries | DONE | `src/NestStay.Api/Modules/*`; thin-controller and endpoint-access tests | Backend suite passed | None |
| Standard API responses, exceptions, validation and logging | DONE | `ErrorHandler`, `ApiException`, correlation IDs, structured request logging | Error-shape and full suite passed | None |
| Authentication, authorization, tenant isolation and session security | DONE | JWT sessions, hashed rotating refresh tokens, role matrix, tenant filters and workspace locks | Full backend and browser suites passed | None |
| Account takeover prevention | DONE | Cross-tenant normalized email checks for admission/activation; durable single-use sign-up challenge | `ABorrowedEmailNeverReachesAnotherAccount`, activation regression and sign-up concurrency tests passed | None |
| Existing API and business workflows | DONE | Backend workflow tests plus browser admission, billing, maintenance, storage, automation and public enquiry paths | 125 backend + 47 browser passed | None |
| Luxury UI design system across existing pages | DONE | Shared tokens/styles and `src/ui`; quality suite covers every workspace/resident screen | Browser quality suite passed at desktop/tablet/mobile widths | None |
| Reusable forms, tables, dialogs, buttons, filters and navigation | DONE | `src/ui`, `DataTable`, `Form`, `Remote`, shared navigation | Browser quality and workflow suites passed | None |
| Responsive desktop/tablet/mobile behavior | DONE | Playwright width matrix and captured screens | 47 browser tests passed; no overflow assertions failed | None |
| Light/dark/accessibility/loading/error/empty states | DONE | Quality specs and shared loading/error/empty components | Browser quality suite passed | Automated accessibility is not a substitute for a manual screen-reader review |
| Broken buttons, incomplete forms and disconnected APIs | DONE | All browser workflow specs and API calls exercised | 47 browser tests passed | None found |
| Owner, staff and resident login workflows | DONE | Sign-in, temporary password, resident activation and every staff-role browser specs | Passed | None |
| Resident OTP infrastructure and provider abstraction | DONE / LIVE PROVIDER BLOCKED | `ISmsSender`, mock provider, Twilio request/withdrawal tests, resident OTP browser flow | Local mock and fake Twilio tests passed | Real Twilio SMS blocked: credentials/account unavailable |
| MFA, password reset, refresh tokens, revocation and deactivation | DONE | MFA setup/recovery, reset-link one-time use, refresh rotation, logout, password-change and disabled-account tests | Passed | None |
| Role and permission verification | DONE | Endpoint matrix calls every route as anonymous, platform, owner, all staff roles and resident | Passed | None |
| Dashboard statistics against database records | DONE | Action Center and dashboard figures recomputed from database records | Passed | None |
| Alerts, property filtering, financial summaries and analytics | DONE | Action Center/property-filter/report browser and backend tests | Passed | None |
| Dashboard loading and request deduplication | DONE | Shared resource cache and quality request-count test | Passed | None |
| Server-side pagination, search, sorting and filtering | DONE | `ListsAndFigures.cs`, `DataTable`, list API tests | Passed | None |
| EF Core query optimization and indexes | DONE | Additive Phase 1 indexes plus query/list and load evidence | Passed; load p95 stayed below 78 ms in this local run | Production-scale capacity still needs environment-specific sizing |
| Transactions, payment idempotency and concurrent bed allocation | DONE | `MoneyAndBeds.cs`, lost-reply browser payment test, workspace exclusive lock | Passed | None |
| Isolated local PostgreSQL development/testing | DONE | `postgres-test` on 127.0.0.1:55432; per-test databases | 125 passed | None |
| Prevent unintended production migrations | DONE | Hosted-looking connection refusal and `MayMigrate` tests | Refusal/no mutation passed | Full Docker rehearsal was interrupted by local Docker daemon outage |
| Resident documents, room images, maintenance photos and receipts | DONE | File round-trip, authorization, private download and browser gallery/maintenance tests | Passed | None |
| Persistent local and private S3-compatible storage | DONE / LIVE S3 BLOCKED | Local persistence and Adobe S3Mock round-trip (`NESTSTAY_TEST_S3=http://127.0.0.1:59000`) | 3 storage-provider cases passed | Real S3/R2 credentials/account unavailable |
| File validation, tenant ownership and secure downloads | DONE | MIME/JPEG/PDF checks, path traversal, private download and cross-tenant file tests | Passed | None |
| Background jobs, scheduling, queues, retries, idempotency and history | DONE | Automation scheduler, run claim, delivery retry and execution history tests | Passed | None |
| Four Phase 1 automations | DONE | Automation definitions and `AllAutomationsRunOncePerWindowWithOwnerPreferences` | Passed | None |
| Maintenance assignment, escalation and resolution tracking | DONE | Assignment, escalation, photo, resolution/reopen and browser workflow tests | Passed | None |
| Automation on isolated data | DONE | Every backend test owns a disposable database; browser stack uses a disposable database | Passed | None |
| Browser failures/skips | DONE | Repaired confirmed-signup flow, mail races, development fixture setup and resident notice repeat; local S3 skip removed | 47 passed; backend 0 skipped | None in local suite |
| Admission, bed allocation, billing, payments, receipts, transfers, checkout and deposits | DONE | `MoneyAndBeds.cs`, `Workflows.cs`, owner and workflow browser specs | Passed | None |
| Backend/frontend/TypeScript/build checks | DONE | Commands below | 125/125, 11/11, typecheck/build passed | None |
| Security, tenant, storage and automation checks | DONE | Hardening, isolation, endpoint, storage and automation test groups | Passed | None |
| 10/25/50/100 concurrent users | DONE | Synthetic k6 against `neststay-api:local` and disposable PostgreSQL | All checks 100%; p95 78/55/55/51 ms; 0 overpaid invoices | Local container results are not a production capacity guarantee |
| Docker deployment, migrations and backup restoration | PARTIAL | API image built; migration refusal passed; 32-table `pg_dump`/`pg_restore` completed | Image/load passed; restored-table counts matched | Local Docker engine became unavailable while completing the final restored-container restart check |
| Generated/sensitive repository hygiene | PARTIAL | `.gitignore`/`.dockerignore` exclude `.env`, dumps, build output, dependencies and test output; `.env` is not tracked | No history rewritten; existing staged generated-file removals preserved | Existing dirty/staged worktree from prior implementation still needs owner review before commit |
| Architecture/API/security/testing/deployment documentation | DONE | `ARCHITECTURE.md`, `docs/API.md`, `docs/SECURITY.md`, `docs/TESTING.md`, `docs/DEPLOYMENT.md`, this report | Updated with current contracts/evidence | None |
| Implementation tracker evidence | DONE | `IMPLEMENTATION_TRACKER.md` | Updated requirement-by-requirement | Phase 1 release remains blocked only by external/live-service and Docker-environment items above |

## Commands and results

Backend, isolated PostgreSQL and local S3-compatible storage:

```text
dotnet build tests/NestStay.Tests/NestStay.Tests.csproj -c Release --no-restore
dotnet test tests/NestStay.Tests/NestStay.Tests.csproj -c Release --no-build
  Passed: 125  Failed: 0  Skipped: 0
```

Frontend:

```text
npm test                         2 files, 11 tests passed
npm run typecheck                passed
npm run build                    passed
```

Browser:

```text
npx playwright test --workers=3
  47 passed (2.3m)
```

The browser run used local PostgreSQL, local file storage, a local mailbox server, and a Vite development server for development-only demo fixtures. Screenshots and traces are in `test-results/` and the committed Phase 1 captures are in `screenshots/phase1/` and `screenshots/resident-services/`.

Load measurements from `performance/results/{10,25,50,100}.json`:

| Users | Requests/s | Median | p95 | p99 | Failed checks |
|---:|---:|---:|---:|---:|---:|
| 10 | 8.8 | 18 ms | 78 ms | 177 ms | 0 / 169 |
| 25 | 21.3 | 14 ms | 55 ms | 81 ms | 0 / 443 |
| 50 | 43.1 | 13 ms | 55 ms | 63 ms | 0 / 926 |
| 100 | 82.6 | 12 ms | 51 ms | 59 ms | 0 / 1,823 |

## Modified implementation areas

- Authentication: `AccountService`, `AuthController`, `OtpService`, `SessionService`, `Login.tsx`, signup challenge migrations.
- Reliability/security: `AfterCommit`, `Transactional`, resident admission/activation ownership checks, document/photo/maintenance storage rollback and quotas, dashboard and billing fixes.
- Frontend/test infrastructure: `Login.tsx`, browser signup helpers/specs, resident-service repeat-state assertion, shared UI remains the source of reusable components.
- Documentation: `ARCHITECTURE.md`, `IMPLEMENTATION_TRACKER.md`, `TESTING_REPORT.md`, `docs/API.md`, `docs/SECURITY.md`, `docs/TESTING.md`.

## Genuine blockers

1. Live Twilio SMS is not configured. The abstraction and fake-provider regression are complete; real delivery cannot be verified without a Twilio account and credentials.
2. Live S3/R2 is not configured. The private S3-compatible adapter and local S3Mock tests are complete; live bucket permissions and persistence cannot be verified without an account and credentials.
3. The local Docker engine stopped responding during the final restored-container restart check. The API image was built, the load run passed, migration refusal passed, and the PostgreSQL backup restored with matching table counts, but deployment readiness is not marked fully verified until that final check can be rerun.

Phase 1 is therefore not declared fully released. Internally implemented and testable requirements above are complete; only the explicitly external or unavailable-environment checks remain blocked.
