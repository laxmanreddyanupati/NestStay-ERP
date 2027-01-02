# NestStay Phase 3 tracker

Updated 2027-01-01. "Done" means the screen, API, rules, storage, permissions and tests all work locally. Nothing was committed, pushed or deployed.

Backend tests are in `tests/NestStay.Tests/Phase3Money.cs` and `Phase3Books.cs`, browser tests in `e2e/phase3.spec.ts`. "Screens" is `e2e/quality.spec.ts`, which checks accessibility, widths, dark mode, failures and empty states.

| § | Requirement | Status | Evidence |
|---|---|---|---|
| 1 | Calendar and joining-date billing; monthly, weekly and daily plans; due dates | Done | `TheScheduledRunBillsWeeklyAndJoiningDatePlans` |
| 1 | Part months on joining, leaving and changing room | Done, set per property | `ARoomChangeMovesTheRestOfTheMonthToTheNewRent`, `ACheckoutIsSettledApprovedAndPaidOnce` |
| 1 | Services, discounts, late fees, earlier dues, advances | Done | `RentIsPreviewedWithServicesAndDiscountsThenBilledOnce`, `InvoicesAreCreditedCancelledAndChargedLateOnTheRecord` |
| 1 | Bulk preview and confirmation; no duplicates on retry | Done | Same tests; browser: rent |
| 1 | Cancellation and credit notes with history | Done | `InvoicesAreCreditedCancelledAndChargedLateOnTheRecord` |
| 2 | Cash, UPI, bank, card, online; part, full and advance payments; several invoices | Done | `PaymentsAreSharedBetweenInvoicesAndNeverCountedTwice`; browser: rent |
| 2 | Receipts with PDF, reversal by the owner, duplicate references | Done | Same; browser: rent, accountant |
| 3 | Resident ledger and statement (PDF, Excel, CSV) | Done | `FinishedEntriesCannotBeRewritten`; browser: rent |
| 4 | Deposits: collect, deduct, use for dues, refund with approval, liability | Done | `DepositsStayApartAndAreReturnedOnce` |
| 5 | Settlement: preview, approval, completion, statement, one refund | Done | `ACheckoutIsSettledApprovedAndPaidOnce`; browser: checkout |
| 6 | Meters, readings, photos, sharing equally or by days, bulk billing, common areas | Done | `ElectricityIsSharedByDaysAndBilledOnce`; browser: meters |
| 7 | Income, expenses, approval, recurring, bills, cashbook | Done | `ExpensesNeedApprovalRepeatAndReachTheCashbook`; browser: books |
| 8 | Online payments: orders, checkout, signature checks, webhooks, refunds, follow-up | Done against a stand-in | `AnOnlinePaymentCountsOnlyWhenTheProviderConfirmsIt`, `PaymentMessagesAreTrustedOnlyWithAValidSignature`, `AnOnlineRefundIsSentOnceAndFollowedToTheEnd`; browser: online |
| 8 | Razorpay test mode and live mode | **Blocked** | No Razorpay keys in the project |
| 9 | Statement import with preview, matching, duplicates, failed and unmatched lists, corrections | Done | `ABankStatementIsMatchedToWhatWasRecorded`; browser: books |
| 10 | 13 reports and the resident statement; filters, paging, Excel, PDF and CSV | Done | `ReportsAreAddedUpFromTheRecords`; browser: books opens every report |
| 11 | Automations with retries, history and owner settings; Action Center | Done, email blocked | `MoneyAutomationsWriteOnceAndEmailWhenAsked`, `AllAutomationsRunOncePerWindow…` |
| 12 | Owner screens and resident portal | Done | Browser tests; Screens |
| 13 | Isolation, roles, audit, secrets, server-side amounts | Done | `MoneyPagesStayInsideOneWorkspaceAndProperty`, `EveryEndpointEnforcesItsDeclaredRoles`, `PaymentKeysAreKeptSecretAndLiveKeysAreRefusedInDevelopment` |

## Known limits

1. At checkout, a part month is charged in full unless the owner switches on "Credit unused days at checkout" for that property.
2. Late fees are added only when the owner sets one and switches on the Late fees automation.
3. An online receipt cannot be reversed by hand. It is returned through a refund.
4. Importing a bank statement is for the owner. Accountants can match the lines.
5. The older quick payment, checkout and electricity screens still work beside the new ones. Electricity recorded on the older screen is not billed by the new meters.

## Blocked

| Item | Needed |
|---|---|
| Razorpay test and live payments | A Razorpay account, its keys, and a public address for the webhook |
| Real email for receipts, reminders and reports | Resend key and a verified sender |
| SMS, S3 or R2 storage, digital KYC | Accounts, unchanged since Phase 2 |
