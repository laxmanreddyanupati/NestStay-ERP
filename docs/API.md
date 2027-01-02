# API reference

Base path `/api`. JSON in and out, except file uploads (multipart field `file`) and downloads. In Development, interactive documentation is at `/swagger`. [openapi.json](openapi.json) is the same document, and [API_SPECIFICATION.md](../API_SPECIFICATION.md) explains the Phase 2, 3 and 4 workflows.

## Conventions

| Topic | Rule |
|---|---|
| Sign-in | `Authorization: Bearer <accessToken>`, valid 15 minutes. `POST auth/refresh` exchanges the refresh token, which works once |
| Owner sign-up | `POST auth/signup` returns `204` when email is unavailable (local development path), or `202` after storing a 30-minute inbox challenge. `POST auth/signup/confirm` consumes that challenge once and creates the workspace |
| Errors | Problem details: `status`, `message` (show this), `correlationId`, and `errors` for invalid fields |
| Lists | Send `page` (from 1) and `pageSize` (up to 100) to get `{ page, pageSize, total, items }`. Without them you get a plain array of at most 2,000 rows, kept for older clients |
| List filters | `search`, `sort`, `dir=asc\|desc`, `status`, `propertyId`, `residentId`, `from`, `to` where they apply |
| Export | `format=csv` returns every matching row, up to 10,000 |
| Safe retry | Send `Idempotency-Key` with `POST payments`, `POST receipts`, `POST billing/charges`, `POST refunds`, `POST deposits/{id}/…`, `POST residents/{id}/deposit`, `POST bookings/{id}/advances`, `POST resident/online-payments`, `POST work/{id}/costs`, `POST work/{id}/supplies`, `POST stock/purchases`, `POST stock/use/{propertyId}`, `POST stock/transfers`, `POST assets/{id}/reports` and `POST vendor-bills/{id}/payments`. Repeating the key returns the first result. Reusing it for a different amount is 409 |
| Dates | `yyyy-MM-dd`, India time |
| Status codes | 400 invalid, 401 not signed in, 403 not allowed, 404 not found or not visible to you, 409 conflicts with current data, 429 too many attempts, 503 a provider is not configured |

Record statuses: each record lists its `allowedStatuses`. Any other status is refused.

## Endpoints by who may call them

Platform accounts reach only the platform calls, each with its own permission, and only after two-step verification. `EveryEndpointEnforcesItsDeclaredRoles` checks this table against the running API.

### Anyone

| Method | Path |
|---|---|
| POST | `api/auth/forgot-password` |
| POST | `api/auth/login` |
| POST | `api/auth/otp/request` |
| GET | `api/auth/otp/status` |
| POST | `api/auth/otp/verify` |
| POST | `api/auth/refresh` |
| POST | `api/auth/reset-password` |
| POST | `api/auth/resident-activation/request` |
| POST | `api/auth/signup` |
| POST | `api/auth/signup/confirm` |
| GET | `api/public/delivery/whatsapp` |
| GET | `api/public/files/{token}` |
| POST | `api/public/gateway/{key}` |
| POST | `api/public/leads` |
| GET | `api/public/plans` |
| POST | `api/public/platform-gateway` |
| GET | `api/public/properties/{slug}` |
| POST | `api/public/properties/{slug}/enquiries` |
| GET | `api/public/receipts` |
| GET | `api/public/receipts/settlements/{id}` |
| GET | `api/public/receipts/{paymentId}` |
| GET | `api/public/registration` |
| POST | `api/public/registration` |
| POST | `api/public/registration/documents` |
| GET | `api/public/stays/{slug}` |
| GET | `api/public/stays/{slug}/photos/{photoId}` |
| POST | `api/public/stays/{slug}/requests` |

### A provider that signs its message

| Method | Path |
|---|---|
| POST | `api/public/delivery/email` |
| POST | `api/public/delivery/whatsapp` |

### Any signed-in account

| Method | Path |
|---|---|
| POST | `api/auth/change-password` |
| POST | `api/auth/logout` |
| POST | `api/auth/logout-others` |
| GET | `api/auth/me` |
| GET | `api/notifications/mine` |
| POST | `api/notifications/mine/read` |

### Owner and all staff. Record and maintenance calls also need the module permission

| Method | Path |
|---|---|
| PATCH | `api/admin/records/{module}/{id}` |
| GET | `api/catalog` |
| GET | `api/maintenance/{id}` |
| POST | `api/maintenance/{id}/assign` |
| GET | `api/maintenance/{id}/assignees` |
| GET | `api/maintenance/{id}/attachment` |
| POST | `api/maintenance/{id}/notes` |
| GET | `api/maintenance/{id}/photos` |
| POST | `api/maintenance/{id}/photos` |
| GET | `api/maintenance/{id}/photos/{photoId}` |
| GET | `api/my-work` |
| POST | `api/my-work/check-in` |
| POST | `api/my-work/check-out` |
| POST | `api/my-work/leave` |
| POST | `api/my-work/leave/{id}/cancel` |
| GET | `api/operations/choices` |
| GET | `api/operations/rules/{propertyId}` |
| GET | `api/properties` |
| GET | `api/records/{module}` |
| POST | `api/records/{module}` |
| PUT | `api/records/{module}/{id}` |
| PATCH | `api/records/{module}/{id}` |
| GET | `api/staff-work` |
| GET | `api/stock/items` |
| GET | `api/work` |
| GET | `api/work/calendar` |
| GET | `api/work/people` |
| GET | `api/work/summary` |
| GET | `api/work/{id}` |
| POST | `api/work/{id}/check` |
| GET | `api/work/{id}/costs` |
| POST | `api/work/{id}/costs` |
| POST | `api/work/{id}/photos` |
| GET | `api/work/{id}/photos/{fileId}` |
| POST | `api/work/{id}/supplies` |

### Owner, manager, accountant

| Method | Path |
|---|---|
| GET | `api/accounts` |
| GET | `api/accounts/{id}` |
| POST | `api/accounts/{id}/apply-advance` |
| GET | `api/accounts/{id}/statement` |
| POST | `api/billing/charges` |
| POST | `api/billing/confirm` |
| GET | `api/billing/invoices/{id}` |
| GET | `api/billing/items` |
| POST | `api/billing/items` |
| POST | `api/billing/items/{id}/end` |
| GET | `api/billing/plans/{id}` |
| POST | `api/billing/preview` |
| GET | `api/billing/settings` |
| GET | `api/cashbook` |
| GET | `api/cashbook/entries/{id}/files` |
| POST | `api/cashbook/entries/{id}/files` |
| GET | `api/cashbook/entries/{id}/files/{fileId}` |
| GET | `api/cashbook/recurring` |
| POST | `api/cashbook/recurring` |
| POST | `api/cashbook/recurring/{id}/end` |
| GET | `api/deposits` |
| GET | `api/deposits/{id}` |
| POST | `api/deposits/{id}/collect` |
| GET | `api/finance/overview` |
| GET | `api/finance/reports` |
| GET | `api/finance/reports/{key}` |
| GET | `api/invoices` |
| POST | `api/invoices/generate` |
| GET | `api/invoices/{id}/pdf` |
| GET | `api/ledger` |
| GET | `api/meters` |
| POST | `api/meters` |
| GET | `api/meters/bill` |
| POST | `api/meters/bill` |
| GET | `api/meters/readings` |
| POST | `api/meters/readings` |
| POST | `api/meters/readings/check` |
| POST | `api/meters/readings/{id}/cancel` |
| GET | `api/meters/readings/{id}/photos` |
| POST | `api/meters/readings/{id}/photos` |
| GET | `api/meters/readings/{id}/photos/{photoId}` |
| GET | `api/meters/rooms` |
| PUT | `api/meters/{id}` |
| GET | `api/online-payments` |
| POST | `api/online-payments/sync` |
| GET | `api/online-payments/unmatched` |
| GET | `api/payments` |
| POST | `api/payments` |
| GET | `api/payments/{id}/receipt` |
| GET | `api/receipts` |
| POST | `api/receipts` |
| GET | `api/receipts/{id}` |
| GET | `api/receipts/{id}/pdf` |
| GET | `api/reconciliation` |
| POST | `api/reconciliation/auto-match` |
| GET | `api/reconciliation/lines` |
| POST | `api/reconciliation/lines/{id}/ignore` |
| POST | `api/reconciliation/lines/{id}/match` |
| POST | `api/reconciliation/lines/{id}/record` |
| GET | `api/reconciliation/lines/{id}/suggestions` |
| POST | `api/reconciliation/receipts` |
| GET | `api/refunds` |
| POST | `api/refunds` |
| POST | `api/refunds/{id}/cancel` |
| POST | `api/refunds/{id}/pay` |
| GET | `api/reports/summary` |
| GET | `api/settlements` |
| POST | `api/settlements` |
| POST | `api/settlements/preview` |
| GET | `api/settlements/{id}` |
| POST | `api/settlements/{id}/cancel` |
| GET | `api/settlements/{id}/pdf` |

### Owner, manager, front desk

| Method | Path |
|---|---|
| GET | `api/bookings` |
| POST | `api/bookings` |
| GET | `api/bookings/assignees` |
| GET | `api/bookings/board` |
| GET | `api/bookings/free-beds` |
| GET | `api/bookings/report` |
| GET | `api/bookings/waitlist` |
| GET | `api/bookings/{id}` |
| PUT | `api/bookings/{id}` |
| POST | `api/bookings/{id}/advances` |
| POST | `api/bookings/{id}/advances/{advanceId}/refund` |
| POST | `api/bookings/{id}/notes` |
| POST | `api/bookings/{id}/reserve` |
| POST | `api/bookings/{id}/stage` |

### Owner, manager

| Method | Path |
|---|---|
| PATCH | `api/admin/properties/{id}` |
| DELETE | `api/admin/properties/{id}` |
| GET | `api/admin/records/{module}/{id}` |
| DELETE | `api/admin/records/{module}/{id}` |
| PATCH | `api/admin/residents/{id}` |
| GET | `api/analytics` |
| GET | `api/analytics/{section}` |
| POST | `api/assets` |
| PUT | `api/assets/{id}` |
| POST | `api/assets/{id}/move` |
| POST | `api/assets/{id}/retire` |
| GET | `api/beds/board` |
| PUT | `api/billing/plans/{id}` |
| POST | `api/bookings/{id}/check-in` |
| GET | `api/dashboard` |
| GET | `api/dashboard/action-center` |
| POST | `api/food/plans` |
| PUT | `api/food/plans/{id}` |
| POST | `api/food/plans/{id}/residents` |
| POST | `api/food/subscriptions/{id}/end` |
| POST | `api/inspections/{id}/decision` |
| POST | `api/move-outs` |
| GET | `api/move-outs/{id}` |
| POST | `api/move-outs/{id}/{decision}` |
| GET | `api/notifications/summary` |
| GET | `api/onboarding` |
| POST | `api/onboarding` |
| GET | `api/onboarding/{id}` |
| POST | `api/onboarding/{id}/allocate` |
| POST | `api/onboarding/{id}/check-in` |
| GET | `api/onboarding/{id}/documents/{documentId}` |
| POST | `api/onboarding/{id}/documents/{documentId}/verify` |
| POST | `api/onboarding/{id}/link` |
| POST | `api/onboarding/{id}/review` |
| GET | `api/operations/reports` |
| GET | `api/operations/reports/{key}` |
| PUT | `api/operations/rules/{propertyId}` |
| GET | `api/properties/{id}` |
| GET | `api/properties/{id}/floors` |
| PUT | `api/properties/{id}/profile` |
| GET | `api/properties/{id}/summary` |
| GET | `api/reports/business-summary` |
| GET | `api/reports/daily-summary` |
| GET | `api/resident-documents/pending` |
| PATCH | `api/resident-documents/{id}/verify` |
| GET | `api/residents` |
| POST | `api/residents` |
| GET | `api/residents/lookup` |
| POST | `api/residents/{id}/checkout` |
| POST | `api/residents/{id}/deposit` |
| POST | `api/residents/{id}/notes` |
| GET | `api/residents/{id}/profile` |
| POST | `api/residents/{id}/receipt-link` |
| DELETE | `api/residents/{id}/receipt-link` |
| GET | `api/residents/{id}/stay` |
| PATCH | `api/residents/{id}/stay` |
| POST | `api/residents/{id}/transfer` |
| GET | `api/rooms` |
| PUT | `api/rooms/{id}/beds/{bed}` |
| GET | `api/rooms/{id}/free-beds` |
| GET | `api/rooms/{id}/history` |
| POST | `api/schedules/cleaning-plan` |
| POST | `api/settlements/{id}/complete` |
| POST | `api/stock/counts` |
| POST | `api/stock/transfers` |
| POST | `api/stock/{id}/archive` |
| GET | `api/team` |
| POST | `api/team` |
| GET | `api/team/accounts` |
| GET | `api/team/attendance` |
| PUT | `api/team/attendance` |
| GET | `api/team/leave` |
| POST | `api/team/leave/{id}/decision` |
| GET | `api/team/salaries` |
| GET | `api/team/shifts` |
| POST | `api/team/shifts` |
| PUT | `api/team/shifts/{id}` |
| PUT | `api/team/{id}` |
| GET | `api/team/{id}/salaries` |
| POST | `api/team/{id}/salaries` |
| GET | `api/transfers` |
| POST | `api/transfers` |
| GET | `api/transfers/preview` |
| POST | `api/transfers/{id}/approve` |
| POST | `api/transfers/{id}/cancel` |
| POST | `api/transfers/{id}/complete` |
| GET | `api/transfers/{id}/events` |
| POST | `api/transfers/{id}/reject` |
| GET | `api/vacancies` |
| GET | `api/vendor-bills` |
| POST | `api/vendor-bills` |
| GET | `api/vendor-bills/{id}/files` |
| POST | `api/vendor-bills/{id}/files` |
| GET | `api/vendor-bills/{id}/files/{fileId}` |
| POST | `api/vendor-bills/{id}/payments` |
| GET | `api/vendors` |
| POST | `api/vendors` |
| GET | `api/vendors/names` |
| GET | `api/vendors/{id}` |
| PUT | `api/vendors/{id}` |
| GET | `api/work-orders` |
| POST | `api/work-orders` |
| POST | `api/work-orders/{id}/rating` |
| POST | `api/work-orders/{id}/status` |

### Owner

| Method | Path |
|---|---|
| GET | `api/account` |
| PUT | `api/account` |
| GET | `api/account/export` |
| POST | `api/account/support-access` |
| DELETE | `api/account/support-access` |
| GET | `api/admin/audit` |
| PATCH | `api/admin/rooms/{id}` |
| DELETE | `api/admin/rooms/{id}` |
| GET | `api/agreements` |
| POST | `api/agreements` |
| GET | `api/agreements/prepare/{id}` |
| GET | `api/agreements/templates/{id}` |
| PUT | `api/agreements/templates/{id}` |
| POST | `api/agreements/{id}/approve` |
| GET | `api/announcements` |
| GET | `api/auth/resident-activation/requests` |
| POST | `api/auth/resident-activation/{id}/approve` |
| POST | `api/auth/resident-activation/{id}/reject` |
| GET | `api/automations` |
| GET | `api/automations/deliveries` |
| POST | `api/automations/deliveries/retry` |
| GET | `api/automations/runs` |
| POST | `api/automations/runs/{id}/retry` |
| PUT | `api/automations/{key}` |
| POST | `api/automations/{key}/run` |
| POST | `api/billing/invoices/{id}/cancel` |
| POST | `api/billing/invoices/{id}/credit` |
| PUT | `api/billing/settings/{id}` |
| PUT | `api/branding` |
| PUT | `api/branding/domain` |
| PUT | `api/branding/logo` |
| GET | `api/branding/settings` |
| POST | `api/communications/broadcast` |
| GET | `api/communications/templates` |
| PUT | `api/communications/templates/{key}` |
| POST | `api/deposits/entries/{id}/reverse` |
| POST | `api/deposits/{id}/deduct` |
| POST | `api/deposits/{id}/pay-dues` |
| GET | `api/imports` |
| POST | `api/imports` |
| GET | `api/imports/kinds` |
| GET | `api/imports/templates/{kind}` |
| GET | `api/imports/{id}` |
| POST | `api/imports/{id}/confirm` |
| POST | `api/imports/{id}/discard` |
| GET | `api/imports/{id}/errors` |
| PUT | `api/imports/{id}/mapping` |
| GET | `api/integrations` |
| GET | `api/integrations/storage` |
| POST | `api/integrations/{key}/test` |
| GET | `api/kyc` |
| POST | `api/kyc/{id}/review` |
| GET | `api/notifications` |
| POST | `api/notifications/read` |
| GET | `api/payment-gateway` |
| PUT | `api/payment-gateway` |
| POST | `api/payment-gateway/check` |
| POST | `api/payment-gateway/refunds/{id}` |
| POST | `api/properties` |
| POST | `api/properties/{id}/bulk` |
| POST | `api/properties/{id}/bulk/preview` |
| PUT | `api/properties/{id}/floors/{level}` |
| DELETE | `api/properties/{id}/floors/{level}` |
| POST | `api/property-photos` |
| DELETE | `api/property-photos/{id}` |
| PUT | `api/property-photos/{id}/public` |
| POST | `api/receipts/{id}/reverse` |
| POST | `api/reconciliation/lines/{id}/reopen` |
| POST | `api/refunds/{id}/approve` |
| POST | `api/refunds/{id}/reject` |
| PUT | `api/resident-documents/kinds` |
| POST | `api/residents/{id}/portal` |
| POST | `api/rooms` |
| PUT | `api/rooms/{id}/beds/{bed}/profile` |
| POST | `api/settlements/{id}/approve` |
| GET | `api/setup` |
| POST | `api/setup/contact/code` |
| POST | `api/setup/contact/confirm` |
| POST | `api/setup/finish` |
| POST | `api/setup/steps` |
| GET | `api/staff-access` |
| POST | `api/staff-access` |
| GET | `api/staff-access/permissions` |
| PUT | `api/staff-access/{id}/access` |
| PUT | `api/staff-access/{id}/properties` |
| PUT | `api/staff-access/{id}/properties/{propertyId}/modules` |
| POST | `api/staff-access/{id}/reset-mfa` |
| GET | `api/subscription` |
| POST | `api/subscription/cancel` |
| GET | `api/subscription/history` |
| GET | `api/subscription/invoices` |
| POST | `api/subscription/invoices/{id}/pay` |
| GET | `api/subscription/invoices/{id}/pdf` |
| POST | `api/subscription/next` |
| POST | `api/subscription/order` |
| GET | `api/subscription/payments/{id}/receipt` |
| POST | `api/subscription/payments/{id}/verify` |
| GET | `api/subscription/plans` |
| GET | `api/subscription/quote` |
| POST | `api/subscription/resume` |
| GET | `api/support` |
| POST | `api/support` |
| GET | `api/support/{id}` |
| POST | `api/support/{id}/close` |
| GET | `api/support/{id}/files/{fileId}` |
| POST | `api/support/{id}/messages` |
| POST | `api/support/{id}/messages/{messageId}/files` |
| POST | `api/support/{id}/open` |
| POST | `api/support/{id}/rating` |
| GET | `api/usage` |
| POST | `api/vendor-bills/{id}/decision` |
| GET | `api/workspace` |

### Owner, resident

| Method | Path |
|---|---|
| GET | `api/property-photos` |
| GET | `api/property-photos/{id}` |

### Owner, manager, and the resident concerned

| Method | Path |
|---|---|
| GET | `api/resident-documents/kinds` |
| GET | `api/resident-documents/resident/{residentId}` |
| POST | `api/resident-documents/resident/{residentId}` |
| GET | `api/resident-documents/{id}/download` |
| POST | `api/resident-documents/{id}/link` |

### Owner, manager, warden

| Method | Path |
|---|---|
| GET | `api/schedules` |
| POST | `api/schedules` |
| POST | `api/schedules/generate` |
| PUT | `api/schedules/{id}` |
| POST | `api/schedules/{id}/active` |
| POST | `api/work/assign` |
| PUT | `api/work/{id}/plan` |

### Owner, manager, kitchen manager, maintenance

| Method | Path |
|---|---|
| GET | `api/stock` |
| POST | `api/stock` |
| POST | `api/stock/losses` |
| GET | `api/stock/movements` |
| POST | `api/stock/purchases` |
| POST | `api/stock/use/{propertyId}` |
| PUT | `api/stock/{id}` |

### Owner, manager, warden, maintenance

| Method | Path |
|---|---|
| GET | `api/assets` |
| GET | `api/assets/find` |
| GET | `api/assets/{id}` |
| POST | `api/assets/{id}/photos` |
| GET | `api/assets/{id}/photos/{fileId}` |
| POST | `api/assets/{id}/reports` |
| GET | `api/inspections` |
| POST | `api/inspections` |
| GET | `api/inspections/rooms` |
| GET | `api/inspections/{id}/photos` |
| POST | `api/inspections/{id}/photos` |
| GET | `api/inspections/{id}/photos/{fileId}` |

### Owner, manager, kitchen manager

| Method | Path |
|---|---|
| GET | `api/food/attendance` |
| POST | `api/food/cooked` |
| GET | `api/food/day` |
| GET | `api/food/plans` |
| GET | `api/food/plans/{id}/residents` |
| GET | `api/food/recipes` |
| POST | `api/food/recipes` |
| PUT | `api/food/recipes/{id}` |
| DELETE | `api/food/recipes/{id}` |
| POST | `api/food/scan` |
| POST | `api/food/serve/{propertyId}` |
| POST | `api/food/waste` |

### Owner, manager, warden, front desk, housekeeping

| Method | Path |
|---|---|
| GET | `api/laundry/{id}` |
| POST | `api/laundry/{id}/answer` |
| PUT | `api/laundry/{id}/items` |
| POST | `api/laundry/{id}/problem` |

### Owner, manager, warden, front desk, security

| Method | Path |
|---|---|
| GET | `api/gate` |
| GET | `api/gate/hosts` |
| GET | `api/gate/pass` |

### Resident, own data only

| Method | Path |
|---|---|
| GET | `api/resident/agreements` |
| POST | `api/resident/agreements/{id}/acknowledge` |
| POST | `api/resident/agreements/{id}/renew` |
| GET | `api/resident/complaints/{id}` |
| GET | `api/resident/complaints/{id}/attachment` |
| POST | `api/resident/complaints/{id}/confirm` |
| POST | `api/resident/complaints/{id}/photos` |
| GET | `api/resident/complaints/{id}/photos/{photoId}` |
| POST | `api/resident/complaints/{id}/reopen` |
| GET | `api/resident/dashboard` |
| GET | `api/resident/invoices/{id}/pdf` |
| POST | `api/resident/kyc` |
| POST | `api/resident/kyc/{id}/refresh` |
| POST | `api/resident/kyc/{id}/withdraw` |
| POST | `api/resident/laundry` |
| GET | `api/resident/laundry/{id}` |
| POST | `api/resident/laundry/{id}/problem` |
| GET | `api/resident/meals` |
| POST | `api/resident/meals` |
| GET | `api/resident/meals/pass` |
| GET | `api/resident/money` |
| GET | `api/resident/money/receipts/{id}` |
| GET | `api/resident/money/settlement/{id}` |
| GET | `api/resident/money/statement` |
| POST | `api/resident/notice/withdraw` |
| GET | `api/resident/online-payments` |
| POST | `api/resident/online-payments` |
| GET | `api/resident/online-payments/{id}` |
| POST | `api/resident/online-payments/{id}/cancel` |
| POST | `api/resident/online-payments/{id}/verify` |
| GET | `api/resident/payments/{id}/receipt` |
| POST | `api/resident/phone` |
| POST | `api/resident/phone/verify` |
| POST | `api/resident/ratings` |
| GET | `api/resident/receipts/{id}` |
| POST | `api/resident/requests/{module}` |
| GET | `api/resident/services` |
| POST | `api/resident/services/{id}/rating` |
| POST | `api/resident/transfer-requests` |
| GET | `api/resident/transfer-rooms` |
| GET | `api/resident/transfer-rooms/{id}/free-beds` |
| GET | `api/resident/visitors/{id}` |
| POST | `api/resident/visitors/{id}/answer` |

### Platform administrator

| Method | Path |
|---|---|
| GET | `api/super-admin/analytics` |
| GET | `api/super-admin/analytics/revenue` |
| GET | `api/super-admin/announcements` |
| POST | `api/super-admin/announcements` |
| PUT | `api/super-admin/announcements/{id}` |
| POST | `api/super-admin/announcements/{id}/withdraw` |
| GET | `api/super-admin/audit` |
| GET | `api/super-admin/businesses` |
| GET | `api/super-admin/businesses/{id}` |
| POST | `api/super-admin/businesses/{id}/approve` |
| POST | `api/super-admin/businesses/{id}/archive` |
| POST | `api/super-admin/businesses/{id}/credit` |
| POST | `api/super-admin/businesses/{id}/domain` |
| POST | `api/super-admin/businesses/{id}/extend-trial` |
| POST | `api/super-admin/businesses/{id}/give-plan` |
| POST | `api/super-admin/businesses/{id}/invoices/{invoiceId}/payment` |
| GET | `api/super-admin/businesses/{id}/invoices/{invoiceId}/pdf` |
| POST | `api/super-admin/businesses/{id}/invoices/{invoiceId}/void` |
| POST | `api/super-admin/businesses/{id}/payments/{paymentId}/refund` |
| POST | `api/super-admin/businesses/{id}/reactivate` |
| POST | `api/super-admin/businesses/{id}/reject` |
| POST | `api/super-admin/businesses/{id}/sign-out` |
| POST | `api/super-admin/businesses/{id}/suspend` |
| POST | `api/super-admin/businesses/{id}/verification` |
| GET | `api/super-admin/dashboard` |
| GET | `api/super-admin/health` |
| POST | `api/super-admin/health/deliveries/{id}/retry` |
| POST | `api/super-admin/health/runs/{id}/retry` |
| POST | `api/super-admin/health/test-email` |
| GET | `api/super-admin/invoices` |
| GET | `api/super-admin/leads` |
| PUT | `api/super-admin/leads/{id}` |
| GET | `api/super-admin/overview` |
| GET | `api/super-admin/payments` |
| GET | `api/super-admin/plans` |
| POST | `api/super-admin/plans` |
| PUT | `api/super-admin/plans/{id}` |
| POST | `api/super-admin/plans/{id}/archive` |
| POST | `api/super-admin/plans/{id}/restore` |
| GET | `api/super-admin/promos` |
| POST | `api/super-admin/promos` |
| PUT | `api/super-admin/promos/{id}` |
| GET | `api/super-admin/referrals` |
| POST | `api/super-admin/reset-mfa` |
| GET | `api/super-admin/settings` |
| PUT | `api/super-admin/settings` |
| GET | `api/super-admin/team` |
| POST | `api/super-admin/team` |
| PUT | `api/super-admin/team/{id}` |
| GET | `api/super-admin/tickets` |
| GET | `api/super-admin/tickets/people` |
| GET | `api/super-admin/tickets/{business}/{id}` |
| PUT | `api/super-admin/tickets/{business}/{id}` |
| GET | `api/super-admin/tickets/{business}/{id}/files/{fileId}` |
| POST | `api/super-admin/tickets/{business}/{id}/messages` |
| POST | `api/super-admin/tickets/{business}/{id}/messages/{messageId}/files` |

### Owner, staff and platform accounts

| Method | Path |
|---|---|
| POST | `api/auth/mfa/disable` |
| POST | `api/auth/mfa/enable` |
| POST | `api/auth/mfa/recovery-codes` |
| POST | `api/auth/mfa/setup` |

### Anyone signed in to a workspace

| Method | Path |
|---|---|
| GET | `api/account-state` |
| GET | `api/branding` |
| GET | `api/branding/logo` |
| GET | `api/communications/preferences` |
| PUT | `api/communications/preferences` |
| GET | `api/push/subscription` |
| PUT | `api/push/subscription` |
| DELETE | `api/push/subscription` |

### Platform administrator, only while the owner allows it

| Method | Path |
|---|---|
| GET | `api/super-admin/businesses/{id}/records/{kind}` |
