# Security

## Who can do what

| Role | Sees |
|---|---|
| Owner | Everything in their workspace |
| Manager | Assigned properties. Cannot add properties or rooms, manage staff, use automations or see the audit log |
| Accountant | Billing, payments, receipts, accounts, meters, books and reports for assigned properties. Cannot approve refunds or settlements, reverse receipts, give credits or see payment keys |
| Warden | Maintenance, visitors, incidents, housekeeping, laundry and parcels for assigned properties |
| Front desk | Booking enquiries, visitors, maintenance and laundry for assigned properties. Can hold a bed and record an advance, but cannot admit anyone or open resident records |
| Security, housekeeping, kitchen, maintenance | The modules in `StaffPermissions`, for assigned properties |
| Resident | Their own stay, money, requests and documents |
| Platform administrator | Every business's account, plan, billing and totals. No residents or records, unless an owner allows it for a limited time |
| Platform staff | The parts of the platform they were given. They cannot manage the team or the platform's rules |

Every action names the roles that may call it, and anything without a rule requires sign-in. [API.md](API.md) lists all endpoints. Tests call each one as every role.

An owner can limit a staff member to some of their role's modules at each property. Reading is limited by the query filter and writing by `RequireModule`. The limit covers record modules. A manager's access to rooms and residents at an assigned property cannot be reduced.

Workspace and property limits are applied by filters in `NestStayDbContext`, so ordinary queries cannot reach other data. Code that turns the filters off must name the workspace itself. `Users`, `RefreshTokens` and `OtpChallenges` have no filter.

## Sign-in

| Topic | Rule |
|---|---|
| Passwords | At least 12 characters with mixed types, hashed by ASP.NET Identity |
| Wrong guesses | Ten from one address for one account block that pair for 15 minutes. Each address also has a limit on sign-in attempts for all accounts together. Existing sessions continue |
| Temporary passwords | Work for 14 days. Nothing else can be opened until the person has chosen their own |
| Sessions | Access token 15 minutes; refresh token 14 days, stored hashed, replaced on each use |
| Copied refresh token | Using a replaced token again after 30 seconds ends that session |
| Ending access | Sign-out, password change or reset, a disabled account, a changed role and checkout all take effect on the next request |
| Two-step verification | Optional for owners and staff, with eight single-use recovery codes. An owner can reset it for staff, and the platform administrator for owners |
| Mobile code | Six digits, five minutes, five attempts, one a minute, five an hour. Only for residents the owner has approved. Someone given a temporary password must replace it first |
| Mobile-only accounts | No email and no password. The owner's approval creates the account and the first correct code activates it. A number opens one account across all workspaces, enforced by a unique user name, and is released when its resident moves out. Password sign-in is always refused for an account without a password |
| Number corrected by staff | Mobile sign-in stops until the owner approves the new number, so editing a profile cannot hand over an account |
| Codes | Never written to the log. The development mock is refused in production and with a database on another machine |
| Reset, activation and sign-up links | Work once, for 30 minutes. Sign-up does not create a tenant or owner until the inbox challenge is consumed. Tokens are in the part of the address browsers do not send to servers |
| New mobile number | A resident's number changes only after a code sent to the new number is entered. That code cannot be used to sign in, and a sign-in code cannot be used here |

Activation links go to the resident by email. If email is not configured, the owner is shown the link and must pass it on.

## Data

- **Files** must match their declared type. Names are rebuilt, storage locations are random, and every download is checked against its owner. No public links exist. A document can be opened through an address that works for two minutes, made only after that check.
- **Public property pages** return a fixed list of fields for a published property, and only photos the owner has approved. They never include room numbers, residents, notes or money owed. A test searches the response for planted private values.
- **Public forms** are limited per address and per phone number, have a field only automated form fillers complete, and refuse a form sent within two seconds. A repeat request from one phone number joins the open enquiry.
- **Registration and receipt links** carry 256 random bits. Only a SHA-256 hash is stored, a new link replaces the old one, and the token travels in a header, so it does not reach proxy logs. A registration link opens one registration in one workspace, can change it only while the property is waiting for the applicant, and stops at check-in, cancellation or expiry. After sending, it shows progress but no longer shows what was entered.
- **Imports** accept `.xlsx` and `.csv` up to 5 MB and 3,000 rows. A workbook's unpacked size is checked before it is opened, and formulas are not run. Uploaded rows are deleted once an import finishes, except rows with problems, which the error report needs.
- **Staff notes** marked for the owner are never returned to a manager.
- **Resident account ownership** is checked across all tenants before portal admission or activation. A resident record cannot attach another tenant's owner/staff email to a resident login.
- **Money and beds** change under a lock on the workspace, so two people cannot take the same bed or overpay an invoice. Unique indexes back this up.
- **Exports** cannot run spreadsheet formulas.
- **Logs** record routes and ids, not names, addresses, messages or tokens. An unexpected error is logged by its type and its place in the code, without its message.
- **Audit entries** are written in the same transaction as the change.

## The platform and its customers

- **Platform accounts** open nothing until two-step verification is on. The server refuses every other call, not just the screen. They cannot call owner, staff or resident endpoints, and no hostel role can call theirs.
- **There is no way to sign in as a customer.** Support can read four lists (properties, residents, invoices, imports) only while the owner's permission lasts, 72 hours at most. They cannot change anything. Each look is written in both audit logs.
- **Plans** are checked in one place on the server for every change. Reading is never blocked by a plan, and an ended or suspended account can still export its records.
- **Subscription payments** have their own keys, tables and webhook. One is counted only after the provider confirms the order, amount and currency, and a provider payment can be recorded once.
- **Ticket files** are private. Internal notes and their files are never sent to the customer.
- **Branding** accepts plain text, two colours with enough contrast, and a PNG or JPEG. No HTML or SVG is accepted.
- **System health** shows states, counts and error types. It never shows addresses, keys, error messages or stack traces.

## Messages and connected services

- **Keys** for email, WhatsApp, SMS, storage and push are server settings. Payment keys are encrypted in the database. No page or API returns any of them, and only owners see the Integrations page.
- **Reports from providers** count only with a valid signature over the exact body. Repeated, old and out of order reports change nothing.
- **Consent**: WhatsApp and SMS start off. A person must verify their number first, and a changed number needs new consent. Preferences are checked again just before sending.
- **Messages** never contain passwords or sign-in codes. Registration links are sent directly and not kept in the message history.
- **Push** wakes the device without any content. Addresses are encrypted, only known browser services are called, and signing out removes the device.
- **WhatsApp** uses only templates named in the server settings. Text written by an owner cannot choose the template, the sender or the address.
- **Agreements** record an acknowledgement and never call it a signature. **Identity checks** need consent, store no identity number and never report a result that no one gave.
- **Offline**, the app shows only a notice. It stores no records on the device and holds no changes to send later.

## Keeping local work away from real data

| Guard | Effect |
|---|---|
| Startup in production | Never migrates unless `Database__AutoMigrate=true`, wherever the database is. An unfinished migration stops the start |
| Startup in development | Migrates only a database on this machine, unless the same setting says so |
| `dotnet ef` | The same rule stops `database update` and other commands |
| Development on a hosted database | Starts with a warning. Demo data and mock codes stay off |
| Tests | Refuse any host other than this machine, and use a new database each time |

**VS Code can load `.env` into its terminals** (`python.terminal.useEnvFile` in `.vscode/settings.json`). If `.env` names a hosted database, `dotnet run` in that terminal uses it. Keep hosted settings out of `.env`, or turn that setting off.

## Known limits

- Tokens are kept in the browser's session storage, so a script running on the page could read them. The content security policy allows only the app's own scripts and Razorpay's payment window.
- Sign-in and rate limits are counted per API instance.
- Uploads are scanned for viruses only when a ClamAV server is connected. See [INTEGRATION_SETUP.md](../INTEGRATION_SETUP.md).
- A link signed by an S3 bucket works until it expires, two minutes at most, even if the person has signed out.
- Two-step verification is optional for owners and staff. It is enforced for platform accounts, and for reading `/metrics`.
- An owner can enter a stranger's email as a staff login, or a stranger's number for a resident. That gives no access to anyone's data, but the real person cannot then use that address for an account of their own until it is removed.
- A spreadsheet of up to 5 MB may unpack to 60 MB in memory. Only signed-in owners and managers can upload one.
- No real email, WhatsApp, SMS, payment, storage or push service has been contacted. Each was tested against a local stand-in.
