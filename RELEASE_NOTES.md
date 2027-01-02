# Release notes

## 7.0.0, 2027-01-02

The first release that contains everything from Phases 1 to 7. The version now on Render is the one before Phase 1.

### Before you install it

1. **Back up the database.** This release brings 11 migrations. They add tables and columns and fill them in, and remove no data.
2. **Migrations no longer run by themselves in production.** Run them as a step of their own: [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md). An app that finds an unfinished migration stops and changes nothing.
3. **Turn off Auto-Deploy in Render before you push to `main`**, or Render releases the new code at once, without a backup.
4. Everyone's short-lived access token is refused once. The app renews it, so nobody has to sign in again.
5. Platform administrators must turn on two-step verification the next time they sign in.

### New

| Area | What |
|---|---|
| Properties and stays | Setup wizard, bulk changes, bed board, booking pipeline, online registration, planned moves, notices, vacancy forecast, imports |
| Money | Billing rules, services and discounts, receipts, deposits, settlements, refunds, online payments, meters, cashbook, reconciliation, reports |
| Operations | Servicing, kitchen, laundry, visitor passes, stock, assets, vendors, attendance and salaries |
| Automation | Scheduled jobs for each property, message templates, preferences, delivery reports, agreements, identity checks, installable app |
| Platform | Plans, trials, subscriptions, customer accounts, support, own branding, business analytics, system health |
| Running it | One-server installation with Nginx and HTTPS, release and rollback scripts, encrypted nightly backups, restore |

### Corrected in Phase 7

**Money**

- Unused rent is returned at the price that was really charged, not the full rent.
- Rent paid from a deposit goes back into the deposit when the payment is reversed.
- Electricity after a checkout that was recorded late is charged once.
- A charge for short notice no longer grows while the settlement waits for approval.
- An older week that was cancelled can be billed again.
- A room change corrects months that were billed ahead.
- A planned move starts from the rent of that day, also when the rent changed in between.
- Moving someone to another property leaves the past figures of both properties alone.
- Cheap stock keeps its full value, and the deposit from a booking is recorded in full.
- A subscription order paid after the plan ended gives every day that was paid for. Paying one of two open orders closes the other, and money kept as credit is not also returned.

**Messages and scheduled work**

- One busy business no longer holds up the messages of the others.
- A WhatsApp or SMS message that may have arrived is not sent a second time by itself.
- Work planned for the evening still runs after a restart up to six hours later. Daily and monthly reports cover the period that ended.
- One failing job no longer stops the jobs after it.

**Screens**

- The bed held for a booking can be given to that person when they register. Before, it was missing from the list.
- After an update, an open page loads the new version by itself instead of failing.
- A window with something typed in it asks before it closes, and a click beside it no longer closes it.
- Errors that happened in the background are now shown.
- Accountants can choose a room when they add a meter.
- Editing a record keeps the resident and the equipment it is about.

**Speed**

- Busy times are faster: with 100 people at once, 95 of 100 answers came within 0.34 seconds, where it took 2 seconds before. [PERFORMANCE_REPORT.md](PERFORMANCE_REPORT.md) has the measurements and their limits.

[SECURITY_REPORT.md](SECURITY_REPORT.md) lists the security changes.

### Business rules to check with the owner

These work as designed. Decide whether they suit your business.

- When someone leaves and the property returns unused days, that also covers a later month that was already billed.
- Services for next month are still charged when the rent for it is billed early.
- Months that nobody billed are not added later by themselves. Choose the month on the Billing page.
- Services with a fixed price are charged for the whole month, also when someone arrives in the middle of it.
- A late fee for each day also counts the days between a payment and its reversal.
- A percentage discount on an issued invoice stays as it was when the resident changes rooms.
- When someone moves to another property in the middle of a month, the difference in rent stays on the old property's invoice.
- A manager of the old property only no longer sees the past account of someone who moved away.

### Not connected

Email, SMS, WhatsApp, Razorpay, S3 or R2, and web push are built and were tested against stand-ins. No live account was used. Digital identity checks and electronic signatures need a contract with a provider and then code for it. [INTEGRATION_SETUP.md](INTEGRATION_SETUP.md) has the details.
