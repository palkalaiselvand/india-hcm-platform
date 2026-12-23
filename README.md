# India HCM Platform

Multi-tenant, device-responsive, end-to-end HCM for India:
HR Core, Onboarding, Time & Leave, Payroll, Tax & Compliance,
integration Marketplace, and Security.

**Tenancy:** shared application + shared PostgreSQL database; every
customer's data isolated by `tenant_id`, enforced by app-level filtering
**and** PostgreSQL Row-Level Security. The tax module is fully
customisable — statutory rules are effective-dated data, not code.

📋 Full build plan: [`docs/PLAN.md`](docs/PLAN.md) ·
Architecture decision: [`docs/adr/0001`](docs/adr/0001-modular-monolith-shared-db-tenancy.md)

## Status: Phase 1 — HR Core + employee import ✅
- [x] Modular monolith skeleton (Domain / Application / Infrastructure / API)
- [x] Tenant signup + tenant-scoped login, JWT carrying `tenant_id` + roles
- [x] RBAC permissions (`employee.read/write`, `payroll.approve`, `tax.manage`, …)
- [x] Tenant-isolated employee resource + audit log (proof of isolation)
- [x] PostgreSQL schema with RLS policies (`db/migrations/0001`)
- [x] Responsive design system + Next.js shell (mobile bottom-nav, desktop sidebar)
- [x] Demo seed: two isolated tenants (TechNova, Shree Manufacturing)
- [x] Cross-tenant isolation tests over HTTP
- [x] Phase 1 HR Core: departments, locations, lifecycle status, org chart, HR summary
- [x] Employee CSV import: template, dry-run validation, per-row errors, commit valid rows
- [x] Employees + Import web screens (responsive)
- [x] Onboarding: cases, checklist, convert candidate → employee
- [x] Time & Leave: clock in/out, leave apply/approve/reject, balances, overlap guard
- [x] Payroll v1: salary assignment, preview run, approve-and-freeze, payslips
- [x] Tax engine v1: versioned rule sets (slabs/PF/ESI/PT/TDS as data, FY 2025-26 defaults)
- [x] Compliance: PF/ESI/PT/TDS registers, bank file, Form 16 Part B data preview
- [x] Marketplace: app catalogue + per-tenant install, scoped API keys (hash-only), webhooks, public API
- [x] PostgreSQL store (Npgsql, RLS tenant context, tracked migrations) with in-memory fallback for dev
- [x] Deployment: Dockerfiles + India-region deployment guide (`docs/DEPLOYMENT.md`)
- [x] ESS: employee self-service profile + own payslips only (linked employee code)
- [x] Notifications outbox (leave decisions, payslip-ready) + MFA TOTP enrol/verify/login gate
- [x] Refresh tokens (rotating, hashed, 14-day), rate limiting (auth 20/min/IP, global 600/min/IP)
- [x] SSO OIDC authorization-code flow (config-gated) + SMTP notification dispatch
- [x] Holiday calendar (India seed + tenant custom), leave counts working days only, monthly accrual
- [x] Shifts, attendance regularization with approval, CTC salary-structure breakup
- [x] Performance: goals with 100% weightage guard + progress, review cycles
- [x] Employee documents (masked PAN/Aadhaar only — raw numbers never stored)
- [x] Expense claims with approval, totals, employee notification
- [x] Recruitment ATS: jobs, candidate pipeline, hire → onboarding handoff
- [x] Assets: register, assign/return with double-assign guard
- [x] Analytics overview: headcount, departments, pipeline, pending items, latest payroll
- [x] AI assistant (OpenAI-compatible config; deterministic tenant-data fallback)
- [x] PWA: manifest, service worker (API never cached), installable
- [x] Hardening: security headers, config CORS, readiness probe, production checklist
- [x] Reports export CSV (employees, leave, expenses, payroll register)
- [x] i18n foundation: English/Hindi/Tamil string tables
- [x] Go-live dry run on fresh PostgreSQL (all migrations, full customer journey)
- [x] Pricing plans (Starter ₹49 / Growth ₹99 / Enterprise ₹199 per employee/month)
- [x] Subscriptions + GST invoices, Razorpay order + signed webhook (config-gated)
- [x] Landing page with live dashboard, 3-step signup wizard (plan + holiday seed)
- [x] Expanded unit tests (TOTP, working days, masking, pricing, holidays)
- [ ] Next: CI workflow (needs Workflows permission), go-live

## Run it
```bash
# API (.NET 8) — http://localhost:5000, Swagger at /swagger in Development
dotnet run --project src/api/Hcm.Api --urls http://localhost:5000

# Web (Next.js) — http://localhost:3000
cd src/web && npm install && npm run dev

# Optional: PostgreSQL + Redis for Phase 1 work
docker compose up -d
```

## Demo login (local/demo only)
| Workspace | Email | Password |
|---|---|---|
| `technova-solutions` | `admin@technova.example` | `Demo@12345` |
| `shree-manufacturing` | `admin@shree.example` | `Demo@12345` |

Each workspace sees only its own employees. Disable seeding in production
with `SeedDemo=false` and set a real `Auth:SigningKey` from a secret store.

## API (Phase 0)
```
POST /api/v1/tenants/signup     create workspace + tenant admin
POST /api/v1/auth/login         tenant-scoped login → JWT
GET  /api/v1/me                 current user, tenant, permissions
GET  /api/v1/employees          search/filter/paginate  (employee.read)
PUT  /api/v1/employees/{id}     update                  (employee.write)
POST /api/v1/employees/{id}/status  lifecycle status    (employee.write)
GET  /api/v1/employees/import/template                  (employee.write)
POST /api/v1/employees/import?dryRun=true|false  CSV    (employee.write)
GET|POST /api/v1/departments, /api/v1/locations
GET  /api/v1/hr/summary, /api/v1/org-chart
GET  /api/v1/employees/{id}     other tenant's id → 404 (employee.read)
POST /api/v1/employees          create                  (employee.write)
GET  /api/v1/audit              tenant audit trail      (audit.read)
GET  /health
```

## Test
```bash
dotnet test IndiaHcmPlatform.sln
```

## Clean-code rules
See `docs/PLAN.md` §8. Non-negotiables: tenant_id on every tenant-owned
row, cross-tenant test for every new resource, money as `decimal`,
statutory values from the tax engine (never magic numbers), no PII in logs.
