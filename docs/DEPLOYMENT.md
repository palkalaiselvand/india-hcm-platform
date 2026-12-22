# Deployment — India region

Target: Azure Container Apps (Central India) or AWS ECS (Mumbai).
Data residency in India for DPDP compliance.

## Services
- `api` — ASP.NET Core container (root Dockerfile), port 8080
- `web` — Next.js container (src/web/Dockerfile), port 3000
- PostgreSQL 16 (managed, India region, PITR backups)
- Redis (Phase: background jobs)

## Configuration (secrets in Key Vault / Secrets Manager, never in repo)
- `ConnectionStrings__Hcm` — PostgreSQL connection for a NON-superuser app
  role (RLS must apply; never use the table owner in production)
- `Auth__SigningKey` — 32+ char secret
- `SeedDemo=false` in production
- `MigrationsDir=db/migrations` — migrations run once at startup,
  tracked in `schema_migrations`

## Release rules
- Weekly release, canary/blue-green, auto-rollback on health failure
- Payroll freeze: no risky deploys in last 3 days of month
- Expand-and-contract migrations only (zero downtime)

## Local full stack
```bash
docker compose up -d postgres redis
ConnectionStrings__Hcm="Host=localhost;Port=5432;Database=hcm;Username=hcm;Password=hcm-dev-only" \
  dotnet run --project src/api/Hcm.Api --urls http://localhost:5000
```
