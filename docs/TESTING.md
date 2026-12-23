# Testing strategy

Every commit to `main` (and every pull request) runs the full suite in GitHub Actions
(`.github/workflows/ci.yml`). No merge is green unless unit + integration + web build pass.

## Categories (xUnit traits)

| Trait | What | Gate |
|---|---|---|
| `Category=Unit` | Pure logic: tax engine, masking, slug, TOTP, password/JWT, services, in-memory store isolation | Blocking |
| `Category=Integration` | Full HTTP pipeline via `WebApplicationFactory` (Testing env: in-memory store, no demo seed, no rate limiting). Every API feature: auth/MFA/refresh/SSO-501, HR CRUD + import, onboarding, time/leave, payroll/tax/compliance/reports, marketplace + public API, performance/documents/expenses, ATS/assets/analytics/audit/AI/billing/ESS, cross-tenant isolation | Blocking |
| `Category=Flaky` | Known-intermittent tests, quarantined | Non-blocking job, tracked below |

Run locally:

```bash
dotnet test --filter "Category=Unit"
dotnet test --filter "Category=Integration"
dotnet test --settings coverlet.runsettings --collect:"XPlat Code Coverage"
```

## Coverage

Coverlet (cobertura) runs on every CI build; the report is uploaded as the
`coverage-report` artifact and the line-coverage % is printed in the job summary.
Scope: Domain, Application, Infrastructure (in-memory), API.
Excluded, with reason: `PostgresHcmStore` (needs live PostgreSQL — verified by the
go-live dry run + RLS proof; add Testcontainers when Docker is available in CI)
and `DemoSeed` (demo data only). External-provider paths (SSO IdP, SMTP send,
Razorpay order, LLM call) are covered up to the unconfigured/error branch; the
live-provider branch needs real credentials.

Target: 100% of in-scope reachable code. The CI gate fails below the current
ratchet in `ci.yml` (`COVERAGE_MIN`); raise it as coverage grows, never lower it
without a note here.

## Flaky tests: identify, tag, fix

1. **Identify** — if the test job fails, CI automatically re-runs only the failed
   tests on the same commit. Fail-then-pass = flaky. `scripts/flaky-report.py`
   compares the two `.trx` files and prints the flaky list in the job summary;
   both `.trx` files are uploaded as artifacts.
2. **Tag** — add `[Trait("Category", "Flaky")]` to the test (keep its Unit/Integration
   trait too) with a comment linking the tracking issue. It leaves the blocking
   gate and runs in the `flaky` job (non-blocking, results still reported).
3. **Fix** — a quarantined test must be fixed or deleted within 2 weeks; the
   table below is the register. Remove the Flaky trait when fixed.

| Test | Since | Issue | Status |
|---|---|---|---|
| _none quarantined_ | | | |

Common flake sources here: wall-clock dates (leave/attendance use UTC today),
shared tenant state between tests in a class (use unique employee codes),
rate limiting (disabled in Testing env), and test order dependence.
