# NestStay Phase 5 tracker

Updated 2027-01-01. "Done" means the screen, API, rules, storage, permissions and tests all work locally. **No outside service was contacted**, so nothing here shows that a live integration works. Nothing was committed, pushed or deployed.

Backend tests are in `tests/NestStay.Tests/Phase5Engine.cs` and `Phase5Connections.cs`, browser tests in `e2e/phase5.spec.ts`. "Screens" is `e2e/quality.spec.ts`, which checks accessibility, widths, dark mode, failures and empty states.

| § | Requirement | Status | Evidence |
|---|---|---|---|
| 2 | One automation engine: workspace or property settings, time zones, next run | Done | `AnAutomationCanBelongToOnePropertyAndNeverOverlaps`; schedule tests across clock changes |
| 2 | Retries, backoff, dead letter, manual retry, several workers, history | Done | `AFailedRunIsRetriedThenWaitsForAPersonAndIsNeverDoneTwice`, `OneWindowRunsOnceHoweverManyWorkersTryAndSurvivesAStoppedWorker` |
| 2 | Events: registration, booking, invoice, payment, complaint, transfer, notice, settlement, agreement | Done | `EventsReachTheRightPeopleOnce`, `AllAutomationsRunOncePerWindow…` |
| 3 | Control center: work done, time saved, failures, upcoming, settings, history | Done | Browser: Autopilot |
| 4 | Templates, consent, preferences, quiet hours, second channel, durable queue | Done | `TemplatesConsentAndQuietHoursDecideWhatIsSent`, `EmailIsBrandedTrackedAndASecondChannelStepsInWhenItBounces`; browser: Communications |
| 4 | A failed message never undoes a payment | Done | `AnUnreachableProviderNeverUndoesAPayment` |
| 5 | WhatsApp: approved templates, consent, delivery reports, signed webhooks | Done / LIVE BLOCKED | `WhatsAppSendsOnlyAnApprovedTemplateAndBelievesOnlySignedReports`, `ARegistrationLinkGoesByWhatsAppOnlyWithAgreementAndIsNotKept` |
| 6 | SMS and sign-in codes, never in logs, no mock code in production | Done / LIVE BLOCKED | `CodesKeysAndMessageTextStayOutOfTheLog`, and the sign-in code tests in `Accounts.cs` |
| 7 | Branded email, tracking, bounces | Done / LIVE BLOCKED | `EmailIsBrandedTrackedAndASecondChannelStepsInWhenItBounces` |
| 8 | Razorpay reviewed: signatures, repeats, refunds, failures, unfinished payments | Done in Phase 3 / LIVE BLOCKED | `Phase3Money.cs`; failed-payment messages are new |
| 9 | Private storage, short links, scanning, usage, lost files, smaller photos | Done / LIVE BLOCKED | `ABucketSignsItsOwnShortLinks`, `APrivateLinkOpensOneDocumentForAMoment`, `UploadsAreCheckedBeforeTheyAreStored`, `StorageReportFindsFiles…` |
| 10 | Integrations page: state, last success, connection test, never a key | Done | `IntegrationsReportTheirStateAndNeverTheirKeys`; browser: Integrations |
| 11 | Daily, weekly and monthly summaries from stored records, with files | Done | `ABusinessSummaryAddsUpRecordedFiguresForItsPeriod`; browser: summary |
| 12 | Agreements: terms, issue, acknowledge, approve, renew, versions, PDF | Done | `AnAgreementIsAcknowledgedApprovedRenewedAndKept`; browser: agreement |
| 12 | Electronic signature | BLOCKED | Adapter point only. The app says that an acknowledgement is not a signature |
| 13 | Identity checks with consent and manual review | Done | `AnIdentityCheckNeedsConsentAndNeverInventsAResult`; browser: identity check |
| 13 | Checks by an authorised provider | BLOCKED | Adapter point, tested with a stand-in |
| 14 | Installable app, offline page, push, update notice | Done | `ADeviceIsWokenWithoutContentAndForgottenWhenItSignsOut`; browser: installs and offline |
| 15 | Action Center: failed automations, failed messages, ending agreements, acknowledgements | Done | `EveryOperationsAlertOpensAListWithThoseRecords` and the tests above |
| 16 | Owner and resident screens, phone and dark | Done | Browser tests; Screens |
| 17 | Isolation, roles, signed webhooks, repeated webhooks, rate limits, secrets | Done | `EveryEndpointEnforcesItsDeclaredRoles`, and the webhook and log tests above |

## Known limits

1. Automations start off, and choosing one starts from that moment. Older invoices and payments are not announced.
2. Automations run only while the server is awake, and are checked every five minutes.
3. "Time saved" is an estimate: a fixed number of minutes for each kind of task.
4. Agreement PDFs support Latin text only. For other scripts, upload the agreement as a document.
5. Push sends no content, only "Open NestStay to see your updates".
6. An agreement shows who acknowledged which version and when. Whether that is enough for a contract is a legal question.
7. Files made smaller before upload are complaint, maintenance and property photos. Documents keep their original quality so they stay legible.

## Blocked

| Item | Needed |
|---|---|
| Email | Resend key, verified domain, webhook secret |
| WhatsApp | Verified Meta business, number, token, approved templates |
| SMS | Twilio account, sender, DLT registration |
| Razorpay | Test keys, webhook secret, public address for the API |
| S3 or R2 | Private bucket and a limited key |
| Virus scanning | A ClamAV server |
| Push to real phones | A key pair, HTTPS and a real device |
| Digital identity checks, electronic signatures | Agreements with providers, then an adapter for each |

[INTEGRATION_SETUP.md](INTEGRATION_SETUP.md) explains how to connect each one.
