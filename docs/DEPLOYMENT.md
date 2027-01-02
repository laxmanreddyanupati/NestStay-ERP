# API settings

How to install, release, migrate and go back is in [DEPLOYMENT_GUIDE.md](../DEPLOYMENT_GUIDE.md), and backups are in [BACKUP_AND_RECOVERY.md](../BACKUP_AND_RECOVERY.md). This page lists the settings of the API itself. `docker-compose.prod.yml` fills in the first group for you.

| Setting | Needed | Value |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | Yes | `Production` |
| `Database__Provider` | Yes | `PostgreSQL` |
| `ConnectionStrings__Default` | Yes, secret | The guide shows one for Neon |
| `Jwt__Key` | Yes, secret | Random, at least 32 bytes. Changing it signs everyone out, cancels outstanding password links, and means entering the Razorpay keys again and turning push on again |
| `Cors__AllowedOrigin` | Yes | The app's exact HTTPS address, no trailing slash |
| `Database__AutoMigrate` | Only for the migration step | `true` lets `--migrate`, or a start, change the tables. In production nothing migrates without it, and a start with an unfinished migration stops |
| `ForwardedHeaders__Enabled` | Behind a proxy such as Nginx or Render | `true`, for exactly one proxy. Leave it out if callers can reach the API directly |
| `Mail__ApiKey`, `Mail__From` | For any email | Resend key and verified sender |
| `Mail__WebhookSecret` | For delivery reports | See [INTEGRATION_SETUP.md](../INTEGRATION_SETUP.md) |
| `WhatsApp__*`, `Push__*`, `Scan__*`, `Storage__RequireScan`, `Integrations__*` | No | See [INTEGRATION_SETUP.md](../INTEGRATION_SETUP.md) |
| `Storage__Provider` | No | `Database` (default), `S3`, or `Local` with the two settings below |
| `Storage__LocalRoot`, `Storage__Persistent` | With Local | An absolute folder, and `true` to confirm that it survives a new release. Not on Render, whose disk is erased |
| `Storage__S3__ServiceUrl`, `__Bucket`, `__AccessKey`, `__SecretKey` | With S3 | A private bucket |
| `Otp__Provider` | No | `Twilio`, or empty to hide mobile sign-in |
| `Otp__Twilio__AccountSid`, `__AuthToken`, `__From`, `__Approved` | With Twilio | From your Twilio account. `Approved` must be `true`, or the API does not start |
| `PlatformAdmin__Email`, `PlatformAdmin__Password` | Once | Creates the platform administrator. Remove both afterwards |
| `Automation__Enabled` | No | `false` stops scheduled work |
| `RateLimits__SignIn`, `__Accounts`, `__Public`, `__Integrations` | No | Requests a minute for each address. The defaults suit normal use |
| `Platform__Payments__*`, `Backup__*`, `App__Release` | No | What businesses pay NestStay, and the health page. See [SAAS_CONFIGURATION_GUIDE.md](../SAAS_CONFIGURATION_GUIDE.md) |
| `VITE_LANDING` (static site) | No | `website` shows the public website at the main address to signed-out visitors |
| `VITE_API_URL` (static site) | Yes | The API's HTTPS address. It is compiled in, so redeploy the app after changing it |

Changing the storage provider does not move existing files. Keep the old provider's settings until none are left.
