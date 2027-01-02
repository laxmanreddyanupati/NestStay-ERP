# Database design

PostgreSQL in production, SQL Server also supported. Each has its own migrations, and both are generated from `NestStayDbContext`.

## Rules every table follows

- Business tables carry `TenantId`, and a query filter limits every read to the caller's workspace. Tables tied to a property are also limited to the properties a staff member is assigned.
- Foreign keys restrict deletion. Nothing with history is deleted: it is archived, closed or given an end date.
- Money is `decimal(18,2)`. Dates without a time are `date`, in India time. Moments are stored in UTC.

## Phase 2 tables

| Table | One row is | Unique |
|---|---|---|
| `Floors` | A named level of a property | property, level |
| `BedProfiles` | A bed with its own label or price | room, bed |
| `Occupancies` | Someone's time in one bed, with the rent agreed | open stay per bed; open stay per resident |
| `Transfers` | The beds, dates and rents of a transfer record | record |
| `RecordEvents` | A step in a booking, transfer or move-out | |
| `Bookings` | The typed half of a booking record | record |
| `BookingAdvances` | Money taken before admission | idempotency key |
| `Onboardings` | A registration, from link to check-in | token hash |
| `OnboardingDocuments` | A file sent with a registration | registration, kind |
| `OnboardingEvents` | A step in a registration | |
| `DocumentRules` | The owner's choice for one kind of document | kind |
| `DocumentEvents` | A step in checking a resident's document | |
| `ResidentNotes` | A staff note | |
| `ImportBatches` | An uploaded file and its result | |

New columns on existing tables:

| Table | Columns |
|---|---|
| `Properties` | Contact, address, policies, billing preferences, manager, logo, `Slug` (unique across all workspaces) and `IsPublished` |
| `Rooms` | `Name`, `Deposit`, `Condition` |
| `Residents` | Address, date of birth, occupation, guardian, and the hash and expiry of a receipt link |
| `BedHolds` | `ExpiresAt`, and the record or registration the bed is held for |
| `PropertyPhotos` | `IsPublic` |
| `PropertyMemberships` | `Modules`, empty for everything the role allows |
| `OtpChallenges` | `Purpose` and `Target` |

## How a bed is protected

| Guard | Stops |
|---|---|
| Workspace lock around every change | Two requests deciding at the same moment |
| Unique index on active residents by room and bed | Two residents in one bed |
| Unique index on holds by room and bed | Two holds on one bed |
| Unique indexes on open occupancies | Two open stays for one bed or one person |

The database cannot compare a hold with a resident, because they are in different tables. The lock covers that case, and all such changes go through `BedInventory`.

## Phase 3 tables

| Table | One row is | Unique |
|---|---|---|
| `InvoiceLines` | A charge, discount, late fee or credit on an invoice | repeat key |
| `Receipts` | Money received, or the entry that reverses it | idempotency key; compared reference; provider payment; one reversal each |
| `BillingItems` | A service or discount for coming invoices | |
| `Refunds` | Money to return, from request to payment | idempotency key; provider refund; settlement and source |
| `Settlements` | A final account, with the figures approved | one live settlement per resident |
| `Meters` | An electricity meter | property, name |
| `MeterReadings` | A reading, with the rate at that time | meter, date, unless cancelled |
| `ElectricityShares` | One resident's part of a reading | reading, resident |
| `BookEntries` | The figures of an income or expense record | record; recurrence key |
| `RecurringExpenses` | An expense repeated each month | |
| `GatewayAccounts` | A workspace's payment provider, with encrypted secrets | workspace; webhook key |
| `PaymentOrders` | An online payment attempt | provider order; idempotency key |
| `GatewayEvents` | A message from the provider | event |
| `StatementLines` | A line of a bank statement | line; receipt |

Changed tables: `Invoices` has a kind, a period, a cancellation and `PeriodKey`, which is unique for each resident and stops a period being billed twice. `Payments` now says which receipt the money came from. `Residents` has a rent plan, and `Properties` has billing rules.

How the figures relate:

- An invoice's amount is the sum of its lines. Its balance is that amount less its payments.
- A receipt is the money. Its payments say which invoices it was used for. What is left is the resident's advance.
- A reversal is a new row with a negative amount.

## Phase 4 tables

Complaints, servicing, housekeeping, laundry, visitors, tasks, staff and vendors stay in `Records`, which existed before. The new tables hold what such a record could not.

| Table | One row is | Unique |
|---|---|---|
| `WorkItems` | Who does a task, by when, its checklist and approval | record; schedule and date |
| `WorkSchedules` | Work that repeats | |
| `Assets` | A thing the property owns | code; earlier register entry |
| `AssetEvents` | A step in an asset's history | |
| `RoomInspections` | The state of a room on one day, with charges | |
| `StockItems`, `StockLevels` | An item, and how much of it a property wants | name; property and item |
| `StockBatches` | What is left of one delivery, with its cost and expiry | |
| `StockMovements` | Any change in stock | repeat key |
| `Recipes`, `RecipeItems` | What a dish needs | dish |
| `MealPlans`, `MealSubscriptions` | A plan, and a resident on it | property and name |
| `MealChoices` | One resident and one meal: the answer, and whether they came | resident, date, meal |
| `MealServices` | What was cooked and wasted for a meal | property, date, meal |
| `LaundryOrders` | The pieces and charge of a laundry record | record |
| `VisitorPasses` | The code and hours of one visit | record; code |
| `VendorDetails`, `VendorProperties` | The rest of a vendor, and where they work | record; vendor and property |
| `WorkOrders` | Work given to a vendor | |
| `VendorBills`, `VendorPayments` | A bill, and a payment of it | vendor and number; expense |
| `StaffProfiles`, `Shifts` | The rest of a staff record, and working hours | record, account; name |
| `StaffAttendance`, `StaffLeaves` | One person and one day; time off | person and date |
| `SalaryPayments` | One person's pay for a month | expense |
| `PropertyRules` | Visiting hours, meal deadlines and laundry prices | property |

Changed tables: `MaintenanceTickets` has a category, room, bed, asset, rating and closing date. `MaintenanceEvents` can be internal. `Notifications` can be for one person. `BookEntries` says what an expense came from. `Attachments` marks a photo as before or after.

How the figures relate:

- The stock of an item is the sum of what is left in its batches. It never goes below zero, and what expires first is used first.
- A vendor is owed the approved bills less the payments whose expense is recorded.
- Money stays in the Phase 3 books: expense records with their `BookEntries`, and invoices. Payments, salaries and repairs point to the expense they created.

## Phase 5 tables

| Table | One row is | Unique |
|---|---|---|
| `CommunicationTemplates` | A message's text and channels, for the workspace or one property | property, key |
| `CommunicationPreferences` | What may reach one person, their quiet hours and the number they agreed to | person |
| `ProcessedEvents` | Something that has been announced, so it is never announced twice | automation and source |
| `PushDevices` | A device that may be notified, tied to one sign-in. Its address is encrypted | person and session; address |
| `AgreementTemplates` | A property's terms | property |
| `RentalAgreements` | One version of an agreement. Its text never changes once issued | resident and version; document |
| `IdentityReviews` | A consent to check one document, and the outcome | reference |

Changed tables: `AutomationSettings` and `AutomationRuns` have a `ScopeId`, which is 0 for the whole workspace or a property. Settings also have minutes, a time zone and the moment they were turned on. Runs say how much they handled and whether a person started them. `NotificationDeliveries` has the person, the template, the provider's reference and the second channel.

Each window of an automation has one row in `AutomationRuns`. Its unique index lets only one worker claim that window.

## Phase 6 tables

| Table | One row is | Unique |
|---|---|---|
| `Plans` | A plan on offer. Its price, limits and modules are in `TermsJson` | key |
| `TenantProfiles` | A business: contact, billing address, status, verification, branding, setup steps | workspace; customer number; referral code; domain |
| `Subscriptions` | What a workspace has now, with **its own copy** of the terms | workspace |
| `SubscriptionEvents` | A change of plan, with recurring revenue before and after. Growth and churn are read from here | |
| `SubscriptionInvoices` | A bill from NestStay to a business | number; workspace and idempotency key |
| `SubscriptionPayments` | An attempt to pay one | provider order; provider payment |
| `SubscriptionRefunds` | Money returned | workspace and idempotency key |
| `SubscriptionCredits` | Credit added or used. The balance is the sum | |
| `PromoCodes`, `PromoRedemptions` | A code, and its use | code; workspace and code |
| `Referrals` | Who recommended this business | workspace |
| `SupportTickets`, `SupportMessages` | A ticket, and each message, note or event. Files are in `Attachments` | |
| `SupportAccess` | An owner's permission to look at records, with its end | |
| `UsageMonths` | Totals of one workspace for one month | workspace and month |
| `PlatformAnnouncements`, `PlatformSettings`, `PlatformMembers`, `PlatformGatewayEvents`, `SalesLeads` | The platform's own records. They have no workspace | setting key; person; provider event |

Changed tables: `SignupChallenges` remembers the phone, plan and referral code. `PropertyPhotos` has `SizeBytes`, filled in from the stored pictures. `NotificationDeliveries` has an index for counting a month's messages.

**Subscription money and rent never share a table.** Nothing in the subscription code writes to `Invoices`, `Payments`, `Receipts` or `BookEntries`.

**Limits under load.** Adding a property, bed, staff account or file takes the workspace's lock, counts, and then saves. Requests sent together wait for each other, so they cannot pass the limit.

## Migration: `Phase7Release`

Adds columns and indexes and fills them in. Nothing is dropped.

| Change | Why |
|---|---|
| `PropertyId` on `Invoices`, `Receipts`, `Ledger` and `Refunds` | Money stays with the property where the resident lived at the time. Before, moving someone to another property moved their past money in the reports |
| `AspNetUsers.TemporaryPasswordUntil` | A temporary password stops after 14 days |
| `StockBatches.UnitCost` holds eight decimals instead of four | The value of cheap items adds up to what was paid |
| The unique index on `TenantProfiles.CustomDomain` counts only checked domains | Nobody can block a domain that is not theirs |

`PropertyId` is filled in from the stay on the invoice's, receipt's or entry's own day. Money taken before someone moved in goes to their first stay. New rows get it from `NestStayDbContext` when they are saved.

`node scripts/verify-upgrade.mjs <old version>` fills a database with the earlier version, upgrades it, and compares every column of every table. Version 6 also runs on the upgraded database, so a release can be taken back.

## Migration: `Phase6Saas`

Only adds tables, columns and indexes, for PostgreSQL and for SQL Server. When the API starts, every existing workspace gets a profile and a "Founding customer" subscription with no limits, and the first plans are added. Starting again changes nothing. Applied only to throwaway local databases.

## Migrations: `Phase5Autopilot` and `Phase5Completion`

Add tables, columns and indexes. Two unique indexes are replaced by ones that include `ScopeId`. PostgreSQL has both migrations. SQL Server has one, `Phase5Completion`, with the same result. Existing settings become workspace settings in India time. No rows are removed. Applied only to throwaway local databases.

Going back to an earlier version is safe until someone turns on the same automation for two properties. After that, restore a backup instead of reversing the migration.

## Migration: `Phase4Operations`

Only adds tables, columns and indexes. Applied only to throwaway local databases.

## Migration: `Phase3Finance`

Only adds tables, columns and indexes. It also fills in, from existing data: a rent line and period for each invoice, a receipt for each payment not made from a deposit, dates for deposit entries and returned booking advances, and a book entry for each expense with a readable amount. Applied only to throwaway local databases.

## Migration: `Phase2Operations`

Only adds tables, columns and indexes. Nothing is dropped or renamed. It also fills in two things from existing data:

1. One `Occupancies` row for each resident who has a bed. Earlier moves were not stored with dates, so the row shows the current bed from the joining date.
2. `Residents.ExpectedVacating` for active residents with an approved notice and no date.

It was applied only to throwaway local databases. Back up before applying it anywhere else. See [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md).
