# NestStay Phase 6 tracker

Updated 2027-01-02. "Done" means the screen, API, rules, storage, permissions and tests all work locally. **No outside service was contacted**, so nothing here shows that a live integration works. Nothing was committed, pushed or deployed, and no hosted database was touched.

Backend tests are in `tests/NestStay.Tests/Phase6Platform.cs` unless named otherwise, browser tests in `e2e/phase6.spec.ts`. "Screens" is `e2e/quality.spec.ts`, which checks accessibility, three widths and dark mode on every new screen.

| § | Requirement | Status | Evidence |
|---|---|---|---|
| 2 | Platform portal, separate from hostel roles | Done | `EveryEndpointEnforcesItsDeclaredRoles`, `PlatformAccountsNeedTwoStepVerificationAndReachOnlyWhatTheyWereGiven` |
| 2 | Customer records only with the owner's permission, audited | Done | `ACustomersRecordsAreSeenOnlyWithTheirPermission`; browser: support access |
| 3 | Business accounts, approval, verification, suspension, reactivation, archive, history | Done | `ApprovalIsAskedForOnlyWhenThePlatformWantsIt`, `ASuspendedBusinessKeepsItsRecordsAndReachesItsAccount`; browser: suspension |
| 3 | Isolation across modules, jobs, files and reports | Done | `Isolation.cs`, `EndpointAccess.cs`, and the tests for each part below |
| 4 | Registration, contact check, trial, setup guide that can be resumed | Done | `ANewBusinessStartsItsTrialAtOnceAndFinishesSetupInItsOwnTime`; browser: website to dashboard |
| 5 | Plans with prices, limits, modules and custom plans. Customers keep their terms | Done. Prices are yours to enter | `AChangedPlanAppliesToACustomerOnlyAfterTheyAcceptIt`; browser: plan on sale |
| 6 | Renewal, upgrade, downgrade, cancellation, grace, expiry, reminders | Done | `UpgradesCreditTheUnusedPart…`, `APlanThatIsNotRenewedGetsDaysOfGrace…`, `ACancelledPlanRunsToItsEnd…`, `AnEndedTrialKeepsEveryRecord…` |
| 7 | Invoices, payments, receipts, codes, credit, refunds, revenue report | Done / LIVE BLOCKED | `ASubscriptionPaymentIsRecordedOnceAndNeverTouchesRent`, `CodesCreditsAndRefundsAddUp`, `ABankTransferIsRecordedByHandAndOnlyOnce`; browser: purchase |
| 8 | One entitlement service, enforced by the API, safe under simultaneous requests | Done | `RequestsSentTogetherCannotPassAPlansLimits`, `AModuleOutsideThePlanCanBeReadButNotUsed` |
| 9 | Usage against limits, warnings | Done | `MessagesAndFilesStopAtThePlansAllowance`, `OwnersHearAboutALimitBeforeTheyReachItAndOnlyOnce` |
| 10 | Own name, logo and colours on portal, property pages, documents and emails | Done. The logo is not drawn in PDFs | `ABrandIsReadableSafeAndSeenOnlyByItsOwnResidents`; browser: brand |
| 10 | Own domain | Prepared only. No DNS is changed | The same test |
| 11 | Business analytics, comparisons, forecasts marked, Excel and PDF, monthly email | Done | `BusinessAnalyticsAgreeWithTheRecords`; browser: analytics |
| 12 | Platform analytics with written definitions, without rent | Done | `PlatformFiguresCountSubscriptionsAndNeverRent`; browser: purchase |
| 13 | Support tickets, notes, files, targets, escalation, rating | Done | `ATicketGoesFromOpenToClosedAndStaysWithItsOwner`; browser: ticket |
| 14 | System health and retries, without secrets | Done. Backup status needs your backup job | `TheHealthPageTellsWhatWorksAndNoSecrets` |
| 15 | Announcements by business, plan or all, with dates | Done | `AnAnnouncementReachesEachChosenOwnerOnce` |
| 16 | Referrals and promo codes, limits, misuse checks | Done. Rewards stay off | `ReferralsAreCountedOnceAndNotForOneself`, `CodesCreditsAndRefundsAddUp` |
| 17 | Public website, demo requests, plans from records | Done | `TheWebsiteShowsPublishedPlansAndTakesEnquiries`; browser: website, demo request |
| 18 | Permissions, enforced two-step verification, sign-out of a business, no impersonation | Done | The first two rows, and `Hardening.cs` |
| 19 | Design, phone, dark mode, accessibility | Done | Screens |
| 20 | Additive migrations, indexes, audit, paging | Done | See [DATABASE_DESIGN.md](DATABASE_DESIGN.md) |
| 21 | Full regression | Done | Backend 249, browser 107 and frontend 42 passed, and 17 checks of the production image. See [the report](PHASE_6_IMPLEMENTATION_REPORT.md) |

## Known limits

1. Renewals, reminders, expiry and announcements happen only while the API is awake, and are checked every five minutes.
2. Owners pay each renewal themselves. There are no automatic card charges.
3. NestStay makes no backups. The health page shows what your backup job reports.
4. A logo is not counted in the storage figure and is not drawn in PDF files.
5. A customer's domain is recorded and confirmed by a person. Serving it needs work at your host.
6. Usage figures on the platform side are refreshed hourly. Limits are always checked against the live records.
7. Request counts and recent errors on the health page start again when the server restarts, and cover one server.
8. Terms of service, privacy and refund policies are not written.

## Blocked

| Item | Needed |
|---|---|
| Live subscription payments | Your own Razorpay account, keys, webhook secret, and a public address for the API |
| Prices and tax | Your decision, and your accountant's |
| Referral rewards | Approved business rules |
| Customer domains | DNS and certificates at your host |
| Email, WhatsApp, SMS, storage | As in [PHASE_5_TRACKER.md](PHASE_5_TRACKER.md) |
| Backup status | A backup job that writes its time to a file |
