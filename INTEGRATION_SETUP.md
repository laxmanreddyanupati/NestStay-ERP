# Integration setup

How to connect NestStay to outside services. NestStay works without any of them: messages appear inside the app, files stay in the database, and payments are recorded by hand.

Put these settings on the API server, for example in Render's environment page. Never put them in the repository or in the app. `.env.example` lists every name. Restart the API after a change.

**Use test accounts first.** Connect a service on a staging copy, set `Integrations__<Key>__Sandbox=true`, and message only numbers and addresses you own. The keys are `Email`, `WhatsApp`, `SMS`, `Push` and `Storage`. The setting is only a label on the **Integrations** page. Without it, a connected service is shown as Production.

After each change, open **Integrations** and choose **Test connection**. It asks the provider a question that sends nothing and charges nothing. The Web push test only checks the keys on the server.

## Readiness

Checked on 2027-01-02.

| Word | Means |
|---|---|
| Implemented | The code is finished |
| Contract tested | That code was run against a local stand-in that answers as the provider's documentation describes. It does not prove that the real service accepts your account |
| Sandbox, Live verified | It was run with the provider's test account, or a real one |
| Unconfigured | It waits only for your account and settings. Until then it is off and sends nothing |
| Blocked | It also needs a contract with a provider, and then code for that provider |

| Service | Implemented | Contract tested | Sandbox | Live verified | Now | You need |
|---|---|---|---|---|---|---|
| Razorpay, residents' rent | Yes | Yes | No | No | Unconfigured | Test keys, then live keys, and a public webhook address |
| Razorpay, subscriptions | Yes | Yes | No | No | Unconfigured | The platform's own keys |
| WhatsApp, Meta Cloud API | Yes | Yes | No | No | Unconfigured | Verified business, number, token, approved templates |
| SMS and sign-in codes, Twilio | Yes | Yes | No | No | Unconfigured | Account, sender, DLT registration in India |
| Email, Resend | Yes | Yes | No | No in this work | Unconfigured here | API key, verified domain, webhook secret |
| File storage, S3 or R2 | Yes | Yes, with a local S3 server | No | No | Unconfigured | Private bucket and a key limited to it |
| Web push | Yes | Yes | Not offered by browsers | No | Unconfigured | A key pair you create yourself |
| Virus scanning, ClamAV | Yes | Yes | Not offered | No | Unconfigured | Your own ClamAV server |
| Digital identity checks | Connection point only | Yes, the connection point | No | No | Blocked | Agreement with an authorised provider, then an adapter |
| Electronic signatures | Connection point only | Only that it stays off | No | No | Blocked | Agreement with a provider, then an adapter |

In production the API refuses to start with mock sign-in codes, and there is no mock for payments or identity checks.

## Email

| Setting | Value |
|---|---|
| `Mail__ApiKey` | Resend API key. A key that may only send is enough |
| `Mail__From` | Such as `NestStay <hello@example.com>`, on a domain verified in Resend |
| `Mail__WebhookSecret` | The signing secret of the webhook below |
| `Cors__AllowedOrigin` | Already needed by the API. Links in emails use it |

In Resend, add a webhook to `https://<api>/api/public/delivery/email` for delivered, opened, bounced, failed and complained events. Without it, messages stay at "Sent", and a bounce cannot start the second channel.

## WhatsApp

You need a verified Meta business with a WhatsApp number, and a template approved by Meta for each message you want to send. NestStay never sends free text.

| Setting | Value |
|---|---|
| `WhatsApp__Approved` | `true`, once the business and templates are approved. Nothing is sent before that |
| `WhatsApp__GraphVersion` | A version Meta currently supports, such as `v21.0` |
| `WhatsApp__PhoneNumberId` | The number's ID, not the number itself |
| `WhatsApp__AccessToken` | A permanent system user token |
| `WhatsApp__AppSecret` | Checks that delivery reports come from Meta |
| `WhatsApp__VerifyToken` | Any long random text. Enter the same text at Meta |

In Meta's app settings, set the webhook address to `https://<api>/api/public/delivery/whatsapp`, and subscribe to `messages`.

Then connect each approved template:

```text
WhatsApp__Templates__rent-due__Name=rent_due_reminder
WhatsApp__Templates__rent-due__Language=en
WhatsApp__Templates__rent-due__Variables=name,detail
```

`Variables` fills `{{1}}`, `{{2}}` and so on, in that order. Choose from `name`, `workspace`, `property`, `detail` and `link`. A message without a connected template is marked "Blocked".

| Template key | Message |
|---|---|
| `rent-due`, `overdue`, `invoice`, `receipt` | Rent and payments |
| `invitation` | Registration link. Include `link` |
| `booking`, `check-in`, `registered`, `checkout` | Arriving and leaving |
| `maintenance`, `food`, `announcement`, `alert` | Daily life |
| `agreement`, `settlement`, `report`, `summary` | Documents and figures |

People receive WhatsApp messages only after verifying their number and agreeing in the app. For a registration link, staff confirm that the person agreed.

## SMS and sign-in codes

| Setting | Value |
|---|---|
| `Otp__Provider` | `Twilio` |
| `Otp__Twilio__AccountSid`, `Otp__Twilio__AuthToken`, `Otp__Twilio__From` | From your Twilio account |
| `Otp__Twilio__Approved` | `true`, once the sender and its texts are approved |

In India, register the sender and the exact text of every message with a DLT operator, or carriers will drop it. The text comes from **Communications**, so register it again if you change a template that uses SMS.

`Otp__Provider=Mock` shows codes on screen. The API accepts it only in Development with a database on the same machine.

## Online payments

Keys are entered in the app, under **Online payments**, and stored encrypted. They are never shown again.

1. Enter the Razorpay **test** key, its secret and a webhook secret.
2. In Razorpay, add a webhook with the address shown on that page.
3. Make a test payment, a failed payment and a refund. Check that each one appears under **Reconciliation**.
4. Only then replace the keys with live ones. The API refuses live keys when it runs in Development.

## File storage

| Setting | Value |
|---|---|
| `Storage__Provider` | `S3`, also for Cloudflare R2 and other compatible services |
| `Storage__S3__ServiceUrl` | The provider's S3 address, without the bucket name |
| `Storage__S3__Bucket` | A **private** bucket. Turn off all public access |
| `Storage__S3__AccessKey`, `Storage__S3__SecretKey` | A key that can read, write, list and delete in this bucket only |
| `Storage__S3__Region` | Only if the provider asks for it. For R2, use `auto` |

Nothing in the bucket is public. To show a document, the API checks who is asking, then signs an address that works for two minutes. An address already opened stays valid until it expires, even if the person signs out.

### Moving existing files

Changing the provider affects new uploads only.

| Files are now in | What to do |
|---|---|
| The database | Nothing. They stay there and still open |
| Another bucket, or a local folder | Copy everything to the new bucket with the same names, for example with `rclone copy`, before you change the setting |

Then open **Integrations** and choose **Check stored files**. It must report no missing files. Keep the old copy until you have a backup of the new one. Copying moves residents' documents to another company, so agree on that first.

### Backup

Back up the database and the bucket at about the same time. Turn on versioning in the bucket, so a deleted file can be restored. A database backup holds only the names of files kept in a bucket.

To rehearse a restore, restore both copies to a test server and choose **Check stored files**.

## Virus scanning

| Setting | Value |
|---|---|
| `Scan__ClamAv__Host`, `Scan__ClamAv__Port` | Your own ClamAV server. The port is normally 3310 |
| `Storage__RequireScan` | `true` stops the API from starting without a scanner |

Keep ClamAV on a private network, because its connection is not encrypted. An upload is refused when the scanner finds something or does not answer.

## Web push

Create a key pair once. Changing it later means everyone must turn notifications on again.

```bash
node -e "const e=require('crypto').createECDH('prime256v1');e.generateKeys();console.log('PublicKey',e.getPublicKey('base64url'));console.log('PrivateKey',e.getPrivateKey('base64url'))"
```

If the private key does not have 43 characters, run it again.

| Setting | Value |
|---|---|
| `Push__Enabled` | `true` |
| `Push__Subject` | `mailto:` and an address where browser makers can reach you |
| `Push__PublicKey`, `Push__PrivateKey` | The pair you created |

The app must be served over HTTPS. Each person then turns notifications on for their own device. On an iPhone, they must add the app to the home screen first. A push only says that there is something new, so no personal details pass through the browser's push service.

## Digital identity and signatures

Both need an agreement with a provider, and then code for that provider: a class that implements `IKycProvider` or `IESignatureProvider` in `src/NestStay.Api/Modules/Agreements/Providers.cs`. Until then:

- Owners review identity documents themselves, after the resident agrees. The result says "Manually accepted", never "Verified".
- Residents acknowledge an agreement in the app. That is recorded with a date, but it is **not** an electronic signature.

Do not check Aadhaar numbers by any other route. Ask a lawyer which method your business may use.

## When something does not work

| You see | Check |
|---|---|
| "Blocked" in the message history | The service is not connected, or WhatsApp has no approved template for that message |
| "Suppressed" | The person opted out, left, or changed their number |
| "DeadLetter" | Five attempts failed. Fix the cause, then open **Communications** and choose **Try failed messages again** |
| "Sent" but never "Delivered" | The webhook address and its secret |
| Nothing is sent at all | The automation is off, or the server was asleep |

**Changing `Jwt__Key` also locks what was encrypted with it.** You must enter the Razorpay keys again, and everyone must turn push notifications on again.
