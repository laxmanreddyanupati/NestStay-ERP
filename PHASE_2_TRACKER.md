# NestStay Phase 2 tracker

Updated 2027-01-01. "Done" means the screen, API, rules, storage, permissions and tests all work locally. Nothing was committed, pushed or deployed.

Tests named below are in `tests/NestStay.Tests` (backend) and `e2e` (browser). "Screens" is `e2e/quality.spec.ts`, which checks accessibility, three widths, dark mode, failures and empty states.

| § | Requirement and acceptance criteria | Status | Evidence |
|---|---|---|---|
| 3 | **Property profile**: contact, address, policies, amenities, food, billing preferences, logo, manager. Partial saves keep other fields; bad values are refused | Done | `APropertyIsSetUpStepByStepAndPublishedOnlyWhenReady`, `RentFollowsThePropertysBillingPreferences` |
| 3 | **Setup wizard** with progress and validation, resumable | Done | `phase2`: wizard |
| 3 | **Staff permissions per property**: limits apply to reading and writing | Done, see limit 3 | `StaffCanBeLimitedToSomeModulesAtEachProperty` |
| 3 | **Occupancy and financial summary** per property | Done | `TheBedBoardCountsEveryStatusAndFilters` |
| 4 | **Floors**: name, archive, restore, occupancy | Done | `FloorsHaveNamesAndOccupancy` |
| 4 | **Rooms**: name, sharing, cooling, deposit, condition, amenities, photos, unique numbers | Done | Bulk and board tests, Phase 1 gallery tests |
| 4 | **Beds**: label, own price, block, timed hold, history, future availability | Done | `TheBedBoard…`, `ATimedReservationFreesTheBedByItself` |
| 4 | **Bed board**: six statuses, all filters, quick actions | Done | `phase2`: planned move; Screens |
| 4 | **Concurrency**: one winner when many want a bed, enforced by the database too | Done | `ManyBookingsNeverShareABed`, `OneBedNeverHoldsTwoPeople`, `TheDatabaseItselfRefusesOverlappingStays` |
| 5 | **Bulk changes**: preview, validation, confirmation, one transaction, audit, safe to repeat | Done | `BulkChangesDoExactlyWhatThePreviewShowedOnce` |
| 6 | **Booking pipeline**: all stages, contact log, visits, holds, advances, reasons, duplicates, board and table | Done | `ABookingMovesFromEnquiryToCheckIn`; `phase2`: lead |
| 6 | **Waiting list and conversion report** | Done | `TheWaitingListIsToldOnceWhenABedSuits`, booking test |
| 6 | **Follow-ups in the Action Center** and automations | Done | `ALapsedReservationReturnsToFollowUp` |
| 7 | **Public property page**: own address, photos, rooms, availability, questions, visit, booking, WhatsApp | Done | `phase2`: wizard; Screens |
| 7 | **Nothing private is public**; rate limits and spam protection | Done | `ThePublicSiteShowsOnlyWhatIsMeantToBePublic`, `WebsiteRequestsBecomeLeadsAndSpamDoesNot`, `PublicFormsAreRateLimited` |
| 8 | **Registration by link or QR**: all stages, changes, rejection, expiry, no reuse | Done | `SomeoneRegistersOnlineAndMovesIn`, `RegistrationLinksExpireAreReplacedAndStayInTheirWorkspace`; `phase2`: phone |
| 9 | **Documents**: configurable kinds, checks, reasons, resubmission, history, private files | Done | `OwnersDecideWhichDocumentsAreNeeded`, registration test |
| 9 | **Digital KYC** | Not enabled | No provider. Nothing pretends to verify identity |
| 10 | **Resident profile** in tabs, resident ID, stays, payments, requests, agreement, restricted notes | Done | `ResidentNotesAndProfilesRespectWhoIsAsking`; `phase2`: lead |
| 11 | **Portal access** only after approval, no duplicate or foreign accounts, deactivation | Done | `phase2`: phone; Phase 1 account tests |
| 11 | **Mobile-first access**: no email needed anywhere; the first code activates the account; one number, one account; existing email access unchanged | Done, live SMS blocked | `MobileFirst.cs` (7 tests), `e2e/mobile-first` |
| 11 | **Mobile number change** proved by a code | Done | `ResidentsProveANewMobileNumberBeforeItCounts` |
| 11 | **Receipts for former residents**, revocable | Done | `FormerResidentsReachOnlyTheirOwnReceipts`; `phase2`: receipts |
| 12 | **Transfers**: requested or planned, preview, date, approval, atomic move, history, money untouched | Done | `TransfersArePreviewedScheduledAndRecorded`; `phase2`: planned move |
| 13 | **Notices**: approve, reject, extend, cancel, withdraw | Done | `NoticesFeedTheVacancyForecast…`, `ResidentsWithdrawAPendingNoticeThemselves` |
| 13 | **Vacancy forecast** for 7, 15, 30 and 60 days, with calendar. An occupied bed is never offered early | Done | Same test; `phase2`: planned move |
| 14 | **Imports**: templates, matching, preview, errors, report, history, no overwriting, no repeats | Done | `AWholeBusinessIsImportedInOrderAndNeverTwice`, `ImportFilesAreCheckedAndColumnsCanBeMatchedByHand`; `phase2`: import |
| 15 | **Automations**: nine added, with retries, one run per window, isolation and history | Done | `AllAutomationsRunOncePerWindowWithOwnerPreferences`, expiry, move and waiting list tests |
| 16 | **Design**: existing tokens, every width, dark mode, loading, empty and error states | Done | Screens, every new page and main dialog |
| 17 | **API**: roles, validation, errors, audit, OpenAPI | Done | `EveryEndpointEnforcesItsDeclaredRoles`, `ApiDocumentationListsEveryEndpoint`, `ErrorsShareOneShape` |
| 17 | **Isolation** of workspaces and properties for everything new | Done | `Phase2DataStaysInsideItsWorkspaceAndProperty` |
| 18 | **Additive migration** for both databases, with history filled in | Done | `UpgradingAReleasedDatabaseKeepsItsData`, `verify-deployment.sh` |
| 19 | **Performance** | Done | `scripts/load-test.sh`, see the report |
| 20, 21 | **Testing and documentation** | Done | [PHASE_2_IMPLEMENTATION_REPORT.md](PHASE_2_IMPLEMENTATION_REPORT.md) |

## Known limits

1. Mobile sign-in needs an SMS provider. Until one is configured, turning it on is refused with an explanation, and an email address is the only way in. Residents are not told by SMS when access is given; staff tell them.
2. Registration links are emailed when email is set up. They are not sent by SMS or WhatsApp; staff share the link or QR code.
3. Limits per property cover record modules such as visitors or bookings. A manager's access to rooms and residents at an assigned property cannot be narrowed.
4. Residents who were here before Phase 2 show their current bed from their joining date. Their earlier moves were never stored with dates.
5. An import takes up to 3,000 rows and runs while you wait.

## Blocked by accounts or credentials

| Item | Ready | Needed |
|---|---|---|
| SMS codes through Twilio, which mobile-first access depends on | Provider and tests with a stand-in. The mock works only in Development with a local database | Account and keys |
| Files in S3 or R2 | Provider and tests with a local stand-in | Bucket and keys |
| Real email | Provider and tests with a local mailbox | Resend key and sender |
| Digital KYC | Manual verification | A chosen provider and contract |
