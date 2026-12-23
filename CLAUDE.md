# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Multi-tenant HCM for India (people, onboarding, time and leave, payroll, tax, billing): a .NET 10 minimal API, a Next.js 16 / React 19 web app, and PostgreSQL 16 with Row-Level Security.

## Git workflow

Never commit or push directly to `main`. For every change, create a feature branch from an up-to-date `main`, commit there, push the branch and open a pull request targeting `main`. If you are on `main` with uncommitted changes, create the branch before committing.

## Commands

```bash
# API on http://localhost:5000 (in-memory store, demo data, Swagger at /swagger)
dotnet run --project src/api/Hcm.Api --urls http://localhost:5000

# Web on http://localhost:3000 (NEXT_PUBLIC_API_URL is the API's address without /api/v1, fixed at build time)
cd src/web && npm ci && npm run dev
npm run lint && npm run typecheck && npm test && npm run build
npx vitest run tests/screens.test.tsx -t "payroll run"      # one test

# Full stack in containers. Needs .env, copied from .env.example with both keys filled in.
docker compose up -d --build

# API tests. HCM_TEST_POSTGRES adds the Postgres store, migrations and RLS (CI always sets it).
dotnet test IndiaHcmPlatform.sln
dotnet test IndiaHcmPlatform.sln --filter "Category=Unit"          # or Category=Integration
dotnet test IndiaHcmPlatform.sln --filter "FullyQualifiedName~PayrollTests"
HCM_TEST_POSTGRES="Host=localhost;Port=5432;Username=hcm;Password=hcm-dev-only;Database=postgres" \
  dotnet test IndiaHcmPlatform.sln --settings coverlet.runsettings --collect:"XPlat Code Coverage"
```

Do not run `npm run build` in `src/web` while `npm run dev` is running there. Both write `.next`, and the dev server breaks until it is restarted.

Running the API against Postgres from the host:

```bash
docker compose up -d postgres
ConnectionStrings__Hcm="Host=localhost;Port=5432;Database=hcm;Username=hcm;Password=hcm-dev-only" \
Security__DataKey="<any random 32+ characters, the same every time>" \
  dotnet run --project src/api/Hcm.Api --urls http://localhost:5000
```

Demo logins (seeded in Development unless `SeedDemo=false`), password `Demo@12345`. Workspace `technova-solutions`: `admin@` (owner, approves payroll), `priya@` (payroll admin, prepares it), `meera@` (HR), `vikram@` (manager), `asha@technova.example` (employee), `suresh@auditor.example`. Workspace `shree-manufacturing`: `admin@shree.example`.

## Architecture

Modular monolith; dependencies point inward: `Hcm.Api → Hcm.Infrastructure → Hcm.Application → Hcm.Domain`.

- `src/modules/Hcm.Domain/`: immutable records by area (`Identity`, `People`, `Time`, `Talent`, `Platform`, `Payroll`), the role → permission map (`Identity.cs`) and reference data. Tenant-owned records implement `ITenantOwned`.
- `src/modules/Hcm.Application/`: rules. `Stores.cs` has one interface for each area (`IPeopleStore`, `IPayrollStore`, …); a class asks only for the ones it uses. `PayrollService` works out pay, `PayrollFlow` moves a run through its steps, `ChangeService` handles salary, bank and tax changes that need a second person, `ComplianceService` makes filings from frozen payslips.
- `src/modules/Hcm.Infrastructure/`: `InMemoryStore.cs`, `PostgresStore.cs` (raw Npgsql SQL, no ORM), `Migrator.cs`, `Security.cs` (tokens, passwords, encryption), `Integrations.cs`, `DemoSeed.cs`.
- `src/api/Hcm.Api/`: `Program.cs` only wires things up. Endpoints are in `Endpoints/<Area>Endpoints.cs` with their request records on top; `Infrastructure/` has access rules, errors and setup.

`docs/PLAN.md` is the target design, not the current state. It describes EF Core, FluentValidation, Hangfire, Testcontainers and domain events, none of which exist here. Webhook addresses are stored but never called, and integrations only record interest. The README lists what is not built: keep it honest.

### Store selection
A non-empty `ConnectionStrings:Hcm` selects `PostgresHcmStore` and applies pending migrations at startup. Otherwise the in-memory store is used and data is lost on restart. Tests marked `[Stores]` run on both. HTTP tests use memory, or Postgres as the restricted role when `HCM_TEST_POSTGRES` is set.

### Startup checks
The API refuses to start with a missing, short or previously published `Auth:SigningKey` or `Security:DataKey`. Development and Testing without a database use a random key for each run.

### Tenant isolation
Isolation is enforced twice: every `IHcmStore` method filters on `tenantId`, and Postgres RLS policies compare `tenant_id` with `app.tenant_id`, which `PostgresHcmStore.Open(tenantId)` sets on each connection.

- `tenantId` always comes from the validated token (`user.TenantId`), or from the API key record for `/api/v1/public/*`. Never take it from request input.
- Another tenant's ID must return 404, not 403.
- RLS applies only when the DB role is neither the table owner nor a superuser. Production uses `hcm_app` (`db/app-role.sql`) with `ConnectionStrings:HcmMigrations` for the owner. The docker-compose role is the owner, so only the Postgres tests exercise RLS locally.
- API keys, refresh tokens, account links and workspace names are looked up before the tenant is known. That goes through the `SECURITY DEFINER` functions in migration `0012`, never through a weaker policy.

### Endpoint pattern
Endpoints are closed by default. Each one says who may call it, and takes the signed-in person as an `Actor`:

```csharp
group.MapPost("/{id:guid}/approve", async (Guid id, Actor me, PayrollFlow flow) => View(await flow.Approve(me, id)))
    .Needs(Permissions.PayrollApprove);          // any one of the permissions listed
```

`.AllowAnonymous()` needs a comment saying what protects it. `AccessTests` lists every endpoint with who may use it, so a new one has to be added there. Roles are read from the store on each request, so a change applies at once.

Self-service `/api/v1/me/*` endpoints return only data for the user's linked `EmployeeCode`; the `Employee` role has no permissions.

Broken rules throw: `Rule.Invalid`, `Rule.Forbidden`, `Rule.NotFound`, `Rule.Conflict`, or `Checks` for several fields at once. `ErrorHandler` returns `{ error, fields? }`. People read these messages, so say how to fix the problem. Sensitive writes call `audit.AddAudit(me.Audit(...))` with a title in plain words and no full PAN, bank or UAN number.

### Adding a tenant-owned resource
1. Record implementing `ITenantOwned` in the matching file in `Hcm.Domain`.
2. Methods on that area's store interface, implemented in **both** stores.
3. New numbered file in `db/migrations/` with `tenant_id`, per-tenant unique constraints, `ENABLE ROW LEVEL SECURITY` and a `tenant_isolation` policy (copy the pattern from `0001`). Applied files are tracked by name in `schema_migrations`, so never edit an existing one. Migrations are forward-only, expand-and-contract.
4. Endpoints in `Endpoints/<Area>Endpoints.cs`, and a line for each in `AccessTests.cs`.
5. A store round-trip and isolation test in `StoreUnitTests.cs`, plus an integration test that includes cross-tenant access.

### Payroll and tax
- Statutory values (slabs, PF, ESI, professional tax, cess) come from the tenant's versioned `TaxRuleSet`, and new code must not hardcode them. A law change is a new built-in version in `TaxRuleSet.IndiaVersions`; never edit an old one, because payslips refer to it. Record the source in `docs/TAX-RULES.md`.
- One run for each month, enforced by a unique constraint. Steps: `Preview → PendingApproval → Approved → Paid`, then shared. Whoever prepared a run cannot approve it. Once approved it is immutable, and the bank file, registers, returns and Form 130 figures are made from its stored payslips.
- Every step re-checks the status inside the write (`PayrollFlow`), so two people pressing at once can't both succeed.
- Salaries have an `EffectiveFrom` and are never overwritten.
- Money is always `decimal`; `TaxEngine.Round` rounds half-up to the rupee.

### Privacy
PAN, bank account and UAN numbers are encrypted with `ISecretBox` and shown as their last four characters. Showing one needs `paydetails.manage`, a reason and an audit entry. Aadhaar is never stored in full. API keys, refresh tokens and links are stored only as SHA-256 hashes. No PII in logs.

### External integrations
SSO, SMTP, Razorpay and the AI assistant are enabled by the `Sso:*`, `Smtp:*`, `Razorpay:*` and `Ai:*` config sections. Each has an explicit unconfigured path, which is what the tests cover.

### Web app
`app/(gate)` holds the pages before sign-in, and `app/(app)` the ones inside the frame (`components/shell.tsx`). `lib/api.ts` is the only place that calls the API: it adds the token, renews it once for all callers, and turns failures into `ApiError`. Pages load with `useData`, act with `useAction`, and read who is signed in with `useSession`. The API decides what is allowed; `can(...)` only hides what would fail.

The design guideline decides how it looks and reads. Build from `components/{ui,fields,overlays}.tsx` and the tokens in `app/globals.css`; do not add one-off colours or sizes.

- 360px first; bottom menu below 1024px and side menu above; targets of at least 44px; no text below 15px.
- One main button on a screen, and its label says what happens. Only `--brand` changes for each workspace.
- People are chosen with `PersonField`, never by typing a code. Every field has a visible label. Status is a word, never colour alone.
- Sentence case, plain words, no "please" or "successfully". Money through `rupees()`, dates through `lib/format.ts`.
- A page needs loading, empty, error and no-access states: `Load`, `State`, `NoAccess`.
- A new page goes into `NAV` in `lib/nav.ts`, which feeds the side menu, the More page, search and the access check.

## Testing and CI

- Every test class needs `[Trait("Category", "Unit")]` or `"Integration"`; CI selects by trait.
- Integration tests extend `IntegrationBase` (`TestSupport.cs`), which runs the app in the `Testing` environment: no demo seed, no rate limiting. Each test creates its own tenant on first use of `AdminToken()`. Use `Code("PREFIX")` for unique employee codes, and `World` for payroll rules without HTTP.
- CI fails if line coverage drops below `COVERAGE_MIN` in `.github/workflows/ci.yml`. Raise it as coverage grows; lowering it requires a note in `docs/TESTING.md`.
- Quarantine an intermittent test by adding `[Trait("Category", "Flaky")]` alongside its existing trait, with a comment linking the issue and a row in the `docs/TESTING.md` register. It must be fixed or deleted within two weeks.
