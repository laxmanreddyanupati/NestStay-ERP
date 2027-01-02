# Production readiness report

NestStay 7.0.0, 2027-01-02.

## Verdict

**The release is verified on one computer. It is not deployed.** Everything that can be built and tested without outside accounts works and passes its tests. Going live still needs the steps under [Before going live](#before-going-live).

| Word | Means |
|---|---|
| VERIFIED | It was run and worked |
| FAILED | It was run and did not work |
| BLOCKED | It needs an account, a contract, a server or a decision that this project does not have |
| NOT APPLICABLE | The product does not need it |

## Conditions for the release

| Condition | Status | Evidence |
|---|---|---|
| Critical modules work | VERIFIED | One customer from registration to refund on the real screens, `e2e/lifecycle.spec.ts` |
| Backend tests | VERIFIED | 278 passed on PostgreSQL and 278 on SQL Server, none failed or skipped |
| Frontend tests, type check, production build | VERIFIED | 46 tests passed, both others without errors |
| Browser tests | VERIFIED | 108 passed, none failed or skipped |
| Migrations on separate databases | VERIFIED | New database, upgrade with data, going back and upgrading again, on PostgreSQL and SQL Server |
| Businesses, properties and roles kept apart | VERIFIED | Every endpoint called as every role and with another business's records |
| Money | VERIFIED | Exact amounts in `Phase3Money.cs`, `Phase3Books.cs`, `Phase6Platform.cs` and `Phase7Money.cs` |
| No known critical weakness | VERIFIED | [SECURITY_REPORT.md](SECURITY_REPORT.md). No outside penetration test was done |
| No secrets or private data in the commit | VERIFIED | All 645 files of the commit and all earlier text files in the history were searched for the real database password, its address and twelve kinds of keys. Only two made-up values in tests match |
| No mock services in production | VERIFIED | The API refuses to start with them |
| Production containers | VERIFIED | 19 checks of the whole server and 17 of the single image passed |
| Backup and restore | VERIFIED | Encrypted backup, restore into a new database, and the app running on the copy |
| Documents | VERIFIED | Listed in [README.md](README.md) |
| Deployed and working for customers | BLOCKED | Needs the decision to deploy, and a server |

No test is skipped. Numbers and commands are in [TESTING_REPORT.md](TESTING_REPORT.md).

## Phases

| Phase | Content | Built and tested here | Waits for |
|---|---|---|---|
| 1 | Foundation, sign-in, security, files, automation | VERIFIED | SMS account, storage bucket |
| 2 | Properties, bookings, online registration, moves | VERIFIED | Nothing |
| 3 | Billing, payments, deposits, settlements, books | VERIFIED | Razorpay account |
| 4 | Maintenance, meals, laundry, visitors, stock, staff | VERIFIED | Nothing |
| 5 | Scheduled work, messages, agreements, installable app | VERIFIED | Email and WhatsApp accounts. Digital identity checks and electronic signatures are BLOCKED until there is a provider, and then need code |
| 6 | Plans, subscriptions, platform administration, analytics | VERIFIED | The platform's own Razorpay account |
| 7 | Review, corrections, production setup, documents | VERIFIED | The items below |

## Before going live

| # | What | Who |
|---|---|---|
| 1 | Decide how to release. **A push to `main` deploys to Render at once**, until Auto-Deploy is turned off there | Owner |
| 2 | Give the hosted database a new password | Owner of the database account |
| 3 | Make a backup, and restore it once to be sure that it opens | Operator |
| 4 | Run the 11 migrations as a step of their own, first on a copy: [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md) | Operator |
| 5 | On a company server: domain, firewall, certificate, and a second place for backups | Operator |
| 6 | Connect email first. Without it, password resets and sign-up links reach nobody | Owner |
| 7 | Test each other service with its test account before the real one: [INTEGRATION_SETUP.md](INTEGRATION_SETUP.md) | Owner |
| 8 | Check the business rules in [RELEASE_NOTES.md](RELEASE_NOTES.md) | Owner |
| 9 | Measure speed on the real server | Operator |

## What was not tested

- Live email, SMS, WhatsApp, payment, storage and push services.
- A real server, domain, firewall or Let's Encrypt certificate.
- iPhone and Safari. The browser tests use Chrome.
- A screen reader used by a person. Only automated accessibility checks and keyboard tests were run.
- More than 250 people at once, or a run of several hours.
