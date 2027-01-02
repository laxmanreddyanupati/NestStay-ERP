# API specification: Phases 2 to 6

This explains the workflows added in Phases 2 to 6. [docs/API.md](docs/API.md) has the conventions and every endpoint by role, and [docs/openapi.json](docs/openapi.json) has the exact request and response fields. Paths below are under `/api`.

Errors, paging, dates and status codes follow docs/API.md. A refused change is `400` when the request is wrong, `409` when it conflicts with current data, and `404` when the item does not exist or is not visible to the caller.

## Properties

| Call | Purpose |
|---|---|
| `GET properties/{id}` | Full profile, setup steps and progress |
| `PUT properties/{id}/profile` | Saves the fields sent and leaves the rest. Publishing needs a web address, description, phone and city |
| `GET properties/{id}/summary` | Occupancy and money for one property |
| `GET properties/{id}/floors`, `PUT` and `DELETE properties/{id}/floors/{level}` | Floor names and occupancy. Saving an archived floor restores it |
| `GET beds/board` | Rooms with their beds, paged by room. Filters: `propertyId`, `floor`, `sharing`, `ac`, `condition`, `rentFrom`, `rentTo`, `status`, `search` |
| `PUT rooms/{id}/beds/{bed}` | Reserve, block or release a bed. `until` ends a reservation by itself |
| `PUT rooms/{id}/beds/{bed}/profile` | A bed's own label and rent |

**Bulk changes** take two calls with the same body. `POST properties/{id}/bulk/preview` returns every item with its current and next value, and a `fingerprint`. `POST properties/{id}/bulk` with that fingerprint makes the change in one transaction. It is refused if anything has changed since the preview, so sending it twice does nothing the second time. Actions: `floors`, `rooms`, `beds`, `price`, `amenities`, `condition`, `block`, `unblock`.

## Bookings

Stages: New, Contacted, Visit scheduled, Visited, Reserved, Confirmed, Checked in. Also Waitlisted, Cancelled and Lost. Each booking lists the stages it may move to in `next`.

| Call | Purpose |
|---|---|
| `POST bookings` | Creates a lead. `409` when the same phone or email has an open one, unless `allowDuplicate` is true |
| `POST bookings/{id}/stage` | Moves the stage. A visit needs `visitAt`. Cancelled and Lost need `reason` |
| `POST bookings/{id}/reserve` | Holds a bed for `hours` (1 to 1,440). Replaces any bed already held for this booking |
| `POST bookings/{id}/advances` | Records money taken. Send `Idempotency-Key` |
| `POST bookings/{id}/check-in` | Admits the person, applies the advance to the deposit and links the resident. Owner or manager |
| `GET bookings/board`, `waitlist`, `report`, `free-beds`, `assignees` | Board, matches, conversion and choices for forms |

Confirming a booking keeps its bed until check-in. Waitlisting, cancelling or losing it frees the bed.

## Registration

1. `POST onboarding` returns a link, once. `POST onboarding/{id}/link` replaces it.
2. The applicant's page calls `GET public/registration`, `POST public/registration/documents` and `POST public/registration` with the token in `X-Registration-Token`.
3. Staff verify each document, then call `POST onboarding/{id}/review` with `approve`, `changes`, `reject`, `start` or `cancel`. Approval needs every required document verified.
4. `POST onboarding/{id}/allocate` holds a bed. `POST onboarding/{id}/check-in` admits the person and moves their documents to the resident's vault.

`GET` and `PUT resident-documents/kinds` hold the workspace's document rules. `GET resident-documents/pending` lists documents waiting to be checked. Rejecting a document needs `notes`.

## Moves, notices and vacancies

| Call | Purpose |
|---|---|
| `GET transfers/preview` | Rent and deposit differences. Changes nothing |
| `POST transfers` | A move started by staff. Today moves the resident; a later date holds the new bed and schedules it |
| `POST transfers/{id}/approve`, `reject`, `complete`, `cancel` | Decide a resident's request, or finish or cancel a scheduled move |
| `POST move-outs`, `POST move-outs/{id}/{decision}` | Record notice, then `approve`, `reject`, `extend` or `cancel` |
| `POST resident/notice/withdraw` | A resident takes back a notice nobody has approved |
| `GET vacancies` | Counts for 7, 15, 30 and 60 days, dated beds, and residents past their date |

A move never changes an existing invoice, payment or deposit. The preview shows the deposit to collect or return, and staff record it separately.

## Residents

`GET residents/{id}/profile` returns details, stays, invoices, requests and the notes the caller may see. `POST residents/{id}/receipt-link` gives a former resident 30 days of access to their receipts through `GET public/receipts` with `X-Receipt-Token`; `DELETE` ends it. `POST resident/phone` and `POST resident/phone/verify` change a resident's own mobile number.

### Resident login

`portalEnabled` turns login on at admission, booking check-in and registration check-in, and `POST residents/{id}/portal` does so later. The sign-in method is `Mobile` or `Email`, sent as `portalMethod` at admission and `method` afterwards. Without one, a resident with an email address gets an emailed password and anyone else signs in by mobile.

`Mobile` needs a 10 digit number that no other current resident signs in with (`409`) and an SMS provider (`503`). `POST auth/resident-activation/request` takes `phone` or `email`. `GET auth/me` returns `hasPassword`, and `email` can be null.

## Public property page

`GET public/stays/{slug}`, `GET public/stays/{slug}/photos/{id}` and `POST public/stays/{slug}/requests` with `kind` of `Enquiry`, `Visit` or `Booking`.

## Imports

1. `GET imports/templates/{kind}` downloads a template. Kinds: `properties`, `floors`, `rooms`, `beds`, `residents`, `balances`.
2. `POST imports` with `file` and `kind` returns the matched columns and a check of every row.
3. `PUT imports/{id}/mapping` changes which column feeds which field.
4. `POST imports/{id}/confirm` imports the rows marked Ready in one transaction. `skipErrors` leaves out rows with problems, and `repeat` allows a file that was imported before.
5. `GET imports/{id}/errors` downloads the rows that were not imported.

Rows that already exist are skipped and never overwritten.

## Money (Phase 3)

The server works out every amount. Send `Idempotency-Key` when recording money, so a repeat returns the first result. Lists and reports accept `format` for a file.

### Billing

| Call | Purpose |
|---|---|
| `POST billing/preview` | The invoices a month would create. Changes nothing |
| `POST billing/confirm` | Issues them. Send the same body with `expectedCount` and `expectedTotal` from the preview; `409` if anything has changed |
| `POST billing/charges` | One separate invoice for food, a service or something else |
| `POST billing/items`, `billing/items/{id}/end` | A service or discount added to rent invoices, once or every time |
| `GET`, `PUT billing/plans/{id}` | A resident's rent plan, billing month and agreed deposit |
| `GET billing/settings`, `PUT billing/settings/{id}` | A property's rules: due day, part months, late fee, notice charge, expense approval |
| `POST billing/invoices/{id}/credit`, `/cancel` | Owner. Adds a credit note and keeps the invoice |

### Payments and accounts

| Call | Purpose |
|---|---|
| `POST receipts` | Records money received. `allocations` chooses the invoices; without it the oldest are paid first and the rest becomes an advance. A repeated reference is `409` unless `allowDuplicate` is true |
| `POST receipts/{id}/reverse` | Owner. Adds the opposite entry and makes the invoices unpaid again |
| `GET accounts/{id}`, `/statement` | Every entry with a running balance |
| `POST accounts/{id}/apply-advance` | Uses an advance for current dues |

### Deposits, refunds and settlements

| Call | Purpose |
|---|---|
| `POST deposits/{id}/collect`, `/deduct`, `/pay-dues`, `deposits/entries/{id}/reverse` | `{id}` is the resident. All but collecting are for the owner |
| `POST refunds`, then `/approve` or `/reject`, then `/pay` | A refund of a deposit or an advance. Only an approved refund can be paid, once |
| `POST settlements/preview`, `POST settlements` | The final account, then saving it for approval |
| `POST settlements/{id}/approve` | Owner. Sends the `payable` and `refundable` shown; `409` if they have changed |
| `POST settlements/{id}/complete` | Owner or manager. Posts every entry, creates the refunds and frees the bed |

### Meters

Send `POST meters/readings/check` first. It returns units, cost, errors and warnings. `POST meters/readings` saves the same readings, and needs `acceptWarnings` when something looks unusual. `GET meters/bill` shows each resident's share, and `POST meters/bill` issues the bills with `expectedCount` and `expectedTotal`.

### Books and reports

| Call | Purpose |
|---|---|
| `GET cashbook` | Money in and out with opening and closing balances |
| `cashbook/recurring`, `cashbook/entries/{id}/files` | Recurring expenses, and bills kept with an entry |
| `GET reconciliation/lines`, then `/match`, `/record`, `/ignore` or `/reopen` | Bank lines. They are imported through `imports` with kind `statement` |
| `GET finance/overview`, `finance/reports`, `finance/reports/{key}` | Figures, the list of reports, and one report |

### Online payments

1. The owner saves keys with `PUT payment-gateway`. Secrets are never returned.
2. The resident calls `POST resident/online-payments`. The reply has what the provider's window needs.
3. `POST resident/online-payments/{id}/verify` takes `paymentId` and `signature`. The server checks the signature, asks the provider, and only then records the receipt. `Created` means it is still being confirmed.
4. The provider also calls `POST public/gateway/{key}`. The signature covers the exact body, and a repeated event does nothing.
5. `POST online-payments/sync` asks the provider about unfinished payments. A payment that does not fit its order becomes `Review` and is not recorded.

`POST payment-gateway/refunds/{id}` returns an approved refund through the provider. It becomes `Paid` when the provider says it was processed.

## Operations (Phase 4)

Work that costs money creates one expense in the Phase 3 books. An expense entered by staff outside the finance roles waits for the owner. Send `Idempotency-Key` with costs, stock purchases, use and transfers, asset reports and vendor payments.

### Work

Complaints, servicing, housekeeping, laundry and general tasks are still records: create them with `POST records/{module}` and move them with `PATCH records/{module}/{id}`. These calls add the plan, the person and the proof.

| Call | Purpose |
|---|---|
| `GET work`, `work/summary`, `work/calendar` | One list of all work. `view` is `today`, `upcoming`, `overdue`, `approval`, `open` or `done`; also `module`, `priority`, `assignee` (`me`, `none` or an account id) |
| `GET work/{id}` | Checklist, photos, costs, history and the statuses allowed next |
| `POST work/assign` | Gives several tasks to one person |
| `PUT work/{id}/plan` | Priority, due time, checklist, photo and approval rules |
| `POST work/{id}/check`, `/photos`, `/costs`, `/supplies` | Ticks a step, adds a photo with `stage` (`Before` or `After`), records a cost, uses stock |
| `POST maintenance/{id}/notes` | A note on a complaint. The resident sees it only with `showResident` |
| `schedules`, `POST schedules/generate`, `POST schedules/cleaning-plan` | Repeating work. A due task is created once, however often this runs |

A task that needs a checklist, photo or approval is refused or sent for approval until it has them.

### Kitchen

| Call | Purpose |
|---|---|
| `GET food/day` | Menu, answers, estimate and ingredients for one day. `basis` says how the estimate was made. It is an estimate, not attendance |
| `POST food/cooked`, `food/waste` | What was made and what was thrown away. Ingredients leave the stock once per meal |
| `POST food/scan`, `food/serve/{propertyId}` | Marks a resident as served, by meal QR code or by name |
| `food/recipes`, `food/plans`, `food/plans/{id}/residents` | Recipes, meal plans and who has one |

### Laundry and visitors

| Call | Purpose |
|---|---|
| `PUT laundry/{id}/items` | The pieces counted at pickup. On delivery the charge is added to the next rent invoice, once |
| `POST laundry/{id}/problem`, `/answer` | Something damaged or missing, and the reply |
| `GET gate/pass?code=` | What a pass allows now, and why not if it does not |
| `PATCH records/visitors/{id}` | Approve, check in or check out. An expired, cancelled or used pass is `409` |
| `GET`, `PUT operations/rules/{propertyId}` | Visiting hours and approvals, meal deadlines and laundry prices |

### Stock, assets and vendors

| Call | Purpose |
|---|---|
| `POST stock/purchases` | `payment` is `Paid` (an expense), `Credit` (a vendor bill) or `Free` |
| `POST stock/use/{propertyId}`, `/losses`, `/counts`, `/transfers` | Every change is a movement. `409` when there is not enough |
| `POST assets`, `/{id}/move`, `/{id}/reports`, `/{id}/retire`, `GET assets/find?code=` | The register and each asset's history |
| `POST inspections`, `/{id}/decision` | The state of a room. Only an approved charge reaches the settlement |
| `POST work-orders`, `/{id}/status`, `/{id}/rating` | Work given to a vendor |
| `POST vendor-bills`, `/{id}/decision`, `/{id}/payments` | A bill entered by the owner or a manager is approved. One from stock bought by other staff waits for the owner. Each payment is one expense |

### Staff

`team`, `team/shifts`, `PUT team/attendance`, `POST team/leave/{id}/decision` and `POST team/{id}/salaries`. A month's salary is paid once, as one expense. Attendance is shown beside it and never changes the amount. Staff use `GET my-work`, `my-work/check-in`, `/check-out` and `/leave` for themselves.

### Resident

| Call | Purpose |
|---|---|
| `GET resident/services` | Meals, requests and what needs an answer |
| `POST resident/complaints/{id}/confirm`, `/reopen`, `resident/services/{id}/rating` | Closes a solved complaint, opens it again, or rates a finished service |
| `GET`, `POST resident/meals`, `GET resident/meals/pass` | Coming or not, guests and diet, before the deadline; and the meal QR code |
| `POST resident/laundry`, `/{id}/problem` | A pickup, or a problem with one |
| `POST resident/visitors/{id}/answer` | Approves or refuses a visitor, or takes back an announcement |

### Reports and messages

`GET operations/reports` lists 17 reports and `operations/reports/{key}` opens one, with the same filters and files as the finance reports. `GET notifications/mine` returns the caller's own messages.

## Automation and connected services (Phase 5)

Unless a row says otherwise, these are for the owner.

### Automations

| Call | Purpose |
|---|---|
| `GET automations` | Every automation with its settings, next run, channels and who it may reach. Also today's work, failures and the last runs. `propertyId` shows one property |
| `PUT automations/{key}` | Turns one on or off and sets `runHour`, `runMinute`, `timeZone`, `leadDays`, `channels` and `recipients`. With `propertyId` it covers one property. `409` when the workspace and a property would both run it |
| `POST automations/{key}/run` | Runs it now. A window that already ran is not done again |
| `GET automations/runs` | History. `status` can be `Problem` or `Did something` |
| `POST automations/runs/{id}/retry` | Tries a failed run again |
| `GET automations/deliveries`, `POST automations/deliveries/retry` | The message history, and another try for messages that failed or had no provider |

A run is `Pending`, `Running`, `Succeeded`, `Failed` (it will be tried again) or `DeadLetter` (it waits for a person).

### Messages

| Call | Purpose |
|---|---|
| `GET communications/templates`, `PUT communications/templates/{key}` | The text, channels and second channel of each message, for the workspace or one property. Text may use `{name}`, `{workspace}`, `{property}`, `{detail}` and `{link}` |
| `POST communications/broadcast` | Writes to the residents of a property, now or at `scheduled`. The same `requestId` is never sent twice |
| `GET`, `PUT communications/preferences` | Everyone signed in, for themselves: channels and quiet hours. WhatsApp and SMS need a verified number, `409` |
| `GET`, `PUT`, `DELETE push/subscription` | Everyone signed in, for the device they are using |

A message is `Queued`, `Sending`, `Sent` (the provider accepted it), `Delivered` or `Read` (the provider reported it), `Failed` (it will be tried again), `Blocked` (no provider), `Bounced`, `DeadLetter`, `Suppressed` (the person opted out or left) or `Standby` (a second channel, in case the first fails).

### Reports from providers

`POST public/delivery/whatsapp` and `POST public/delivery/email` take delivery reports. The signature covers the exact body, and a wrong one is `401`. Email reports must be less than five minutes old. A repeated or older report changes nothing. `GET public/delivery/whatsapp` answers Meta's address check.

### Integrations and files

| Call | Purpose |
|---|---|
| `GET integrations` | Each service: connected or not, mode, last success, problems. Never a key |
| `POST integrations/{key}/test` | Asks the provider a question that changes nothing. Three tries in five minutes, then `429` |
| `GET integrations/storage` | Space used, files without a record, and records without a file. Changes nothing |
| `POST resident-documents/{id}/link` | Anyone who may open the document. Returns an address that works for two minutes |

### Agreements and identity checks

1. `PUT agreements/templates/{propertyId}` saves a property's terms. `revision` stops two people overwriting each other, `409`.
2. `GET agreements/prepare/{residentId}` fills in the stay. `POST agreements` with those values issues a version and its PDF; `409` if the stay or the terms have changed since.
3. The resident calls `POST resident/agreements/{id}/acknowledge` with `confirmed`. The owner then calls `POST agreements/{id}/approve`.
4. `POST resident/agreements/{id}/renew` asks for a renewal. Issuing it creates a new version, and the old one is kept.

For an identity check, the resident calls `POST resident/kyc` with `consent`, a `method` and a `documentId`, and can `withdraw` it. The owner sees it in `GET kyc` and answers with `POST kyc/{id}/review`. Without a provider, `Manual` is the only method. No identity number is stored.

### Business summary

`GET reports/business-summary` takes `period` (`Daily`, `Weekly` or `Monthly`), `propertyId` and `format`. Owners and managers.

## Phase 6: who may call what

| Prefix | Who |
|---|---|
| `super-admin/…` | Platform accounts only, after two-step verification, each with the permission for that area. Everyone else gets `403` |
| `subscription`, `account`, `usage`, `setup`, `support`, `announcements`, `branding/settings` | Owners |
| `account-state`, `branding` | Everyone signed in to a workspace |
| `public/plans`, `public/leads`, `public/platform-gateway` | No sign-in. Rate limited; the last needs the provider's signature |

**Plan answers.** `402` means that the plan does not allow it: a limit is reached, a module is not included, or the plan has ended and the workspace is read-only. The message says which. Reading is never refused for this reason. `403` is used when the business is suspended, archived or waiting for approval. The owner's account, subscription, support and export calls still work.

## Subscription

| Call | Purpose |
|---|---|
| `GET subscription` | Plan, status, dates, credit and any new terms to accept |
| `GET subscription/plans` | Plans on sale |
| `GET subscription/quote?planId&cycle&promoCode` | The exact price, and whether the change is `Now` or `Next period`. `problems` lists what is too large for the plan |
| `POST subscription/order` | Makes the invoice. Send `Idempotency-Key` and `expectedTotal` from the quote. A changed price is refused with `409` |
| `POST subscription/next` | Chooses the next period's plan, or accepts new terms |
| `POST subscription/cancel`, `resume` | Ends the plan on its last day, or takes that back |
| `GET subscription/history`, `invoices`, `invoices/{id}/pdf`, `payments/{id}/receipt` | Records and files |
| `POST subscription/invoices/{id}/pay` | Creates a payment order. `503` when online payment is not connected |
| `POST subscription/payments/{id}/verify` | Sends the provider's proof. The provider is asked before anything is marked paid |

Statuses: Trialing, Active, PastDue, Expired, Cancelled, Legacy.

## Account and support

| Call | Purpose |
|---|---|
| `GET account-state` | `Open`, `ReadOnly` or `Closed`, the modules and the extras |
| `GET` and `PUT account`, `GET account/export` | Business details, and every record as spreadsheets in one file |
| `POST` and `DELETE account/support-access` | Lets support read records for up to 72 hours, or ends it |
| `GET usage` | Use against each limit, and earlier months |
| `GET setup`, `POST setup/steps`, `setup/finish`, `setup/contact/code`, `setup/contact/confirm` | The setup guide. Most steps are read from the records |
| `GET branding/settings`, `PUT branding`, `PUT branding/logo`, `PUT branding/domain` | Own branding |
| `GET` and `POST support`, `support/{id}`, `…/messages`, `…/messages/{id}/files`, `…/close`, `…/open`, `…/rating` | Tickets. Files are JPG, PNG or PDF, up to 5 MB |

Ticket statuses: Open, Assigned, In progress, Waiting for customer, Resolved, Closed.

## Business analytics

`GET analytics?from&to&compare&propertyId` returns figures, months, properties, unpaid rent by age, coming rent and coming vacancies. `compare` is `previous`, `year` or `none`. Each figure has its meaning and says whether it is an `estimate`. `GET analytics/{section}?format=xlsx|pdf` downloads one table. The `monthly-analytics` automation emails it.

## Platform

| Call | Purpose |
|---|---|
| `GET super-admin/dashboard`, `analytics`, `analytics/revenue` | Totals only. `definitions` explains each figure |
| `GET super-admin/businesses`, `{id}` | Account, plan, use and history. No residents |
| `POST super-admin/businesses/{id}/approve`, `reject`, `suspend`, `reactivate`, `archive`, `sign-out`, `verification`, `domain`, `extend-trial`, `give-plan`, `credit` | Each needs a reason where it affects the customer, and is audited on both sides |
| `GET super-admin/businesses/{id}/records/{kind}` | `403` unless the owner has allowed it |
| `POST …/invoices/{id}/payment`, `…/void`, `…/payments/{id}/refund` | Bank transfer, cancellation, refund. Refunds need `Idempotency-Key` |
| `super-admin/plans`, `promos`, `referrals`, `tickets`, `announcements`, `leads`, `team`, `settings`, `audit` | Lists and changes. A plan changed by someone else first gives `409` |
| `GET super-admin/health`, `POST …/runs/{id}/retry`, `…/deliveries/{id}/retry` | State of each part, and retries of failed work |
