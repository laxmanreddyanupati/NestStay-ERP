# Security report

Review of NestStay for the Phase 7 release, 2027-01-02. [docs/SECURITY.md](docs/SECURITY.md) describes how access and data protection work. This report says what was checked, what was fixed and what remains.

All tests ran against throwaway servers and databases on one computer. No outside penetration test has been done, and none of the checks touched the hosted system.

## Result

No critical or high weakness is known in the code. **Three actions outside the code are still open:**

| Action | Why | Who |
|---|---|---|
| **Give the hosted database a new password** | Required before this release goes live. Development computers must not hold the live one | Owner of the database account |
| **Keep copies of real data encrypted and off development computers** | The nightly backup is encrypted. A copy made by hand is not | Everyone with access to the database |
| **Turn on two-step verification for every owner** | It is optional for owners and staff. The platform team must use it already | Each owner |

To change the password: create the new one at the provider, enter the new connection string in Render, restart the API, check `/ready`, then remove the old string from every `.env` file.

## What was checked

| Area | Status | Evidence |
|---|---|---|
| Account takeover reported earlier (a resident login attached to someone else's email) | VERIFIED fixed | `ABorrowedEmailNeverReachesAnotherAccount` and the activation tests |
| Password reset | VERIFIED | A link works once, for 30 minutes, and ends all sessions. An owner can reset only their own staff and residents |
| Ending sessions | VERIFIED | Sign-out, a new password, a changed role, a disabled login and a checkout take effect on the next request |
| Refresh tokens | VERIFIED | Stored hashed, replaced at each use. Reusing an old one ends the session |
| Two-step verification | VERIFIED | The server refuses everything else to a platform account without it |
| Mobile codes | VERIFIED with a stand-in for the SMS service | Five minutes, five attempts, one a minute, five an hour |
| Guessing passwords | VERIFIED | Limits for each address and account, and for each address over all accounts |
| One business reading another's data | VERIFIED | Every endpoint is called with another workspace's ids |
| One property reading another's data | VERIFIED | The same for staff with other properties |
| Roles | VERIFIED | Every endpoint is called as every role. A new endpoint fails the tests until its roles are listed |
| SQL injection | VERIFIED by review | EF Core builds the queries with parameters. The four written by hand (a health check and the workspace lock) take no text from people |
| Cross-site scripting | VERIFIED | React escapes text, no HTML is accepted from people, and the content security policy refuses outside scripts |
| Cross-site request forgery | NOT APPLICABLE | Sessions travel in a header that a browser never adds by itself. No cookies are used |
| CORS | VERIFIED | Only the app's own address |
| Uploads | VERIFIED | Type checked by content, size limited, random storage names |
| Private documents | VERIFIED | Ownership is checked for each download. Opening one makes an address that works for two minutes |
| Webhooks | VERIFIED with stand-ins | A wrong signature, a repeat or an old report changes nothing |
| Secrets in logs | VERIFIED | Tests plant secrets and search the logs. Nginx does not log addresses |
| Security headers | VERIFIED | Checked on the running production containers. Every owner page, the exports and a stored PDF work with the policy on |
| Mock services in production | VERIFIED | The API refuses to start with mock codes, a weak key or unconfirmed local storage |
| Known weaknesses in packages | VERIFIED | `npm audit` and `dotnet list package --vulnerable`: none |
| Secrets in Git | VERIFIED | All 645 files of the commit and all earlier text files in the history were searched for the real database password, its address and twelve kinds of keys. Only two made-up values in tests match |

## Fixed in this release

| Before | Now |
|---|---|
| One address could try one common password on many accounts | A limit for each address covers all accounts |
| A temporary password worked until it was used | It stops after 14 days |
| A resident with a temporary password could use some calls before changing it | Nothing opens until it is changed |
| `/metrics` opened with a password alone | It needs two-step verification, and Nginx does not pass it on |
| Staff lists could name staff of other properties | Managers see only people of their own properties |
| A customer could see which support person handled a ticket internally | They see the status only |
| A domain could be blocked by someone who had not proved they own it | Only a checked domain is taken |
| An older public enquiry page showed room numbers and had no protection against automated use | Both are fixed |
| Payment errors wrote complete error texts to the log | Only the type of error is written |
| Starting the API could migrate a production database whose server had a local name | Production never migrates at start |
| The API container's files belonged to an administrator | It runs without root rights, cannot change its files and has limits |

## Accepted risks

| Risk | Why it is accepted |
|---|---|
| An owner can enter a stranger's email or phone number | No data is opened by it. The stranger cannot use that address for their own account until it is removed |
| Session tokens are in the browser's session storage | A script on the page could read them, so the policy allows no outside scripts except the payment window |
| Limits are counted in one API's memory | Run one API container. More need shared counting first |
| Viruses are found only with a ClamAV server | Files are never run or opened on the server |
| A 5 MB workbook can take 60 MB of memory | Only signed-in owners and managers can upload it |

## At deployment

- The API trusts one proxy. With Cloudflare or another proxy in front of Nginx, all visitors share one address and one limit. Set that up before going live.
- Check the address in the audit log after the first sign-in, as [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md) describes.
- Have the live system tested by an outside specialist before you take money from businesses you do not know.
