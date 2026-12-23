# Testing

Every pull request and every commit to `main` runs `.github/workflows/ci.yml`: unit tests, all tests on a real PostgreSQL with coverage, the web checks, and a build of both containers.

## API tests

| Trait | What | Blocks a merge |
|---|---|---|
| `Category=Unit` | Tax, payroll and rules on their own, and both stores | Yes |
| `Category=Integration` | The whole API over HTTP, startup checks, and what only a real database can show | Yes |
| `Category=Flaky` | Tests that fail now and then, set aside | No |

```bash
dotnet test IndiaHcmPlatform.sln --filter "Category=Unit"
dotnet test IndiaHcmPlatform.sln --settings coverlet.runsettings --collect:"XPlat Code Coverage"
```

**On PostgreSQL.** Set `HCM_TEST_POSTGRES` to a connection that may create databases and roles. The tests make their own database and drop it. They connect as a restricted role like the one in production, so Row-Level Security is really tested. Without the variable those tests are skipped, and the store tests run in memory only.

```bash
HCM_TEST_POSTGRES="Host=localhost;Port=5432;Username=hcm;Password=hcm-dev-only;Database=postgres" dotnet test IndiaHcmPlatform.sln
```

| File | What it covers |
|---|---|
| `UnitTests.cs` | Tax, domain rules, security and services |
| `PayrollTests.cs` | Who is paid, how much and when, second approvals, bank file, returns |
| `StoreUnitTests.cs` | Every store method, on both stores, and that one company can't see another's data |
| `PostgresTests.cs` | Migrations, the restricted role, append-only tables, two people pressing the same button at once |
| `AccessTests.cs` | Every endpoint against every role. A new endpoint without a rule fails here. |
| `TenancyAndAuthTests.cs` | Signup, sign-in, two-step codes, invitations, password resets, sessions |
| `IntegrationTests.cs` | Each area over HTTP, including another company's IDs |

## Web tests

```bash
cd src/web && npm run lint && npm run typecheck && npm test
```

`tests/` covers money and dates, CSV, menus by role, token renewal, sign-in with a code, two-step setup, choosing people, and the payroll run screen. The API is faked. There is no automated test yet that drives a browser against the real API.

## Coverage

CI fails when line coverage is below `COVERAGE_MIN`. Raise it as coverage grows. Lowering it needs a note here.

Nothing is left out any more. `PostgresHcmStore` and the demo data used to be excluded, which hid that the store had no tests. A run without `HCM_TEST_POSTGRES` therefore shows lower coverage than CI.

What stays uncovered is mostly the live side of outside services: the sign-on provider, the mail server, creating a Razorpay order, and the assistant.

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
