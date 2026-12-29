# NestStay Enterprise Migration Plan

## Analysis

The current workspace is a polished React/Vite dashboard with hard-coded data and local-only interactions in `src/main.tsx` and `src/styles.css`. It has no API client, routing, authentication, persistence, tests, or backend.

The ZIP is a functional Node/SQLite reference. Its key migration contract is in `server.mjs`, `public/app.js`, and `test/api.test.mjs`: owner/resident authentication, properties, rooms/beds, residents, invoices, partial payments, complaints, expenses, electricity, food, housekeeping, staff, visitors, laundry, inventory, notices, vacating, reports, public booking, duplicate-bed/invoice prevention, payment/deposit validation, and resident data scoping.

## Recommended implementation

1. Create a modular ASP.NET Core Web API solution using .NET 10, EF Core SQL Server, JWT access/refresh tokens, Swagger, ProblemDetails, structured logging, health checks, and rate limiting.
2. Use a shared-schema multi-tenant model. Resolve tenant from authenticated membership claims, never from an untrusted request body. Add `TenantId` to every business entity, EF global query filters, automatic tenant assignment, and cross-tenant integration tests.
3. Build domain/application/infrastructure/API projects with clean dependency direction. Model the reference workflows first: property/room/bed allocation, resident admission and checkout, invoice generation, bounded payments, deposit settlement, complaints, generic operational records, and booking enquiries.
4. Preserve the current React visual shell and refactor `src/main.tsx` into routed pages/components with typed API services. Replace all hard-coded data and toast-only actions with authenticated API calls and functional forms. Add owner/resident role-aware navigation and resident privacy scoping.
5. Add SQL Server migrations, deterministic development seed data, `.env.example`, Dockerfiles, `docker-compose.yml`, README setup instructions, xUnit API/application tests, and frontend Vitest/Playwright smoke coverage.

## Delivery phases

- Foundation: solution, projects, domain entities, DbContext, migrations, Docker SQL Server, seed data, health/Swagger.
- Identity and tenancy: registration/seed login, JWT rotation, roles, tenant context, policies, isolation tests.
- Core operations: properties, rooms/beds, residents, admission, transfer, checkout, dashboard reads.
- Finance: invoices, payments, deposits, reports and CSV/PDF-ready endpoints.
- Operations: complaints, expenses, electricity, mess, housekeeping, laundry, staff, visitors, inventory, notices, vacating, booking.
- Frontend integration and hardening: routing, API client, forms, loading/error states, responsive modules, tests and docs.

## Verification

Run `dotnet restore`, `dotnet build`, `dotnet ef database update` against local SQL Server, `dotnet test`, `npm install`, `npm run build`, `npm run test`, and Playwright smoke tests. Validate owner/resident authorization, cross-tenant reads/writes, duplicate bed allocation, duplicate invoices, payment overage, deposit refund bounds, checkout bed release, resident privacy, and public booking.

## Known local constraint

The workspace currently has no Git repository and no existing .NET solution. SQL Server/Docker availability must be verified locally; the code will provide a SQL Server Docker path and a clear fallback error if the daemon is unavailable.
