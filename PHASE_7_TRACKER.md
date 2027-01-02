# NestStay Phase 7 tracker

Updated 2027-01-02. Phase 7 checks the whole product, corrects what was found, and prepares the release.

| Word | Means |
|---|---|
| VERIFIED | It was run and worked. The evidence is named |
| FAILED | It was run and did not work |
| BLOCKED | It needs an account, a contract, a server or a decision that this project does not have |
| NOT APPLICABLE | The product does not need it |

**Nothing ran against a hosted system.** Every database, server and provider below was a throwaway one on one computer. Results are in [TESTING_REPORT.md](TESTING_REPORT.md).

| § | Requirement | Status | Evidence |
|---|---|---|---|
| 1 | Review of Phases 1 to 6, open items found and closed | VERIFIED | What those trackers still list needs outside accounts, except the two placeholders in the Phase 4 and 5 reports, now replaced |
| 2 | Every screen and button, front to back | VERIFIED | Four reviews of the code by area, 64 pages opened on the production build, all browser tests. Corrections are in [RELEASE_NOTES.md](RELEASE_NOTES.md) |
| 3 | Platform, owner, staff, resident and public website | VERIFIED | `e2e/phase6`, `owner`, `staff-roles`, `portal`, `phase2` |
| 4 | Layout, dark mode, contrast, keyboard, loading, errors, empty states, installing | VERIFIED | `e2e/quality` checks every screen at three widths, light and dark; `e2e/phase5` installs the app. Nobody has used it with a screen reader |
| 5 | Roles, validation, status codes, logs, paging, transactions, OpenAPI | VERIFIED | `EndpointAccess.cs`, `Isolation.cs`, `ListsAndFigures.cs`; [docs/API.md](docs/API.md) is written from the running API |
| 6 | Security audit | VERIFIED | [SECURITY_REPORT.md](SECURITY_REPORT.md) |
| 6 | New password for the hosted database | BLOCKED | Only the owner of the Neon account can change it |
| 7 | New database, upgrade with data, going back | VERIFIED | `scripts/verify-upgrade.mjs` on PostgreSQL and SQL Server |
| 7 | No migration at start in production, and a controlled procedure | VERIFIED | `DatabaseStartup.cs`, `deploy/release.sh`, `scripts/verify-production.sh` |
| 8 | Money, with exact amounts | VERIFIED | `Phase3Money.cs`, `Phase3Books.cs`, `Phase6Platform.cs`, `Phase7Money.cs`. 13 faults corrected |
| 9 | Files on disk, in the database and in an S3 server | VERIFIED | `Phase5Connections.cs`, `Operating.cs` with the S3 stand-in, `verify-production.sh` |
| 9 | A real bucket | BLOCKED | No account |
| 10 | Integrations built, tested against stand-ins, off until configured | VERIFIED | Matrix in [INTEGRATION_SETUP.md](INTEGRATION_SETUP.md) |
| 10 | The same with real accounts | BLOCKED | No accounts |
| 11 | Scheduled work: once only, retries, time zones, several workers, after a restart | VERIFIED | `Phase5Engine.cs`, `Phase7Automation.cs` |
| 12 | Measured, then made faster | VERIFIED | [PERFORMANCE_REPORT.md](PERFORMANCE_REPORT.md) |
| 13 | 10 to 250 people at once, and simultaneous changes | VERIFIED | The same report. It does not predict a real server |
| 14 | All tests, and one customer from registration to refund | VERIFIED | `e2e/lifecycle.spec.ts` and [TESTING_REPORT.md](TESTING_REPORT.md) |
| 15 | Production containers | VERIFIED | `scripts/verify-production.sh` |
| 16 | Guide for the company server | VERIFIED as a local rehearsal | [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md). Firewall, DNS and Let's Encrypt need the real server |
| 17 | Health, logs, metrics, retention | VERIFIED | `verify-production.sh`, System health page, guide |
| 18 | Encrypted backup, restore, retention, rollback | VERIFIED | `verify-production.sh`, [BACKUP_AND_RECOVERY.md](BACKUP_AND_RECOVERY.md) |
| 18 | A copy outside the server | BLOCKED | Needs a storage account |
| 19 | Generated files out of Git, no secrets | VERIFIED | About 6,500 generated files removed from Git, still on disk where they are needed. Secret search in [SECURITY_REPORT.md](SECURITY_REPORT.md) |
| 20 | Documents | VERIFIED | Listed in [README.md](README.md) |
| 21 | Conditions for the release | VERIFIED | [PRODUCTION_READINESS_REPORT.md](PRODUCTION_READINESS_REPORT.md) |
| 22 | Commit | VERIFIED | One commit on the local `main` |
| 22 | Push to `main` | BLOCKED | A push deploys to Render at once. The specification says to stop and ask first |

## Found and corrected

[RELEASE_NOTES.md](RELEASE_NOTES.md) lists the corrections to money, messages and screens, and [SECURITY_REPORT.md](SECURITY_REPORT.md) those to security. These were found while testing the release itself:

| Found | By |
|---|---|
| The bed held for a booking could not be chosen for the same person's registration | `e2e/lifecycle.spec.ts` |
| Money taken before someone moved in would have been filled in with the wrong property during the upgrade | `scripts/verify-upgrade.mjs` |
| Nginx wrote complete addresses to a second log, and some hold a private link | `scripts/verify-production.sh` |
| PostgreSQL spent more time compiling queries than running them | `scripts/load-test.sh` |
| 80 connections competed for two processors. With 10, 100 people wait a sixth as long for the slowest answers | `scripts/load-test.sh` |
