# India HCM Platform — Complete Build Plan From Scratch

> This is the target, written before the code. It is not a description of what exists. See the [README](../README.md) for that.

**Product:** Multi-tenant, device-responsive, end-to-end HCM for India
**Modules:** HR Core, Time & Attendance, Leave, Onboarding, Payroll, Tax & Compliance, Marketplace / Integrations, Security & Admin
**Tenancy model:** Shared application + shared database, every tenant-owned row isolated by `tenant_id`
**Core promise:** Onboard a new customer in minutes, run accurate India payroll, change tax rules without a code release, and never leak one client's data to another.

---

## 1. Product Definition

### 1.1 Personas
| Persona | Primary jobs |
|---|---|
| Platform Super Admin | Create/suspend tenants, plans, feature flags, global tax packs, marketplace catalogue |
| Tenant Admin / HR Admin | Company setup, org structure, policies, employee lifecycle |
| Payroll Admin | Salary structures, payroll runs, compliance filings, bank files |
| Manager | Approve leave/time, view team, onboarding tasks |
| Employee (ESS) | Profile, attendance, leave, payslips, tax declarations, documents |
| Auditor / CA | Read-only payroll, tax, reports, audit trail |
| Integration Partner | Marketplace app, API keys, webhooks, sync status |

### 1.2 Scope by phase — do not build everything at once
**Phase 0 — Foundation (Weeks 1–3):** Tenancy, auth/RBAC, design system, audit, file storage, notifications, CI/CD, demo seeding.
**Phase 1 — MVP (Weeks 4–10):** HR Core, Onboarding, Time/Leave, Payroll, India Tax v1, ESS/MSS, reports, payslips.
**Phase 2 — Compliance depth (Weeks 11–16):** PF/ESI/PT/LWF challans & returns data, Form 16/24Q data, F&F, arrears, loans, reimbursements, multi-state PT.
**Phase 3 — Marketplace (Weeks 17–22):** Public API, webhooks, OAuth apps, connectors (accounting, biometric, background verification, benefits, bank), developer portal.
**Phase 4 — Scale & intelligence (ongoing):** AI assistant over HCM data (permission-aware), analytics, anomaly detection in payroll, mobile PWA/native wrapper.

**MVP success criteria:** A new tenant can sign up → configure company → import 100 employees → run one monthly payroll → generate payslips, PF/ESI/PT/TDS registers and bank file → employees view payslips on mobile. Zero cross-tenant data access in tests.

---

## 2. Design Principles (Device-Responsive First)

1. **Mobile-first, not mobile-shrunk.** Design at 360px first, enhance at 768 / 1024 / 1440px. Payroll tables become cards on mobile; never horizontal-scroll a payslip.
2. **One design system.** Tokens for colour, spacing, type, radius, elevation. Components: Button, Input, Select, DatePicker, DataTable, Card, Drawer, Modal, Toast, EmptyState, Skeleton. No page invents its own styles.
3. **Task-first UX.** Every screen answers: What needs my action? Primary action visible without scrolling. Approvals = one tap with context.
4. **Progressive disclosure.** Simple default, advanced settings behind "Advanced". Tax/payroll complexity hidden until needed.
5. **Accessibility WCAG 2.2 AA.** Keyboard navigation, focus rings, 4.5:1 contrast, labels on every field, errors in text not colour alone.
6. **India-first details.** ₹ formatting (1,00,000 Indian grouping), DD-MMM-YYYY, PAN/Aadhaar masking, state selection for PT, financial year Apr–Mar everywhere.
7. **Fast perceived performance.** Skeleton loaders, optimistic updates for approvals, paginated/virtualised lists, <2.5s LCP on 4G.
8. **Consistent states.** Every list/detail has loading, empty, error, and permission-denied states designed — not left to chance.
9. **Dark mode + tenant branding.** Logo, primary colour per tenant via CSS variables; core layout never changes per tenant.
10. **PWA-ready.** Installable, offline view of last payslip/leave balance, push notifications later.

**Responsive layout rules:** Bottom nav on mobile (Home, Attendance, Leave, Payslip, More); left sidebar ≥1024px; filters collapse into a drawer <768px; touch targets ≥44px; forms single-column mobile, two-column desktop.

---

## 3. Architecture Guidelines

### 3.1 Start as a Modular Monolith — extract later
Do **not** start with microservices. One deployable API with strict module boundaries gives speed now and a clean extraction path later.

```
┌─────────────────────────────────────────────────────────────┐
│  Web App (Next.js, responsive PWA)  │  Admin Console        │
└──────────────────┬──────────────────────────────────────────┘
                   │ HTTPS / REST + OpenAPI
┌──────────────────▼──────────────────────────────────────────┐
│  API Gateway concerns: AuthN/Z, tenant resolution,          │
│  rate limit, request id, audit                              │
├─────────────────────────────────────────────────────────────┤
│  Modules (bounded contexts, own tables, own services):      │
│  Identity │ Tenancy │ HR Core │ Onboarding │ Time │ Leave   │
│  Payroll  │ Tax Engine │ Compliance │ Marketplace │ Notify  │
│  Documents│ Reports  │ Audit │ Billing/Plans                │
├─────────────────────────────────────────────────────────────┤
│  Background Jobs: payroll calc, imports, exports, emails,   │
│  webhook delivery, compliance generation (queue + workers)  │
└──────┬──────────────┬──────────────┬──────────────┬─────────┘
   PostgreSQL      Redis          Object Storage   Search/Logs
   (shared DB,     (cache,        (S3-compatible,  (OpenSearch/
    tenant_id+RLS)  queues, locks) tenant-prefixed) structured logs)
```

### 3.2 Architecture rules
- **Module boundaries enforced in code:** a module may call another only via its public service interface or domain events — never by querying its tables directly.
- **Domain events:** `EmployeeCreated`, `PayrollApproved`, `TaxRulePublished` → notifications, audit, marketplace webhooks subscribe.
- **Idempotency everywhere money moves:** payroll run, bank file, import, webhook — same request twice = same result, via idempotency keys.
- **Effective-dated everything:** salary, tax rules, policies, org assignment — history is never overwritten; a new version with `effective_from/to` is inserted.
- **Immutable payroll:** once approved, a payroll run is frozen. Corrections = adjustment run, never edit history.
- **API-first:** UI consumes the same public API partners use. OpenAPI spec is the contract; versioned `/api/v1`.
- **Stateless app servers**, all state in DB/Redis/storage → horizontal scale by adding instances.
- **Feature flags per tenant/plan** so enterprise features ship dark and enable per customer.

### 3.3 Multi-tenancy — shared DB, `tenant_id` isolation (your requirement)
- Every tenant-owned table has `tenant_id UUID NOT NULL`, first column of every composite index and unique constraint: `UNIQUE(tenant_id, employee_code)`, `UNIQUE(tenant_id, email)`.
- **Tenant resolution:** from JWT claim (`tenant_id`) after login — never from a client-supplied header/body alone. Subdomain (`acme.app.in`) maps to tenant for branding/login only.
- **Defence in depth — 4 layers, all required:**
  1. ORM global query filter: every query auto-scoped `WHERE tenant_id = @currentTenant`. No raw query bypasses it without code review.
  2. **PostgreSQL Row-Level Security (RLS):** policy `USING (tenant_id = current_setting('app.tenant_id')::uuid)` on every tenant table. Even a buggy query cannot cross tenants.
  3. API authorisation: role + permission check per endpoint, plus object-level check (manager sees only own team).
  4. Automated cross-tenant tests in CI: Tenant A token trying to read/update/delete Tenant B IDs must get 404 on every resource type.
- **Global vs tenant data:** tax slabs, statutory rates, marketplace catalogue = global (no tenant_id, platform-admin only, versioned). Tenant overrides reference the global version they adopted.
- **Tenant onboarding flow:** Sign up → verify email → create tenant + admin user → guided setup wizard (company, PAN/TAN, PF/ESI codes, locations, departments, salary structure template, payroll calendar) → import employees (CSV template + validation preview) → invite employees → first payroll checklist.
- **Tenant lifecycle:** trial → active → suspended (read-only) → export-my-data → delete (soft-delete + purge job after retention period, DPDP-compliant).
- **Escape hatch:** schema supports moving a very large/regulated tenant to a dedicated DB later because `tenant_id` is everywhere — routing layer picks connection by tenant.

---

## 4. Technology Selection

Recommended stack (plays to a .NET/Azure background, runs anywhere, India-region deployable):

| Layer | Choice | Why |
|---|---|---|
| Frontend | **Next.js (React + TypeScript)**, Tailwind CSS, shadcn/ui-style components | Responsive SSR/SSG, huge talent pool, PWA support |
| Mobile | PWA first; React Native later only if needed | One codebase until proven need |
| Backend | **ASP.NET Core (.NET 8/9) Web API**, Clean Architecture | Your strength; strong typing for payroll money math; performance |
| Database | **PostgreSQL 16** | RLS for tenancy, JSONB for flexible config, reliable, low cost |
| ORM / migrations | EF Core + FluentMigrator-style versioned SQL for data fixes | Code-first schema, reviewable migrations |
| Cache / queue | Redis + Hangfire (or Azure Service Bus) | Payroll jobs, imports, webhook retries |
| Object storage | Azure Blob / S3, tenant-prefixed paths, signed URLs | Payslips, documents, Form 16 |
| Auth | ASP.NET Identity + JWT (short-lived) + refresh rotation; OIDC for SSO (Google/Microsoft) in Phase 2 | MFA (TOTP) for admins mandatory |
| API docs | OpenAPI / Swagger, generated TS client for frontend | Contract-first, no drift |
| Testing | xUnit + Testcontainers, Playwright (E2E, mobile viewports), k6 load tests | Real DB in tests catches tenancy bugs |
| Observability | OpenTelemetry → Application Insights / Grafana, Serilog structured logs | Trace a payroll run end-to-end |
| Infra | Docker; Azure Container Apps (or AWS ECS) in **India region (Central India / Mumbai)** | Data residency, DPDP, latency |
| CI/CD | GitHub Actions | Build, test, scan, deploy staging → prod with approval |

**Money rule:** all currency in `decimal` (never float), stored to 2dp, rounding mode defined per component (round-half-up default, configurable). Dates stored UTC, displayed in tenant timezone (Asia/Kolkata default).

*Alternative if hiring JS-only team:* NestJS + Prisma on the same PostgreSQL/RLS design — architecture unchanged. Do not mix two backend stacks.

---

## 5. Module Blueprints

### 5.1 HR Core
Company/legal entities, locations, departments, cost centres, designations, grades, reporting manager, employee master (personal, bank, PAN, Aadhaar-masked, PF UAN, ESI IP number), documents with expiry alerts, org chart, employee lifecycle (hire, confirm, transfer, promote, exit), custom fields per tenant (typed, validated, reportable), audit history on every field change.

### 5.2 Onboarding
Offer → pre-boarding portal (candidate fills personal/bank/documents before Day 1) → verification checklist (PAN, Aadhaar, education, previous employer Form 12B) → asset allocation, buddy/manager tasks, policy acknowledgement with e-sign acceptance, auto-create employee + user + payroll record on joining date. Templates per department/role.

### 5.3 Time & Attendance + Leave
Shifts, rosters, weekly offs, holiday calendars (per location/state), clock-in/out (web, mobile geo-fence optional, biometric device sync via marketplace), regularisation requests, overtime rules, leave types/policies (accrual, carry-forward, encashment, sandwich rule configurable), approval workflows (multi-level, delegation), attendance → payroll LOP feed. Configurable rules, not hard-coded.

### 5.4 Payroll
Salary structures (CTC → components: Basic, HRA, DA, special allowance, etc. with formula support), pay groups, monthly cycle with cut-off dates, inputs (arrears, bonus, incentives, reimbursements, loans/advances EMI, one-time deductions), pro-rata for joiners/leavers/LOP, preview → variance report vs last month → approve (maker-checker) → freeze → payslips (PDF + ESS), bank transfer file (NEFT/IMPS formats per bank), payroll journal export for accounting, F&F settlement (gratuity, leave encashment, notice recovery), off-cycle runs.

### 5.5 Tax & Compliance — fully customisable (see §6)
Income tax (old vs new regime), TDS u/s 192, declarations & proof verification (80C, 80D, HRA rent receipts, home loan), Form 12BB, Form 16 Part A/B data, 24Q quarterly data, PF (12% etc., wage ceiling, EPS/EDLI), ESI (0.75%/3.25%, threshold), Professional Tax (state-wise slabs), LWF (state-wise), gratuity (15/26), bonus act, statutory registers and challan-ready summaries. **Every rate/slab/threshold is data, not code.**

### 5.6 Marketplace & Integrations
App catalogue (accounting: Tally/Zoho Books/QuickBooks; biometric devices; background verification; benefits/insurance; bank payouts; Slack/Teams notifications), tenant installs app → OAuth/API-key connect → field mapping → sync jobs with logs and retry, outbound webhooks (signed HMAC, retry with backoff, delivery log), public REST API with scoped API keys, rate limits, developer portal + sandbox tenant, partner review checklist before listing.

### 5.7 Security (see §7) and Admin
Roles/permissions, SSO, MFA, session policy, audit logs, data export, plan/billing (per-employee-per-month), usage metering, support impersonation (time-boxed, consented, fully audited — never silent).

---

## 6. Customisable Tax Engine — the heart of the product

**Principle: a Budget change is a data publish, not a deployment.**

### 6.1 Design
```
TaxRuleSet (versioned, effective-dated, jurisdiction = IN / state)
 └─ TaxRule: { code, name, category: INCOME_TAX|PF|ESI|PT|LWF|GRATUITY|BONUS,
               effective_from, effective_to, status: DRAFT|PUBLISHED|RETIRED,
               applies_when: expression, calculation: formula/slab table,
               rounding, caps/floors, source_reference (notification no.) }
TenantTaxAdoption: tenant pins a published rule-set version;
                   auto-adopt new version on effective date OR manual approval
TenantOverride:    tenant-level tweak (e.g. PF on actual basic vs ceiling)
                   stored as override, never edits the global rule
```

- **Slab tables as data:** income-tax slabs per regime, PT slabs per state, surcharge, cess, standard deduction, rebate u/s 87A, PF wage ceiling, ESI threshold — all rows in tables with effective dates.
- **Formula DSL (safe, sandboxed):** components defined by expressions like `min(0.40 * BASIC, HRA_ACTUAL, RENT - 0.10 * BASIC)` evaluated by a vetted expression engine — no arbitrary code execution, full unit-test coverage, every formula validated on save.
- **Rule lifecycle:** Platform admin drafts new rule set → runs **simulation** against anonymised sample employees + tenant opt-in preview ("your March TDS changes by ₹X") → publish with effective date → tenants auto/manual adopt → old version retained forever for historical payroll reproducibility.
- **Reproducibility:** every payroll run stores the exact rule-set version + input snapshot used. Re-running 2024 payroll in 2027 gives identical results.
- **Maker-checker + audit:** who created/approved/published a rule, source notification reference, diff view between versions.
- **Golden tests:** a library of known cases (salary X, regime Y, state Z → expected TDS/PF/ESI/PT) runs in CI; a rule publish that breaks a golden case is blocked.
- **Tenant customisation without breaking compliance:** custom salary components, custom deduction heads, PT state mapping per location, PF contribution options — while statutory floors/ceilings are enforced by the engine with warnings on override.

### 6.2 India compliance calendar built in
Monthly: PF ECR, ESI, PT, TDS deposit (7th). Quarterly: 24Q. Annual: Form 16, PF/ESI annual, LWF, bonus, gratuity provision. Dashboard shows due dates per tenant with status — a top reason customers stay.

---

## 7. Security Plan

- **AuthN:** Email+password (Argon2/bcrypt), MFA mandatory for Admin/Payroll roles, SSO (SAML/OIDC) for enterprise, brute-force lockout, breached-password check.
- **AuthZ:** RBAC with granular permissions (`payroll.approve`, `employee.bank.view`), role templates (HR Admin, Payroll Admin, Manager, Employee, Auditor), field-level masking (bank account, PAN, Aadhaar shown masked; reveal = permission + audit log entry).
- **Tenancy isolation:** §3.3 four layers + cross-tenant pen-test cases in CI.
- **Data protection:** TLS 1.2+ everywhere, encryption at rest, column-level encryption for PAN/Aadhaar/bank, secrets in Key Vault, no PII in logs, DPDP Act 2023: consent, purpose limitation, data-principal export/erasure, breach notification runbook, India data residency.
- **App security:** OWASP ASVS checklist, input validation, parameterised queries only, CSRF/XSS protections, signed webhook payloads, API rate limiting, dependency + container scanning in CI, annual VAPT before enterprise sales.
- **Audit:** append-only audit log (who, what, before/after, IP, timestamp) for payroll, tax rules, bank details, role changes, exports, impersonation. Retained per policy, exportable.
- **Backups/DR:** automated daily backups + PITR, tested restore quarterly, RPO ≤ 1h / RTO ≤ 4h target, multi-AZ.
- **Payroll fraud controls:** maker-checker on payroll approval and bank-detail changes, bank account change alerts to employee + HR, duplicate bank account / PAN detection across employees.

---

## 8. Clean Code Rules (non-negotiable, enforced in CI)

1. Clean Architecture layers: `Domain → Application → Infrastructure → API`. Domain has zero framework dependencies. Dependencies point inward only.
2. One module = one folder, own DbContext schema area, public interface only. No cross-module table access (architecture tests enforce this).
3. Naming: intention-revealing, no abbreviations for domain terms (`PayrollRun`, not `PR`). Money = `decimal` + currency; never `double`.
4. Small functions, single responsibility; cyclomatic complexity gate in CI; no function > ~50 lines without justification.
5. No magic numbers/strings in business logic — statutory values come from the tax engine; config from typed options.
6. Validation at the boundary (FluentValidation), domain invariants inside entities; errors are typed results, not exceptions for flow control.
7. Every public API endpoint: auth, permission, tenant scope, validation, audit (if sensitive), OpenAPI documented, integration test.
8. Tests: unit for domain/formulas (≥80% on payroll/tax), integration with Testcontainers for tenancy/RLS, E2E Playwright for critical flows (onboard, payroll run, payslip). A bug fix ships with a regression test.
9. PR rules: small PRs, one reviewer minimum (two for payroll/tax/security), no direct commits to `main`, conventional commits, ADRs for significant decisions.
10. Lint/format enforced (EditorConfig, ESLint/Prettier, dotnet format); warnings = errors in CI.
11. No secrets in code/repos; no PII in logs/tests; demo data is synthetic only.
12. Documentation: README per module, runbooks for payroll failure/backup restore, ADR folder. Code explains *how*, comments/docs explain *why*.

**Repo structure (monorepo):**
```
/src
  /api            ASP.NET Core host
  /modules        Identity, Tenancy, HrCore, Onboarding, Time, Payroll, Tax, Marketplace...
  /web            Next.js app
  /shared         contracts, design tokens
/tests            unit, integration, e2e, load
/infra            Docker, IaC (Bicep/Terraform), GitHub Actions
/docs             ADRs, runbooks, API guides
```

---

## 9. Demo Data Seeding

- **Seed profiles:** `minimal` (1 tenant, 5 employees — for dev), `demo` (3 tenants proving isolation), `load` (1 tenant, 5,000 employees — performance tests).
- **Demo tenants:** e.g. "TechNova Solutions, Bengaluru" (250 employees, IT), "Shree Manufacturing, Pune" (factory shifts, ESI-heavy), "Café Retail Chain, Chennai" (multi-location PT). Different states deliberately exercise PT/LWF variations.
- **Realistic synthetic data:** Indian names, departments, salary bands by grade, joining dates spread over years, attendance/leave for last 3 months, 3 completed payroll runs with payslips, tax declarations, PF/ESI/PT registers — generated by a seeded faker (deterministic seed = same data every run).
- **Demo users per tenant:** admin, HR, payroll, manager, employee — documented credentials for demo environment only, disabled in production, banner "Demo data".
- **Idempotent seeder:** runs on fresh DB, safe to re-run (upsert by natural key + tenant_id), versioned with migrations; `make seed-demo` one command.
- **Sales value:** prospects log into a living product, not empty screens; every feature demoable in <5 minutes with a scripted walkthrough.

---

## 10. Migration Strategy

### 10.1 Database / schema migrations
Versioned, forward-only migrations in CI; expand-and-contract pattern (add column → backfill → switch reads → drop old) so deploys never need downtime; every migration tested against production-sized copy; rollback = restore + forward fix, rehearsed.

### 10.2 Customer data migration (from Excel / legacy HRMS / competitor)
1. **Templates:** standard CSV/Excel templates for employees, salary, opening balances (leave, PF YTD, TDS YTD, loans).
2. **Import wizard:** upload → column mapping → validation report (errors/warnings per row, downloadable) → dry-run preview → commit → reconciliation report (headcount, gross, PF/TDS totals vs source).
3. **Parallel run:** first month, customer runs old system + ours; variance report must match to ₹1 per employee before go-live sign-off.
4. **Cutover checklist:** opening balances as of month start, statutory codes verified, bank file tested with ₹1 penny-drop where supported, employee invites sent.
5. **Strangler approach for replacing internal tools:** migrate module by module (HR Core → Time → Payroll last, at financial-year or quarter boundary where possible).

### 10.3 Platform evolution
Modular monolith → extract a module to a service only when scale/team demands it (payroll calc worker first). API versioning keeps marketplace partners unbroken. Tenant-to-dedicated-DB move path preserved by `tenant_id` design.

---

## 11. Deployment Plan

| Environment | Purpose | Data |
|---|---|---|
| Local | Dev (Docker Compose: API, web, Postgres, Redis) | Seeded minimal |
| Staging | QA, demos, migration rehearsals | Demo seed |
| Production | Customers, India region | Real, backed up, monitored |

- **Pipeline:** PR → build + unit/integration tests + security scan → merge → deploy staging automatically → smoke + E2E → manual approval → blue-green/canary deploy to prod → health checks → auto-rollback on failure.
- **Zero-downtime:** expand-and-contract migrations, feature flags, backward-compatible APIs.
- **Release rhythm:** weekly feature release, hotfix path <2h for payroll-blocking bugs; **payroll freeze window** — no risky deploys in last 3 days of month.
- **Monitoring/alerts:** uptime, API latency/error rate, payroll job failures, queue depth, DB connections, failed logins; on-call runbook; status page for customers.
- **Cost control:** start small (2 app instances, managed Postgres, Redis) — designed to run lean until ~50 tenants, scale horizontally after; per-tenant usage metering from day one.

---

## 12. Delivery Roadmap & Team

| Weeks | Milestone | Exit criteria |
|---|---|---|
| 1–3 | Foundation: tenancy+RLS, auth/RBAC, design system, CI/CD, seeding | Cross-tenant tests green; demo tenant live on staging |
| 4–6 | HR Core + Onboarding + ESS | Import 100 employees; employee self-service on mobile |
| 7–8 | Time, Leave, approvals | Attendance → LOP feed verified |
| 9–10 | Payroll + Tax v1 (TDS, PF, ESI, PT) | Golden tests pass; payslip + bank file generated |
| 11–12 | Compliance reports, Form 16/24Q data, F&F | CA review sign-off on sample outputs |
| 13–16 | Hardening: VAPT fixes, load test 5k employees, parallel-run with pilot customer | Pilot payroll matches legacy to ₹1 |
| 17–22 | Marketplace: public API, webhooks, first 3 connectors | Partner app installed by pilot tenant |
| Ongoing | AI assistant, analytics, mobile app | Permission-aware answers only |

**Lean team:** 1 architect/tech lead, 2 backend, 1 frontend, 1 QA (automation), part-time DevOps + product/design. Solo build: same sequence, roughly 2.5× timeline — protect Phase 0–1 quality, defer marketplace.

**Top risks & mitigations:** tax-rule errors → golden tests + CA review + simulation before publish; cross-tenant leak → RLS + CI tests + VAPT; payroll-date outage → freeze window + canary + rollback; scope creep → phase gates above, feature flags.

---

## 13. Immediate Next Steps

1. Confirm stack (recommended: Next.js + ASP.NET Core + PostgreSQL) and cloud (Azure Central India vs AWS Mumbai).
2. Approve MVP scope (Phase 0–1) and pick pilot tenant profile.
3. Scaffold monorepo + design system + tenancy/RLS proof with cross-tenant tests.
4. Build demo seed so every later feature is visible immediately.
5. Weekly demo on staging against the exit criteria above.
