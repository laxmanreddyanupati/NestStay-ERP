# NestStay ERP deployment

NestStay keeps its React/Vite luxury dashboard and ASP.NET Core 10 API. The API uses the existing SQL Server provider and Entity Framework Core migrations. This guide deploys the frontend as a Render Static Site and the API as a Render Docker Web Service, with Azure SQL Database as the database.

The Render Blueprint uses free Render instances. Free web services can sleep when idle and have limited resources; use them for evaluation, not a production workload with availability requirements. Azure SQL is external to Render and is not provisioned by this repository. Confirm Azure SQL pricing and availability in your Azure subscription before creating a database.

## What is stored where

- Application and resident records are stored in Azure SQL Database. The API does not store uploaded documents or business files on its local filesystem. Client-side exports download directly in the browser.
- Render free service filesystems are ephemeral. Do not write user uploads, generated reports, or durable application data into the container.
- ASP.NET Core Data Protection uses an ephemeral in-memory key provider. The app uses bearer JWTs rather than Data Protection cookies. Password reset tokens generated and consumed within one request work normally; any token that must survive a restart or move between instances will not. If persistent Data Protection tokens become a requirement, configure a shared durable key store (such as Azure Blob Storage with access restricted to the app) and protect the key ring with a managed key. That needs external storage and key-management resources, so this deployment does not create them.
- JWT signing uses `Jwt__Key`, which must remain unchanged across restarts. Render generates it in the Blueprint. Rotating it immediately invalidates active access tokens.

## Render services

1. Push this repository to GitHub and create a new Render Blueprint from that repository. Render reads `render.yaml` at the repository root.
2. The Blueprint defines:
   - `neststay-erp-web`: Static Site, free, build command `npm ci && npm run build`, publish directory `dist`.
   - `neststay-erp-api`: Docker Web Service, free, Dockerfile `src/NestStay.Api/Dockerfile`, context `.`, health check `/health`.
3. Render supplies HTTPS for the public static site and API URLs. Render injects `PORT`; do not set it manually. The API binds to `0.0.0.0:<PORT>`. Its container default is port `10000` for local Docker use.
4. Set the following variables on the services. The Blueprint marks values that depend on the newly created URLs or contain credentials as `sync: false`.

### API service: `neststay-erp-api`

| Variable | Value |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` (set by Blueprint) |
| `Jwt__Key` | Generated 256-bit secret (set by Blueprint). Keep it private and stable. |
| `ConnectionStrings__Default` | Azure SQL connection string shown below. Store as a secret in Render. |
| `Cors__AllowedOrigin` | Exact HTTPS origin of the static site, with no path or trailing slash, for example `https://neststay-erp-web.onrender.com`. |
| `DemoProvisioning__Enabled` | `false` by default. Enable only for the one-time demo setup described below. |
| `DemoProvisioning__OwnerEmail` | Only when provisioning a demo: owner email. |
| `DemoProvisioning__OwnerPassword` | Only when provisioning a demo: unique strong password, stored as a secret. |
| `DemoProvisioning__ResidentEmail` | Only when provisioning a demo: resident email. |
| `DemoProvisioning__ResidentPassword` | Only when provisioning a demo: unique strong password, stored as a secret. |

The API service URL follows its Render-assigned hostname, normally `https://neststay-erp-api.onrender.com`. Use the actual URL shown on the service page if Render assigns a different hostname.

### Static site: `neststay-erp-web`

| Variable | Value |
| --- | --- |
| `VITE_API_URL` | Public HTTPS API origin, for example `https://neststay-erp-api.onrender.com`. No `/api` suffix. |

`VITE_API_URL` is embedded into the browser bundle at build time. Redeploy the static site after changing it. The app accepts either a full `https://` URL or a hostname and defaults to `http://localhost:5050` only for local development.

The Blueprint adds a catch-all rewrite to `/index.html` so the React app can handle direct navigation and refreshes on client-side routes.

## Azure SQL setup

Create an Azure SQL logical server and database in your own subscription. Use a dedicated database for this deployment; the API migrations create and update its schema. In the Render API service page, open **Connect → Outbound** and add the listed regional ranges to the Azure SQL firewall. Default Render outbound ranges are shared with services in the same region and may change; revisit the allowlist when Render updates its ranges. Do not open the database to all public IPs for convenience. Dedicated Render outbound IPs require paid resources and are not part of this setup.

Set the API's `ConnectionStrings__Default` to this format, replacing every angle-bracket placeholder in the Render dashboard:

```text
Server=tcp:<server-name>.database.windows.net,1433;Initial Catalog=<database-name>;Persist Security Info=False;User ID=<database-user>;Password=<database-password>;MultipleActiveResultSets=False;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;
```

Use a least-privilege SQL login scoped to this database. Keep this connection string out of source control and build-time frontend variables. Azure SQL requires encrypted connections; the connection string keeps `Encrypt=True` and certificate validation enabled.

## Apply Entity Framework migrations

Production startup does not run migrations automatically. Apply the checked-in migrations once, before enabling demo provisioning or sending traffic. Run the command from a trusted machine that can reach Azure SQL and whose public IP is temporarily allowed by the Azure SQL firewall. Use a migration identity with schema-change permission, then use a lower-privilege runtime identity for Render if your operating process supports separate identities.

PowerShell example (enter values in your secure terminal; do not commit them):

```powershell
dotnet tool restore
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ConnectionStrings__Default = 'Server=tcp:<server-name>.database.windows.net,1433;Initial Catalog=<database-name>;Persist Security Info=False;User ID=<database-user>;Password=<database-password>;MultipleActiveResultSets=False;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;'
$env:Jwt__Key = '<temporary-random-value-at-least-32-bytes>'
dotnet ef database update --project src/NestStay.Infrastructure --startup-project src/NestStay.Api --configuration Release
Remove-Item Env:ConnectionStrings__Default
Remove-Item Env:Jwt__Key
Remove-Item Env:ASPNETCORE_ENVIRONMENT
```

The `dotnet-ef` version is pinned in `dotnet-tools.json`. Review new migration files before applying them. Render's free plan does not support a paid pre-deploy command, so migrations are deliberately a manual, controlled step instead of being run on every service start.

## Optional secure demo accounts

Production never creates demo data unless explicitly enabled. To provision a demo in a **new, empty, dedicated demo database**:

1. Apply the migrations above.
2. In the API service's Render Environment page, set `DemoProvisioning__Enabled=true` and provide `DemoProvisioning__OwnerEmail`, `DemoProvisioning__OwnerPassword`, `DemoProvisioning__ResidentEmail`, and `DemoProvisioning__ResidentPassword`. Use unique passwords, at least 12 characters, and keep them as Render secrets. Do not use credentials from local development.
3. Deploy/restart the API once. Provisioning is additive and does not reset existing account passwords. It creates synthetic sample property/resident data and the supplied owner and resident accounts; it does not copy local database contents.
4. After the successful health check, set `DemoProvisioning__Enabled=false`, remove the four provisioning credential variables, and redeploy. Share the credentials only through a private channel and ask each account holder to change their password.

Do not enable provisioning on a database that contains production residents. The demo setup is intended for a separate evaluation database.

## Local build and Docker checks

```powershell
npm ci
npm run build
dotnet restore src/NestStay.Api/NestStay.Api.csproj
dotnet publish src/NestStay.Api/NestStay.Api.csproj --configuration Release --no-restore --output .artifacts/api
docker build --file src/NestStay.Api/Dockerfile --tag neststay-api:local .
```

To run the container locally, provide `ConnectionStrings__Default` and `Jwt__Key` through your local environment and map port `10000`. Do not put production values in `.env` files committed to the repository.

## Deployment troubleshooting

- A failed `/health` check means the API process cannot connect to Azure SQL or the database is unavailable. Check the Render API logs, connection string, Azure SQL firewall ranges, and database schema.
- A browser CORS error means `Cors__AllowedOrigin` does not exactly match the static site's HTTPS origin. Update it and redeploy the API.
- A login failure after a restart may be caused by changing `Jwt__Key`, which invalidates issued tokens. Keep the generated value stable.
- A direct route returning a 404 should be covered by the `/*` rewrite in `render.yaml`; confirm that the Blueprint's route remains present.
- Free Render services can sleep while idle, so the first request after inactivity may take longer. Free instances are not intended for production availability guarantees.
