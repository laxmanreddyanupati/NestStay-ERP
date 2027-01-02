# NestStay Phase 5 implementation report

2027-01-01. Everything ran on local, throwaway databases. Nothing was committed, pushed or deployed. No hosted database was contacted, no real message was sent and no money moved.

[PHASE_5_TRACKER.md](PHASE_5_TRACKER.md) lists each requirement with its test, the known limits and the blocked items.

## Result

Everything that can be built inside this project is done and tested. **No live integration has been proven**: no provider accounts were available, so every service was tested against a local stand-in.

The results of that last run were not written down here. All of these tests are part of the later complete runs in [TESTING_REPORT.md](TESTING_REPORT.md), which passed.

## Integration readiness

| Service | Built | Tested with a stand-in | Sandbox | Live | Needed |
|---|---|---|---|---|---|
| Email, Resend | Yes | Yes | No | No | Key, verified domain, webhook secret |
| WhatsApp, Meta | Yes | Yes | No | No | Verified business, number, token, approved templates |
| SMS and sign-in codes, Twilio | Yes | Yes | No | No | Account, sender, DLT registration |
| Payments, Razorpay | Yes, in Phase 3 | Yes | No | No | Test keys, webhook secret, public API address |
| Storage, S3 or R2 | Yes | Yes, with a local S3 server | No | No | Private bucket and key |
| Web push | Yes | Yes | No | No | Key pair, HTTPS, a real phone |
| Virus scanning, ClamAV | Yes | Yes | No | No | A ClamAV server |
| Digital identity checks | Adapter point only | Yes | No | No | Provider agreement and an adapter |
| Electronic signatures | Adapter point only | No | No | No | Provider agreement and an adapter |

[INTEGRATION_SETUP.md](INTEGRATION_SETUP.md) has the settings and steps for each.

## What was added

| Area | Result |
|---|---|
| Autopilot | One engine for every automation, for the workspace or one property, with its own time zone, history, retries and manual retry |
| Events | New invoices, payments, bookings, complaints, transfers, notices, settlements and agreements are each announced once |
| Messages | Templates, consent, quiet hours, a second channel when the first fails, and delivery reports |
| Integrations | What is connected, whether it answers, and recent problems |
| Files | Private links for two minutes, virus scanning, a report of lost files, and smaller photos |
| Summaries | Day, week or month, from stored records, with files |
| Agreements | Terms, acknowledgement, approval, renewal and versions, with a PDF |
| Identity checks | Consent and the owner's own review. Nothing is called verified |
| Phone app | Can be installed, can be notified, and shows a clear notice when offline |

About two thirds of the code came from earlier work with Codex. It did not compile and had no tests. It was reviewed, completed and corrected.

## Problems found and fixed by the review and tests

- Delivery reports shared a strict limit meant for public forms, so a busy day would have lost some of them.
- Turning on channels for receipts in an existing workspace would have sent every old receipt again.
- Registration links were not sent by WhatsApp, although the brief asked for it. They are now, with the person's agreement, and the link is not kept in the message history.
- Full-size photos were uploaded from phones. They are now made smaller first. Documents are not changed.
- The message history showed an account number instead of a name.
- Saving an edit form before its lists had loaded could silently remove a saved supplier, staff login or assignee. This came from Phase 4. The saved choice is now kept.
- An unexpected server error was logged without saying where it happened. The log now names the route and the place in the code, still without the message.

## Security verification

| Check | Result |
|---|---|
| Every endpoint called as every role, and without signing in | Passed |
| Webhooks with a wrong, missing, old or repeated signature | Refused, or changed nothing |
| Keys, codes and message text in the log or in any response | None found |
| One workspace, property or resident reaching another's data | Refused |
| Mock sign-in codes in production | The API does not start |
| Passwords or keys in the files to be committed, or in Git history | None found |
| Earlier Neon password exposure | It was never committed. The password is still in the local `.env` and **must be changed** |

Database errors are no longer written to the log in full, because they can contain the server's address.

## Database

`Phase5Autopilot` and `Phase5Completion` for PostgreSQL, and `Phase5Completion` for SQL Server, with 7 new tables. No data is removed. Two unique indexes are replaced so that a property can have its own settings. Tested by upgrading a released database that holds data. [DATABASE_DESIGN.md](DATABASE_DESIGN.md) has the details.

## Performance

Production image with 2 CPUs and 1 GB, PostgreSQL with the same. 15 seconds a stage.

The figures of this run were not written down here. [PHASE_6_IMPLEMENTATION_REPORT.md](PHASE_6_IMPLEMENTATION_REPORT.md) compares Phase 5 with Phase 6, and [PERFORMANCE_REPORT.md](PERFORMANCE_REPORT.md) has the latest measurements.

These figures compare versions. They do not predict production capacity.

## Existing tests that changed

None was removed or loosened.

| Test | Change |
|---|---|
| `EndpointAccess` | New endpoints, and a new group for webhooks: refused for everyone without the provider's signature |
| `AllAutomationsRunOncePerWindow…` | Includes the new automations |
| `e2e/workflows` | Follows the new Automations screen. The repair test now picks "Reopened" by name, because Phase 4 added a second choice |
| `e2e/resident-services` | Enters a number of clothes, which a laundry request has needed since Phase 4 |
| `e2e/quality` | Covers the new screens. One long check may take two minutes instead of one |

## Files

New code is in `src/NestStay.Api/Modules/Automation`, `Agreements` and `Push`, `src/NestStay.Api/Files`, `src/features/admin`, `agreements` and `communications`, `src/app/Device.tsx` and `public/sw.js`. Entities are in `src/NestStay.Domain/Agreements.cs`, `Automation.cs`, `NotificationDelivery.cs` and `PushDevice.cs`.

## Screenshots

In [screenshots/phase5](screenshots/phase5):

| Area | Screens |
|---|---|
| Autopilot | [Overview](screenshots/phase5/autopilot.png), [settings](screenshots/phase5/autopilot-settings.png), [history](screenshots/phase5/autopilot-history.png) |
| Messages | [History](screenshots/phase5/communications.png), [template](screenshots/phase5/template.png), [preferences](screenshots/phase5/preferences.png) |
| Integrations | [Services](screenshots/phase5/integrations.png), [stored files](screenshots/phase5/stored-files.png) |
| Agreements | [List](screenshots/phase5/agreements.png), [new](screenshots/phase5/agreement-new.png), [resident](screenshots/phase5/agreement-resident.png) |
| Identity checks | [Consent](screenshots/phase5/identity-consent.png), [review](screenshots/phase5/identity-review.png) |
| Other | [Summary](screenshots/phase5/summary.png), [offline](screenshots/phase5/offline.png) |

## Before releasing

1. Change the password of the hosted database, and remove its connection from `.env`.
2. Back up, then release as described in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). The migrations for Phases 2 to 5 have not been applied to any hosted database.
3. Connect one service at a time with a test account, and message only yourself.
4. Turn on automations one at a time. They all start off.
5. Commit the new files together with the removals. The staged part alone removes old screens without adding their replacements.
