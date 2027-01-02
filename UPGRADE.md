# Enterprise upgrade progress

> Superseded by [IMPLEMENTATION_TRACKER.md](IMPLEMENTATION_TRACKER.md). Kept for history.

This records the initial source audit and subsequent implementation increments, not certification of production readiness. Changes remain local until deployment approval. Later increment sections supersede the initial baseline below.

## Initial audit evidence

| Area | Status and evidence | Remaining work |
| --- | --- | --- |
| Identity | Login, refresh rotation, recovery and resident activation controllers exist | Verify lockout accounting, activation lifecycle and session revocation |
| Authorization | Tenant query filters and resident ownership checks exist | Property assignments and dedicated staff permissions are missing |
| Owner dashboard | Database-backed occupancy, collections and balances exist | Historical trends, expenses and accounting reconciliation |
| Floor plan | Graphical beds, filters, room customization and bed lifecycle implemented | Buildings, configured lifts and stairs, reservation expiry |
| Properties and admissions | CRUD, resident allocation, transfers and checkout exist | Admission wizard, private documents, agreement acceptance |
| Billing | Invoices, payments, deposit ledger and unique monthly invoice constraint exist | Proration, adjustments, reversals and durable scheduled generation |
| Resident portal | Dedicated controller and self-service workflows exist | Complete module-by-module permission and mobile verification |
| Operations | Shared operational records support multiple modules | Typed workflows, assignments, reporting and financial integration need audit |
| Public website and booking | No dedicated public property controller found | Approved public data model, website and enquiry conversion |
| Super admin | Role appears in authorization attributes | Dedicated platform management and subscription controls |
| Integrations | Email recovery provider code exists | Actual delivery verification, payment gateway and WhatsApp configuration |
| Database | Both provider migrations, tenant filters, unique bed allocation and invoice constraints | Cross-provider regression suite and backup/restore rehearsal |
| QA | xUnit and Playwright suites exist | Vitest, React Testing Library, complete role and workflow coverage |

## Execution order

1. Establish audit and verification baseline. Complete owner dashboard admission and checkout counts and label schematic layouts accurately.
2. Implement property membership and permission policies, then dedicated role dashboards. Test cross-property access before exposing new staff roles.
3. Complete admission, resident account lifecycle and private document storage with an explicitly configured durable storage provider.
4. Extend billing, deposit settlement, electricity and reconciliation with typed transaction history and idempotent operations.
5. Replace incomplete shared operational forms with complete food, housekeeping, maintenance, laundry, visitors, staff and inventory workflows.
6. Add public property publishing, enquiries, reservations and amenity scheduling.
7. Implement platform administration, durable notifications, reporting and exports.
8. Run provider compatibility, concurrency, isolation, accessibility and responsive checks. Prepare screenshots and deployment evidence.

## Initial permission boundary

Owner, Manager and SuperAdmin can enter management controllers. Individual room and maintenance mutations further restrict access to Owner and SuperAdmin. Residents use a separate ownership-scoped controller. Managers now require explicit property assignments. Accountant, Receptionist, Security, Housekeeping, Kitchen and Maintenance dashboards remain unimplemented.

## Property authorization increment

Implemented PropertyMembership with a unique tenant/user/property index and foreign keys. Additive PropertyStaffAccess migrations exist for PostgreSQL and SQL Server. No production migration has been applied.

Manager queries now scope properties, rooms, residents, invoices, payments, deposits, operational records, bed holds and bed history to assigned properties. Existing managers receive no assignments automatically. Owners must assign properties before those accounts can access property records. Resident-linked operational records inherit the resident's current property. Propertyless operational records are hidden from managers, and managers cannot create them. A future explicit property field is required for shared property operations.

Owners can open Manager property access from Overview quick access, create a manager account and save property assignments. New managers must change their temporary password before accessing management endpoints. Assignments are checked on database queries, so revocation does not wait for JWT expiry. Assignment changes and account creation are audited.

API additions are GET and POST /api/staff-access and PUT /api/staff-access/{id}/properties. These endpoints require Owner or SuperAdmin and are tenant-scoped. The PUT body is an array of distinct active property IDs. POST accepts name, email and temporaryPassword. Identity hashes the password. Passwords are not included in responses or audit entries.

The first regression run exposed a JWT role-claim mapping bug in TenantContext. The corrected implementation reads ClaimTypes.Role with the original role claim as fallback. All 19 PostgreSQL integration tests passed after the correction, including manager provisioning, mandatory password change, property isolation, dashboard scoping and immediate access revocation with an existing session. Frontend production and backend Release builds passed. SQL Server migration generation succeeded, but SQL Server runtime compatibility is still pending. Test output is in test-results/phase1.log and test-results/phase1-build.log.

Phase 1 remains in progress. This increment covers manager property access, not the complete requested staff role matrix. Do not label the full enterprise upgrade complete.

The Playwright manager workflow passed in Chrome against a disposable PostgreSQL database. It verifies owner sign-in, manager creation, property assignment, manager sign-in, required password change and exclusion of owner access controls from the manager workspace. Output is in test-results/staff-browser.log. An initial test failure was caused by filling the previous screen during asynchronous sign-out. The test now waits for the login heading. Both disposable test containers were stopped and removed after verification.

The following staff-role increment supersedes the earlier pending-work statements about role permissions, operational property scope and SQL Server runtime testing.

## Staff-role and operational property increment

Implemented Accountant, Receptionist, SecurityStaff, HousekeepingStaff, KitchenManager and MaintenanceStaff permissions and dedicated staff workspaces. Owners can provision staff, assign properties and disable access. Staff must change temporary passwords before accessing work endpoints. Module permissions are enforced by the API; shared notices are read-only for department staff and restricted to published records. Accountants also have a rent-payment recording screen.

Operational records now have an optional PropertyId with an index and foreign key. Additive OperationalPropertyScope migrations exist for both providers and backfill resident-linked records from their room property. Department staff create records only for assigned properties. Existing propertyless records remain restricted through resident scope where available. No production migration has been applied.

Saved verification evidence from the implementation run: all 25 integration tests passed on PostgreSQL (test-results/roles-pg.log) and SQL Server (test-results/roles-sql.log). These include six department-role cases covering allowed modules, denied writes, property and tenant isolation, forced password changes, and disabled-account access and refresh rejection. The frontend production build passed (test-results/roles-build.log). These checks do not certify the complete enterprise upgrade or every module's business workflow.

On resumption, all seven Chrome browser cases reported success against a fresh disposable PostgreSQL database: owner provisioning of a manager and each of the six department workspaces. Department cases cover temporary-password replacement, assigned-property access, record creation, status updates and persistence after reload. Evidence: test-results/resumed-browser.log. The first attempt was interrupted because the local VITE_API_URL incorrectly included /api; the rerun used http://localhost:5050. The local API was stopped and the disposable database container removed after the cases finished.

The browser runner lingered during shutdown after reporting all seven cases successful and was manually interrupted. A clean runner exit was therefore not verified; investigate teardown before relying on this invocation in CI.

Next work is the admission and resident lifecycle audit, followed by private document storage using an explicitly configured durable provider. Detailed operational workflows and the broader upgrade execution order remain outstanding.

## First increment

GET /api/dashboard now includes todaysAdmissions using the Indian calendar date and upcomingCheckouts for active residents expected to leave between today and seven days from today, inclusive. The owner dashboard displays both values. These queries inherit tenant filters. No migration is required for this increment.

The graphical plan explicitly identifies itself as a generated schematic rather than a measured building drawing.

## Deployment preparation

Do not push, deploy, change production data or provision paid resources without explicit approval. Preserve existing Render and Neon configuration and secrets.

Before an approved release, take and verify a database backup, generate and review SQL for both providers, rehearse migration against a restored isolated database, and record the current deployed commit. Apply additive migrations before enabling dependent application features. Verify authentication, tenant isolation, admission, allocation and receipts after deployment. Roll back application code to the recorded commit when schema remains compatible. Restore data only through an explicitly reviewed recovery procedure because restoration can discard transactions created after the backup.

External payment and messaging capabilities remain unverified. Live charges must stay disabled. Private uploads require durable storage and access controls before becoming available.

## Resident admission increment

Implemented a three-step admission wizard in the Residents module. The flow separates personal details, room/bed allocation and billing, then final verification/agreement acceptance. It uses the existing admission API and bed availability checks, supports optional resident portal access, photograph URL capture and emergency/institution details, and displays a review before submission. No Night Attendance or Resident Leave Requests functionality was added. Frontend production and backend solution builds passed after this increment. Secure binary document uploads and durable agreement storage remain pending because a configured storage provider is not present; the current flow does not claim those capabilities.

## Financial management increment

Added dedicated Dues follow-up and Security deposit register screens. Dues follow-up derives live invoice balances, ranks collection priorities, shows invoice/payment totals and links to the existing verified payment workflow. Deposit register separates active resident deposits from rent collections and shows deductions, held liabilities and recorded refunds using existing checkout and ledger fields. Existing resident payment receipt PDF generation remains available. Frontend production and backend solution builds passed after this increment. Full reconciliation exports, automated reminders and richer branded invoice PDFs remain outstanding.

## Maintenance and electricity increment

Added an interactive maintenance complaint board with Open, Assigned, In Progress, Resolved and Reopened columns. Status changes persist through the existing secured records API and provide accessible action buttons. Added a meter-reading manager with room selection, previous/current validation, unit calculation, configurable rate, calculated charge and recent-reading history. Frontend production and backend solution builds passed after this increment. Shared-meter distribution and direct invoice integration remain outstanding.

## Reports and automation increment

Added a database-backed Daily Summary screen showing occupancy, admissions, checkouts, collections, dues, complaints and resident totals, plus property-wise occupancy comparison and actionable alerts. Added CSV export and branded PDF download for the daily summary. Notifications remain in-app only; external email/WhatsApp reminders are not claimed without a configured and verified provider. Frontend production and backend solution builds passed after this increment.

## Public booking and Super Admin increment

Added privacy-safe public APIs: `GET /api/public/properties/{slug}` exposes only published property, room type, pricing and availability information; `POST /api/public/properties/{slug}/enquiries` creates a tenant-scoped booking enquiry without exposing resident data. Added `GET /api/super-admin/overview`, restricted to the SuperAdmin role, with tenant, property, resident and user platform statistics. Backend and frontend builds passed. The existing integration test command could not run because no local SQL Server connection was configured; no test failure was caused by these changes.

## Hostel operations increment

Extended the operational record catalog with parcel registration, incident management, food ratings, vendor management and amenities management. Added navigation, typed fields, status workflows and property-scoped persistence through the existing secured records API. Security staff can access parcels and incidents; managers can access all new operational modules. Existing housekeeping, laundry and inventory workflows remain available. Frontend production and backend solution builds passed after this increment. Dedicated parcel notifications, handover verification codes, supplier invoices and amenity booking schedules remain outstanding.

## Resident document management increment

Added database-backed `ResidentDocument` storage compatible with PostgreSQL and SQL Server. Documents are tenant-scoped and private; no public file URLs or Render filesystem storage are used. Supported document types are Photo, Identity, Agreement, Admission and Supporting. Uploads accept only JPG, PNG and PDF files up to 10 MB. The API records uploader, upload date, file metadata, verification status, verification notes, verifier, replacement relationship and current-version state. Uploading a replacement retires the previous current document while preserving its history. Private list/download endpoints enforce management authorization or resident ownership, and verification is restricted to Owner, Manager and SuperAdmin. Additive `ResidentDocuments` migrations were generated for the SQL Server infrastructure project and PostgreSQL migrations project.

Verification: frontend production build and backend solution build passed with zero errors. The existing integration suite was executed but all 26 tests were blocked before application execution because no local SQL Server connection string was configured (`Supply local SQL Server connection`). No Neon or production database was contacted. Document API integration tests and browser coverage remain pending until an isolated local database is available.

## Document UI and content-validation increment

Added a Documents step to the admission wizard. The wizard creates the resident first, then uploads selected photo, identity, agreement, admission and supporting files through the private document API with per-file progress, filename display, retry-safe upload continuation and 10 MB client-side validation. Backend uploads now validate file signatures for PDF, PNG and JPEG rather than trusting only the MIME declaration. Frontend and backend production builds passed. Resident profile document-panel integration and document-specific automated tests remain pending; no module is marked fully complete until those tests run against isolated databases.

## Document completion and isolated test verification increment

Added the resident profile Documents panel with private preview/download, upload, verification, rejection, notes, current-version and replacement-history display. Added configurable tenant and resident quotas enforced inside a serializable upload transaction; historical versions count toward usage. Docker Desktop `desktop-linux` access was confirmed with isolated PostgreSQL on port 55439 and SQL Server on port 1433. The full existing integration suite ran against both providers: PostgreSQL 25 passed / 1 failed and SQL Server 25 passed / 1 failed. The single failure was the existing `Workflows.Stay` invoice-count assertion when the full class shared accumulated state; the same test passed in isolation against PostgreSQL. Frontend and backend Release-equivalent builds passed. Dedicated document integration and Playwright tests remain to be added; no production database or Neon connection was used.

## Expanded document validation and browser coverage increment

Extended `ResidentDocumentsPrivateLifecycle` with invalid PDF-content rejection and oversized-file rejection. The updated test passed against isolated PostgreSQL (1/1) and SQL Server (1/1). Added `e2e/documents.spec.ts` covering owner navigation to the private resident Documents panel and upload control visibility; Playwright discovery lists the test successfully. Full browser execution requires the local API and seeded database to be running alongside Vite. The complete integration suite is still not reported as passing because the serialized batch exceeds the available execution window.
