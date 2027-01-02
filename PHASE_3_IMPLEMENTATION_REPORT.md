# NestStay Phase 3 implementation report

2027-01-01. Everything ran on local, throwaway databases. Nothing was committed, pushed or deployed. No hosted database was contacted, and no real payment or refund was made.

[PHASE_3_TRACKER.md](PHASE_3_TRACKER.md) lists each requirement with its test, the known limits and the blocked items.

## Result

Everything that can be built inside this project is done and tested. Razorpay has never been called: no keys were available, so online payment was tested against a stand-in that answers the same calls.

| Check | Result |
|---|---|
| Backend tests, PostgreSQL (full) | 184 passed, 0 failed (161 before Phase 3) |
| Backend tests, SQL Server (Phases 2 and 3, sign-in, upgrade) | 61 passed, 0 failed (35 before) |
| Browser tests | 72 tests, all passing. See the note below (59 before) |
| Frontend unit tests | 21 passed (17 before) |
| TypeScript and production build | Passed |
| Production image: migration, startup, backup, restore | 17 checks passed |
| Load, 50 and 100 users | 0 failed requests, 0 invoices overpaid |

The full browser run had 70 passes and 1 timeout. The timeout was a new check that scanned nine finance pages within one minute. It was split into two checks, and both passed when run on their own. The full browser run was not repeated afterwards.

## What was added

| Area | Result |
|---|---|
| Billing | Rent by month, week or day, on calendar or joining dates. The owner previews every invoice before issuing |
| Payments | One payment can cover several invoices. What is left over becomes an advance for the next invoice |
| Accounts | Each resident's charges, payments, credits and deposit in one place, with a statement |
| Deposits and refunds | Deductions, use for dues, and refunds that the owner approves first |
| Settlements | The final account is worked out, approved, then completed. Only then is the bed freed |
| Electricity | Meters for a room, a bed, a property or a common area, shared equally or by days stayed |
| Books | Income, expenses with approval, recurring expenses, bill files and a cashbook |
| Online payments | Residents pay from the portal. Keys are entered by the owner and stored encrypted |
| Reconciliation | Bank statements are imported and matched to recorded payments |
| Reports | 13 reports with filters, paging, PDF, Excel and CSV |
| Automations | Nine more: late fees, reminders, receipts, refund and failed-payment alerts, daily and monthly summaries |

## How money is kept correct

- Payments, deposit entries and issued invoices are never edited or deleted. A mistake is corrected by an opposite entry with a reason.
- An online payment counts only after its signature is checked and the provider confirms the amount, or a signed message from the provider says so. What the browser reports is never enough.
- Money changes for a workspace happen one at a time. Unique indexes also refuse duplicate invoices, receipts, refunds, readings and provider messages.
- Deposits are a liability. They appear in the cashbook, never in revenue or profit.
- Live payment keys are refused in development.

## Problems found and fixed by the tests

- Several simultaneous requests could each send the same online refund. Only one can now.
- A resident who changed the amount after a failed online attempt was refused. They can now try again.
- The existing dashboard had stopped counting rent paid from deposits during this work. Its figures are as they were.

## Database

One additive migration for each provider, `Phase3Finance`, with 14 new tables. It drops nothing. [DATABASE_DESIGN.md](DATABASE_DESIGN.md) lists the tables and what is filled in from existing data.

The usual `dotnet ef` tool could not be used: its manifest is marked as coming from another computer, and that protection was left alone. The migrations were generated with the same Entity Framework design library, and tested by upgrading a released database that holds data.

## Performance

Production image with 2 CPUs and 1 GB, PostgreSQL with the same. 4,000 residents, 14,400 invoices, 16,104 records. 15 seconds a stage.

| Users | Requests a second | Median | p95 | p99 | Failed |
|---:|---:|---:|---:|---:|---:|
| 50 | 39.3 | 19 ms | 100 ms | 202 ms | 0 of 662 |
| 100 | 78.8 | 16 ms | 79 ms | 133 ms | 0 of 1,315 |

At 100 users the finance screens had a p95 between 36 and 49 ms. The Action Center is the slowest at 240 ms. These figures compare versions; they do not predict production capacity.

## Existing tests that changed

None was removed or loosened.

| Test | Change |
|---|---|
| `EndpointAccess` | New endpoints added. File uploads are sent as forms |
| `AllAutomationsRunOncePerWindow…` | Includes the nine new automations |
| `Phase1.cs` | One setup line, for the new tables |
| `e2e/quality` | Covers the new screens, dialogs and tabs |

## Razorpay documentation used

[Checkout steps](https://razorpay.com/docs/payments/payment-gateway/web-integration/standard/integration-steps), [capture](https://razorpay.com/docs/api/payments/capture), [payments of an order](https://razorpay.com/docs/us/api/orders/fetch-payments), [validating webhooks](https://razorpay.com/docs/webhooks/validate-test), [webhook practices](https://razorpay.com/docs/webhooks/best-practices), [repeat-safe refunds](https://razorpay.com/docs/api/refunds/normal-refunds-idempotent), [fetch a refund](https://razorpay.com/docs/us/api/refunds/fetch-with-id).

## Screenshots

In [screenshots/phase3](screenshots/phase3):

| Owner | Resident, phone and dark |
|---|---|
| [Finance overview](screenshots/phase3/overview.png) | [Overview, phone](screenshots/phase3/overview-mobile.png) |
| [Billing](screenshots/phase3/billing.png), [account](screenshots/phase3/account.png) | [Resident payment](screenshots/phase3/resident-pay.png), [phone](screenshots/phase3/resident-pay-mobile.png) |
| [Deposit](screenshots/phase3/deposit.png), [settlement](screenshots/phase3/settlement.png), [refunds](screenshots/phase3/refunds.png) | [Resident electricity](screenshots/phase3/resident-electricity.png) |
| [Electricity](screenshots/phase3/electricity.png), [cashbook](screenshots/phase3/cashbook.png) | [Meters, phone](screenshots/phase3/meters-mobile.png) |
| [Reconciliation](screenshots/phase3/reconciliation.png), [reports](screenshots/phase3/reports.png), [online payment settings](screenshots/phase3/gateway.png) | [Reports, dark](screenshots/phase3/reports-dark.png) |

## Before releasing

1. Change the password of the hosted database, and remove its connection from `.env`.
2. Back up, then apply `Phase3Finance` as described in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). It has not been applied to any hosted database.
3. Try online payment with Razorpay test keys before entering live ones.
4. Commit the new files together with the removals. The staged part alone removes old screens without adding their replacements.
