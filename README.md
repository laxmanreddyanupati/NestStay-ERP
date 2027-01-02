# NestStay

Property management for PG, hostel and co-living businesses: enquiries, online registration, beds, residents, rent, deposits, maintenance, staff, a public page for each property and a resident portal.

One ASP.NET Core 10 API, one React app and one PostgreSQL database.

## Run it locally

You need Docker, the .NET 10 SDK and Node 22 or later.

```bash
npm ci
npm run db:up                       # local PostgreSQL in Docker
dotnet run --project src/NestStay.Api --urls http://localhost:5050
npm run dev                         # http://localhost:5173
```

The first start creates the tables and a demo workspace. It also logs two `Failed executing DbCommand` lines for `__EFMigrationsHistory`, because that table does not exist yet. They are harmless. The sign-in page is filled in for you: `owner@neststay.local` / `NestStay@123`, or `resident@neststay.local` / `Resident@123`.

**Check which database you are using.** An environment variable such as `ConnectionStrings__Default` overrides the local settings. If it points at a hosted database, the API will not create demo data, use mock OTP or migrate. With migrations pending, it refuses to start.

## Common tasks

| Task | Command |
|---|---|
| Type check and build the app | `npm run build` |
| Start the test services | `npm run db:test` |
| App unit tests | `npm test` |
| API tests | `npm run test:api` |
| Browser tests | `npm run test:e2e` |
| Load test | `npm run test:load` |
| Check one image, migrations and backups | `bash scripts/verify-deployment.sh` |
| Check the whole production server | `bash scripts/verify-production.sh` |

On Windows, run the `bash` scripts from Git Bash.

## Documentation

| To | Read |
|---|---|
| Use the app | [USER_GUIDE.md](USER_GUIDE.md) |
| Install, release, migrate, go back | [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md), settings in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) |
| Back up and restore | [BACKUP_AND_RECOVERY.md](BACKUP_AND_RECOVERY.md) |
| Connect email, WhatsApp, SMS, payments, storage and push | [INTEGRATION_SETUP.md](INTEGRATION_SETUP.md) |
| Run the platform: plans, customers, subscription payments | [SAAS_CONFIGURATION_GUIDE.md](SAAS_CONFIGURATION_GUIDE.md) |
| See whether it is ready, and what is new | [PRODUCTION_READINESS_REPORT.md](PRODUCTION_READINESS_REPORT.md), [RELEASE_NOTES.md](RELEASE_NOTES.md) |
| Review security, speed and test results | [SECURITY_REPORT.md](SECURITY_REPORT.md), [PERFORMANCE_REPORT.md](PERFORMANCE_REPORT.md), [TESTING_REPORT.md](TESTING_REPORT.md) |
| Find your way around the code | [ARCHITECTURE.md](ARCHITECTURE.md), [DATABASE_DESIGN.md](DATABASE_DESIGN.md) |
| Call the API | [docs/API.md](docs/API.md), [API_SPECIFICATION.md](API_SPECIFICATION.md) |
| Understand access and run the tests | [docs/SECURITY.md](docs/SECURITY.md), [docs/TESTING.md](docs/TESTING.md) |
| Look up earlier work | Trackers: [1](IMPLEMENTATION_TRACKER.md), [2](PHASE_2_TRACKER.md), [3](PHASE_3_TRACKER.md), [4](PHASE_4_TRACKER.md), [5](PHASE_5_TRACKER.md), [6](PHASE_6_TRACKER.md), [7](PHASE_7_TRACKER.md). Reports: [2](PHASE_2_IMPLEMENTATION_REPORT.md), [3](PHASE_3_IMPLEMENTATION_REPORT.md), [4](PHASE_4_IMPLEMENTATION_REPORT.md), [5](PHASE_5_IMPLEMENTATION_REPORT.md), [6](PHASE_6_IMPLEMENTATION_REPORT.md) |
