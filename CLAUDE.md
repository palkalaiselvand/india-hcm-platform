# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Multi-tenant HCM for India (HR core, onboarding, time/leave, payroll, tax, marketplace, billing): a .NET 8 minimal API, a Next.js 14 web app, and PostgreSQL 16 with Row-Level Security.

## Git workflow

Never commit or push directly to `main`. For every change, create a feature branch from an up-to-date `main`, commit there, push the branch and open a pull request targeting `main`. If you are on `main` with uncommitted changes, create the branch before committing.

## Commands

```bash
# API on http://localhost:5000 (in-memory store, demo data, Swagger at /swagger)
dotnet run --project src/api/Hcm.Api --urls http://localhost:5000

# Web on http://localhost:3000 (override the API with NEXT_PUBLIC_API_URL)
cd src/web && npm install && npm run dev
npm run build                 # also the only type check; no lint or test script exists

# Full stack in containers (Postgres, Redis, API, web)
docker compose up -d

# Tests
dotnet test IndiaHcmPlatform.sln
dotnet test IndiaHcmPlatform.sln --filter "Category=Unit"          # or Category=Integration
dotnet test IndiaHcmPlatform.sln --filter "FullyQualifiedName~StoreUnitTests.TenantUser_RoundTrip"
dotnet test IndiaHcmPlatform.sln --settings coverlet.runsettings --collect:"XPlat Code Coverage"
```

Running the API against Postgres from the host needs an **absolute** `MigrationsDir`. `dotnet run` sets the working directory to `src/api/Hcm.Api`, so the default `db/migrations` (and the command in `docs/DEPLOYMENT.md`) does not resolve, and startup skips migrations without an error:

```bash
docker compose up -d postgres
ConnectionStrings__Hcm="Host=localhost;Port=5432;Database=hcm;Username=hcm;Password=hcm-dev-only" \
MigrationsDir="<absolute repo path>/db/migrations" \
  dotnet run --project src/api/Hcm.Api --urls http://localhost:5000
```

Demo logins (seeded unless `SeedDemo=false`), password `Demo@12345`: workspace `technova-solutions` / `admin@technova.example`, and `shree-manufacturing` / `admin@shree.example`.

## Architecture

Modular monolith; dependencies point inward: `Hcm.Api → Hcm.Infrastructure → Hcm.Application → Hcm.Domain`. Each layer is a few large files rather than a folder per module.

- `src/modules/Hcm.Domain/Domain.cs`: immutable records (tenant-owned ones implement `ITenantOwned`), the role → permission map, and static reference data (leave quotas, default tax rules, pricing plans, marketplace catalogue).
- `src/modules/Hcm.Application/`: `IHcmStore` (the single persistence interface for everything), plus `AuthService`, `TenantOnboardingService`, `EmployeeImportService`, `TaxEngine`, `PayrollService`, `Totp`.
- `src/modules/Hcm.Infrastructure/`: `InMemoryHcmStore`, password hashing, JWT and `DemoSeed` in `Infrastructure.cs`; `PostgresHcmStore` (raw Npgsql SQL, no ORM) in `PostgresStore.cs`.
- `src/api/Hcm.Api/Program.cs`: all endpoints, grouped by `// ---- Section ----` comments, with request DTOs at the bottom. Much business logic lives inline in the handlers.

`docs/PLAN.md` is the target design, not the current state. It describes EF Core, FluentValidation, Hangfire, Testcontainers, domain events and per-module folders, none of which exist here. Redis is in docker-compose but unused, and webhook subscriptions are stored but never delivered.

### Store selection
A non-empty `ConnectionStrings:Hcm` selects `PostgresHcmStore` and applies pending migrations at startup. Otherwise the in-memory store is used and data is lost on restart. All tests use the in-memory store, so **`PostgresHcmStore` and the SQL migrations have no automated coverage**; changes there need a manual run against Postgres.

### Tenant isolation
Isolation is enforced twice: every `IHcmStore` method filters on `tenantId`, and Postgres RLS policies compare `tenant_id` with `app.tenant_id`, which `PostgresHcmStore.Open(tenantId)` sets on each connection.

- `tenantId` always comes from the validated token (`user.TenantId`), or from the API key record for `/api/v1/public/*`. Never take it from request input.
- Another tenant's ID must return 404, not 403.
- RLS only applies when the DB role is neither the table owner nor a superuser. The docker-compose role is both, so RLS is not exercised locally.
- `FindApiKeyByHash` and `FindRefreshToken` run before the tenant is known, on a connection with no tenant set. The RLS policies on those tables will block them under a restricted production role.

### Endpoint pattern
There is no ASP.NET authentication middleware. Each handler authorises itself, so an endpoint without this gate is public:

```csharp
var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
if (gate != Results.Empty) return gate;
```

Self-service `/api/v1/me/*` endpoints use `DbUser(...)` instead and return only data for the user's linked `EmployeeCode`; the `Employee` role has no permissions. Errors are returned as `{ error = "..." }`. Sensitive writes call `store.AddAudit(...)`.

### Adding a tenant-owned resource
1. Record implementing `ITenantOwned` in `Domain.cs`.
2. Methods on `IHcmStore`, implemented in **both** stores.
3. New numbered file in `db/migrations/` with `tenant_id`, per-tenant unique constraints, `ENABLE ROW LEVEL SECURITY` and a `tenant_isolation` policy (copy the pattern from `0001`). Applied files are tracked by name in `schema_migrations`, so never edit an existing one. Migrations are forward-only, expand-and-contract.
4. Endpoints in `Program.cs`.
5. A store round-trip and isolation test in `StoreUnitTests.cs`, plus an integration test that includes cross-tenant access.

### Payroll and tax
- Statutory values (slabs, PF, ESI, professional tax, cess) come from the tenant's versioned `TaxRuleSet`, and new code must not hardcode them. `PUT /api/v1/tax/rules` publishes a new version; `TaxRuleSet.IndiaDefault()` is the fallback.
- A run is created as `Preview` with payslip snapshots and the rule version used. Once `Approved` it is immutable. The bank file and payroll CSV use those stored payslips.
- Known gaps in the compliance endpoints: the registers hardcode the PF wage ceiling (15000) and employer ESI rate (3.25%) and take PF wage and state from *current* salaries, and Form 16 is computed entirely from current salary and rules. Neither is reproducible from the frozen run.
- Money is always `decimal`; `TaxEngine.Round` rounds half-up to the rupee.

### Privacy
PAN/Aadhaar numbers are masked with `Masking.Mask` before storage. API keys and refresh tokens are stored only as SHA-256 hashes. No PII in logs.

### External integrations
SSO, SMTP, Razorpay and the AI assistant are enabled by the `Sso:*`, `Smtp:*`, `Razorpay:*` and `Ai:*` config sections. Each has an explicit unconfigured path, which is what the tests cover.

### Web app
Client-rendered pages in `src/web/app/*/page.tsx` call the API directly with a bearer token from `localStorage` (`hcm_token`) via `authHeaders()` in `lib/api.ts`. Most pages define their own small `call()` helper. Styling is plain CSS using the tokens and classes in `app/globals.css`: design for 360px first, bottom nav below 1024px and sidebar above, touch targets of at least 44px, and tenant branding only through `--brand`. A new page also needs adding to `NAV` in `app/layout.tsx` and `LINKS` in `app/more/page.tsx`. `lib/i18n.ts` has English/Hindi/Tamil strings but no page uses it yet.

## Testing and CI

- Every test class needs `[Trait("Category", "Unit")]` or `"Integration"`; CI selects by trait.
- Integration tests extend `IntegrationBase` (`TestSupport.cs`), which runs the app in the `Testing` environment: no demo seed, no rate limiting. Each test creates its own tenant on first use of `AdminToken()`. Use `Code("PREFIX")` for unique employee codes.
- CI fails if line coverage drops below `COVERAGE_MIN` in `.github/workflows/ci.yml`. Raise it as coverage grows; lowering it requires a note in `docs/TESTING.md`.
- Quarantine an intermittent test by adding `[Trait("Category", "Flaky")]` alongside its existing trait, with a comment linking the issue and a row in the `docs/TESTING.md` register. It must be fixed or deleted within two weeks.
