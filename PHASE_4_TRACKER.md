# NestStay Phase 4 tracker

Updated 2027-01-01. "Done" means the screen, API, rules, storage, permissions and tests all work locally. Nothing was committed, pushed or deployed.

Backend tests are in `tests/NestStay.Tests/Phase4Work.cs` and `Phase4Supplies.cs`, browser tests in `e2e/phase4.spec.ts`. "Screens" is `e2e/quality.spec.ts`, which checks accessibility, widths, dark mode, failures and empty states.

| § | Requirement | Status | Evidence |
|---|---|---|---|
| 1 | Complaints: categories, photos, room, bed and asset, priority, deadlines | Done | `ComplaintsGoToSomebodyWhoCanAndAreClosedByTheResident`; browser: complaint |
| 1 | Automatic and manual assignment, by skill, property and availability | Done, switched on under Automations | Same |
| 1 | Internal notes, costs, before and after photos, history | Done | Same |
| 1 | Confirmation, rating, reopening, escalation, closing | Done | Same; `LateComplaintsReachTheManagerAndSilentOnesAreClosed` |
| 2 | Servicing schedules, checklists, photos, approval, costs, history | Done | `ServicingIsCreatedWhenDueAndNeedsItsChecklistPhotoAndApproval`; browser: equipment |
| 2 | Warranty and service contract reminders, overdue alerts | Done | `EveryOperationsAlertOpensAListWithThoseRecords` |
| 3 | Menus, meal plans, answers, deadlines, guests, attendance, QR code | Done | `MealsAreAnsweredCountedCookedAndServedOnce`; browser: meals |
| 3 | Estimates, recipes, ingredients, waste, cost for each resident | Done | Same; `ResidentsAreAskedAboutMealsBeforeTheDeadline` |
| 4 | Housekeeping: schedules, checklists, calendar, photos, approval, supplies, missed tasks | Done | `CleaningRepeatsFromThePropertysOwnPlan`; browser: cleaning |
| 5 | Laundry steps, pieces, prices, problems, charge on the invoice | Done | `LaundryIsCountedChargedOnceAndReturned`; browser: laundry |
| 6 | Staff records, shifts, attendance, leave, salaries, performance | Done | `StaffHaveShiftsAttendanceLeaveAndOneSalaryAMonth`; browser: attendance |
| 7 | Visitor announcement, approval, QR pass, gate check, overstay | Done | `AVisitorPassWorksOnceAndOnlyInItsTime`; browser: visitor pass |
| 8 | Stock: purchases, use, losses, counts, transfers, expiry, low stock | Done | `StockMovesOnceAndNeverBelowZero`; browser: supplies |
| 9 | Assets: register, moves, damage, repairs, retirement, inspections, charges in the settlement | Done | `AssetsKeepTheirHistoryAndDamageReachesTheSettlement`, `AnEarlierRegisterEntryBecomesAnAsset`; browser: equipment, damage |
| 10 | Vendors: properties, agreements, work orders, bills, payments, ratings | Done | `VendorsAreOrderedBilledAndPaidOnce`; browser: supplies |
| 11 | One list of all work, tied to the Action Center | Done | `TasksArePrivateToTheirPersonAndHandedOutTogether`, `EveryOperationsAlertOpensAListWithThoseRecords` |
| 12 | Resident requests, meals, laundry, visitors, ratings | Done | Browser: complaint, meals, laundry, visitor pass |
| 13 | 13 automations with retries, history and owner settings | Done | `AFailedOperationsRunIsRetriedWithoutDoingAnythingTwice`, `AllAutomationsRunOncePerWindow…` |
| 14 | 17 reports from stored records, with filters and files | Done | `EveryOperationsReportAddsUpStoredRecords` |
| 15 | Owner, staff and resident screens, phone and dark | Done | Browser tests; Screens |
| 16 | Additive database changes, no money counted twice | Done | `UpgradingAReleasedDatabaseKeepsItsData`; the "Once" tests above |
| 17 | Isolation between workspaces and properties, roles | Done | `OperationsStayInsideTheirWorkspaceAndProperty`, `EveryEndpointEnforcesItsDeclaredRoles` |

## Known limits

1. Meal counts are estimates from past attendance. They improve as the kitchen records who came.
2. The app reminds about servicing. It does not replace inspections by a qualified person, such as for lifts, gas and fire equipment.
3. Staff attendance is shown beside the salary and never changes it. This is a register, not a payroll system.
4. The camera can read QR codes only in browsers with that feature, such as Chrome on Android. Elsewhere the code is typed, or read by a handheld scanner. The camera itself was not tested, because the test browser has none.
5. Automations are off until the owner turns them on. This includes assigning complaints.
6. Entries in the earlier inventory register stay where they are. Each can be turned into an asset, and is then archived.

## Blocked

| Item | Needed |
|---|---|
| Real email for summaries and reminders | Resend key and a verified sender |
| SMS, S3 or R2 storage, Razorpay, digital KYC | Accounts, unchanged since Phase 3 |
