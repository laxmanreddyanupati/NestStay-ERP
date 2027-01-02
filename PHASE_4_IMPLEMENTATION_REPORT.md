# NestStay Phase 4 implementation report

2027-01-01. Everything ran on local, throwaway databases. Nothing was committed, pushed or deployed. No hosted database was contacted.

[PHASE_4_TRACKER.md](PHASE_4_TRACKER.md) lists each requirement with its test, the known limits and the blocked items.

## Result

Everything that can be built inside this project is done and tested. Phase 4 was tested for the last time together with Phase 5, so the figures below cover both.

The results of that last run were not written down here. All of these tests are part of the later complete runs in [TESTING_REPORT.md](TESTING_REPORT.md), which passed.

Phase 4 itself added 18 backend tests and 9 browser tests.

## What was added

| Area | Result |
|---|---|
| Work | One list of everything to do, with who, when, checklist, photos, approval and costs |
| Complaints | Given to someone with the right skill, escalated when late, confirmed and rated by the resident |
| Servicing and cleaning | Repeating work from schedules, each task created once |
| Kitchen | Meal answers, an estimate of how much to cook, recipes, waste, and a QR code for each meal |
| Laundry | Pieces counted, problems answered, and the charge added to the rent invoice once |
| Visitors | A pass for one visit, checked at the gate |
| Stock | Purchases, use, losses, counts, transfers and expiry |
| Assets | A register with history, room inspections, and damage charged in the settlement |
| Vendors | Work orders, bills, payments and ratings |
| Staff | Shifts, attendance, leave and salaries |
| Reports and automations | 17 reports and 13 automations |

## How records are kept correct

- Anything paid for creates one expense in the Phase 3 books. There is no second set of accounts.
- Stock never goes below zero. Every change is a movement, and the oldest expiry is used first.
- A meal, a visitor pass and a laundry charge each count once, however often a request is repeated.
- Assets, stock, vendors and staff are archived or closed, never deleted.
- Staff see only their own properties and modules. Private notes and owner approvals stay hidden from residents.

## Database

One additive migration for each provider, `Phase4Operations`, with 28 new tables. It drops nothing. [DATABASE_DESIGN.md](DATABASE_DESIGN.md) lists them. It has not been applied to any hosted database.

## Screenshots

In [screenshots/phase4](screenshots/phase4):

| Area | Screens |
|---|---|
| Work | [List](screenshots/phase4/work.png), [board](screenshots/phase4/board.png), [calendar](screenshots/phase4/calendar.png), [one person's work](screenshots/phase4/my-work.png), [a complaint](screenshots/phase4/staff-ticket.png) |
| Kitchen and laundry | [Kitchen](screenshots/phase4/kitchen.png), [resident's meals](screenshots/phase4/resident-meals.png), [laundry](screenshots/phase4/laundry.png) |
| Visitors | [Resident's pass](screenshots/phase4/visitor-pass.png), [gate](screenshots/phase4/gate.png) |
| Stock and assets | [Movements](screenshots/phase4/movements.png), [asset](screenshots/phase4/asset.png), [inspection](screenshots/phase4/inspection.png) |
| Staff | [Salaries](screenshots/phase4/salaries.png) |

## Before releasing

Release Phases 4 and 5 together. The steps are in [PHASE_5_IMPLEMENTATION_REPORT.md](PHASE_5_IMPLEMENTATION_REPORT.md).
