# NestStay SaaS configuration guide

For the person who runs the NestStay platform: how to open it to paying customers, and what each setting does. Hostel owners use [USER_GUIDE.md](USER_GUIDE.md). Server settings for everything else are in [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md).

## First steps

Do these in order. Customers can use a trial after step 2 and pay after step 5.

1. **Create the first administrator.** Set `PlatformAdmin__Email` and `PlatformAdmin__Password`, start the API once, and remove both settings.
2. **Sign in and set up two-step verification.** Nothing else opens until it is on. Keep the recovery codes somewhere safe.
3. **Platform settings:** enter the seller's name, address and GSTIN, the tax rate, the support email and how to pay by bank transfer. Tax starts at 0%. Ask your accountant what applies to you.
4. **Plans:** the trial is published. Starter, Professional, Business and Enterprise are drafts **without prices**. Set a price and the limits, then tick Published. The limits in the drafts are suggestions.
5. **Payments:** connect a Razorpay test account (below), or accept bank transfers only.
6. **Team:** add the people who help you, each with only the permissions they need.

Workspaces that existed before this version become **Founding customers**: every feature, no limits, no price and no end date. Nothing changes for them until you or they choose a plan.

## Team permissions

| Permission | Opens |
|---|---|
| Overview | Totals and platform analytics |
| Businesses | Accounts, approval, suspension, verification and trial extensions |
| Billing | Subscription invoices, payments, credit, refunds and free plans |
| Plans and offers | Plans, prices, promo codes and referrals |
| Support | Tickets, and a customer's records while the owner allows it |
| Announcements and enquiries | Messages to customers, and enquiries from the website |
| System health | The health page and retries |
| Audit | What platform staff did |

Only a full administrator can manage the team and the platform settings. There is no way to sign in as a customer.

## Plans

| Field | Meaning |
|---|---|
| Price a month, price a year | Leave one empty if the plan is not sold that way. A plan without any price is not on the website |
| Properties, beds, staff accounts, storage, messages a month, automations at once | Empty means no limit |
| Modules | What can be added or changed. Records of a module that is not included stay readable |
| Extras | Advanced automation, business analytics, own branding, own web address, priority support |
| Only for one business | A custom plan that nobody else sees |
| Published | Customers can choose it |

**Customers keep what they agreed to.** Each subscription holds its own copy of the price, limits and modules. Changing a plan affects new customers. Existing ones see the new terms and can accept them, from their next period.

A customer cannot move to a plan that is too small for what they use. NestStay lists what is over the limit.

## What happens over time

| When | What happens | Setting |
|---|---|---|
| Registration | The trial starts at once, or after your approval | Approve each new business |
| Before a period ends | The renewal invoice is made | 10 days |
| 7, 3 and 1 days before the end | The owner is reminded in the app and by email | Remind, days before |
| A paid period ends unpaid | "Payment due". Everything still works | 7 days of grace |
| Grace ends, or a trial ends | The workspace becomes read-only. Owners can read, export, pay and ask for help | |
| The owner pays | Everything opens again | |
| 80% of a limit | The owner is told once | Warn about a limit at |
| A solved ticket is quiet | It closes | 7 days |

Nothing is deleted at any of these steps, or when you suspend or archive a business. No customer is charged automatically: each renewal is paid by the owner.

These steps run inside the API, every five minutes, while it is awake. They need `Automation__Enabled`, which is on unless you set it to `false`. On a server that sleeps, they wait.

## Subscription payments

The keys are separate from the keys your customers use for rent. NestStay never mixes the two.

| Setting | Value |
|---|---|
| `Platform__Payments__KeyId` | Your own Razorpay key. Start with `rzp_test_…` |
| `Platform__Payments__Secret` | Its secret |
| `Platform__Payments__WebhookSecret` | A long random text that you also enter at Razorpay |
| `Platform__Payments__AllowLive` | `true` is needed before a live key is used. Live keys are ignored without it, and always in Development |

At Razorpay, add a webhook to `https://<your API>/api/public/platform-gateway` for `payment.captured`, `order.paid`, `payment.failed`, `refund.processed` and `refund.failed`.

An invoice is paid only when Razorpay confirms the order, the amount and the currency. A payment that does not match is marked "To check" and opens nothing. Money that arrives for a cancelled invoice is kept as the customer's credit.

**Without keys,** owners see your bank instructions. When the money is in your account, open the business, Billing, and record the payment with the bank's reference.

**Refunds** are made by a person with the Billing permission. Online payments go back through Razorpay. For a bank transfer, send the money first and enter the reference. A refund does not change the plan.

## Codes and referrals

- A promo code can have dates, a number of uses, chosen plans, a largest discount, and a limit to first-time or referred customers. Each business can use a code once. It applies to one invoice.
- Every business has a referral link. Registrations with the referrer's own email or phone are refused, as are more than 10 a day with one code.
- **No reward is paid.** To reward referred customers, make a code for "Referred customers only". Rewards for the referrer need your business rules first.

## Customers' branding

A plan with **Own branding** lets the owner replace the name, colours and logo in the resident portal, property pages, invoices, receipts, agreements and emails. The logo appears on screens, not in PDF files. Colours that would make text hard to read are refused. Without this extra, residents see NestStay. Invoices already issued keep the brand they were issued with.

**Own web address:** the owner enters a name and adds a TXT record at their DNS provider. You look the record up and confirm it under Businesses. NestStay changes no DNS and serves no customer domain by itself. Pointing the domain and its certificate to the app is work for your host.

## Suspending a business

Businesses, open one, Suspend, and give a reason. Staff and residents lose access at once. The owner can still sign in to see the reason, pay, download the records and write to support. Reactivate opens everything again.

## Looking at a customer's records

You cannot, until the owner allows it on their Account page, for 4 hours to 3 days. You can then read lists of properties, residents, invoices and imports, and change nothing. Each look is written in both audit logs.

## The website

It is at `#/welcome`. To show it to everyone who opens your main address signed out, build the app with `VITE_LANDING=website`. Plans come from your published plans. Enquiries arrive under Enquiries.

## System health

| Setting | Shows |
|---|---|
| `App__Release` | A release name, such as a commit |
| `Backup__StatusFile` | The path of a text file that holds the time of the last good backup, for example `2027-01-02T03:00:00Z`. Your backup job writes it |
| `Backup__MaxAgeHours` | After how many hours a backup is late. 26 by default |

On your own server, `docker-compose.prod.yml` makes the backups and writes this file. Elsewhere your own backup job must write it, or the page says "Not known". Request counts and recent errors start again when the server restarts.

## Before you take real money

1. Buy, fail, refund and renew once with Razorpay test keys.
2. Check the invoice text and tax with your accountant.
3. Publish your terms, privacy and refund policies. They are not part of NestStay.
4. Connect email. Renewal reminders and sign-up links depend on it.
5. Keep the API awake.
6. Set live keys and `Platform__Payments__AllowLive=true`.
