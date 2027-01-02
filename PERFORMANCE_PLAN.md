# NestStay ERP performance and scalability plan

> Superseded by [IMPLEMENTATION_TRACKER.md](IMPLEMENTATION_TRACKER.md). Kept for history.

## Goal and safety boundary

Improve local performance and verify behavior for 1, 5, 10, 15, 25, 50, and 100 concurrent synthetic users. Use only disposable local SQL/PostgreSQL data and local API/frontend services. Do not stress Render/Neon production, deploy, purchase infrastructure, push code, or change production records.

## Phase 1: establish a reproducible baseline

- Add a k6 harness with separate auth, dashboard/read mix, and concurrency-correctness scenarios.
- Run each requested VU level locally with fixed duration, warm-up, and teardown.
- Capture p50/p95/p99, throughput, status/error rates, expected 409 conflicts, API process CPU/RSS, database CPU/RSS/connections, and response payload sizes.
- Add an API request-count/browser trace scenario to quantify initial owner/staff/resident requests.
- Record current login/dashboard timings as the before baseline; do not claim Render capacity from local measurements.

## Phase 2: frontend request reduction

Critical files: `src/api.ts`, `src/main.tsx`, `src/PropertyMedia.tsx`, `src/StaffAccess.tsx`, `src/StaffWorkspace.tsx`.

- Add short-lived GET caching and in-flight request coalescing, keyed by path/query and tenant session.
- Invalidate only affected keys after mutations.
- Remove duplicate `auth/me` loading by passing the already-loaded identity through the app flow.
- Replace unconditional full-snapshot polling with mutation-triggered refresh plus a small, visibility-aware overview refresh.
- Load resident documents only on the Documents page.
- Reuse cached property photos/menu/amenities rather than fetching them twice.
- Lazy-load large screens (floor plan, staff workspace/access, resident services, media/gallery) with a Suspense fallback.
- Add browser assertions for initial request count and duplicate endpoint calls.

## Phase 3: API and EF Core optimization

Critical files: `src/NestStay.Api/DashboardController.cs`, `OperationsController.cs`, `AuthController.cs`, `Program.cs`, `Persistence.cs`, and both migration trees.

- Replace dashboard `AsSingleQuery()` nested room/resident/hold loading with split/batched projections.
- Move rent/invoice totals to database-side aggregates and use `AsNoTracking()` for read-only projections.
- Remove redundant `Include` calls from projection-only queries.
- Add bounded pagination/filtering for residents, rooms, invoices, payments, ledger, and operational records while preserving existing default UI behavior.
- Add indexes for operational module/status/date, resident status/date, payments by invoice/date, refresh-token lookup, and audit/report filters in SQL Server and PostgreSQL migrations.
- Cache session-version validation briefly with explicit invalidation on logout/password/session changes; measure the security trade-off.
- Move production migrations toward a controlled migration job or add safe startup coordination without changing local development behavior.

## Phase 4: correctness under concurrency

- Make payment creation atomic against the invoice balance, with a defined conflict response and an idempotency key for retry safety.
- Preserve existing serializable bed/allocation transactions and unique tenant-scoped constraints; add higher-concurrency tests proving one winner per bed.
- Add payment race tests proving accepted payments never exceed the invoice amount and retries do not duplicate a committed payment.
- Verify tenant isolation for all optimized/cache paths; never share cached data across users or tenants.

## Phase 5: verification and reporting

- Run the complete .NET regression suite against disposable local PostgreSQL and the supported local SQL Server workflow where available.
- Run React build and browser regression tests at desktop and mobile sizes.
- Run k6 at all seven requested levels, then rerun after each optimization batch.
- Report actual before/after measurements, maximum verified local capacity, bottleneck evidence, and limitations. Clearly separate local capacity from unverified Render capacity.
- Leave uncommitted changes local for user review; do not push or deploy.

## Acceptance criteria

- No production endpoint is used by load tests.
- No tenant-isolation regression or duplicate payment/bed allocation occurs.
- Initial authenticated loading makes only the intended requests.
- Dashboard p95, throughput, error rate, CPU/RSS, and database connection behavior are measured before and after.
- Complete regression tests and k6 result artifacts are available for review.
