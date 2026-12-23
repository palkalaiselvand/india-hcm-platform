# India HCM Platform

HR, leave, attendance and payroll for companies in India. Many companies share one system, and each sees only its own data.

- **API:** .NET 10, PostgreSQL 16 with Row-Level Security
- **Web:** Next.js 16 and React 19, for phones first
- [How to deploy](docs/DEPLOYMENT.md), [how it is tested](docs/TESTING.md), [checks before going live](docs/PRODUCTION-CHECKLIST.md)
- [Decisions](docs/adr), and the [target plan](docs/PLAN.md), which describes more than exists today

## Run it

You need the .NET 10 SDK and Node.js 22 or later.

```bash
# API on http://localhost:5000, with demo data in memory. Swagger is at /swagger.
dotnet run --project src/api/Hcm.Api --urls http://localhost:5000

# Web on http://localhost:3000
cd src/web && npm ci && npm run dev
```

Or everything in containers, with a real database. Copy `.env.example` to `.env`, fill in the two keys, then:

```bash
docker compose up -d --build
```

### Demo sign-ins

The password is `Demo@12345` for all of them. They exist only on your computer, and never when `SeedDemo` is `false`.

| Workspace | Email | Role |
|---|---|---|
| `technova-solutions` | `admin@technova.example` | Workspace owner, approves payroll |
| | `priya@technova.example` | Payroll admin, prepares payroll |
| | `meera@technova.example` | HR admin |
| | `vikram@technova.example` | Manager |
| | `asha@technova.example` | Employee |
| | `suresh@auditor.example` | Auditor, read only |
| `shree-manufacturing` | `admin@shree.example` | Workspace owner |

To see a month of payroll: sign in as Priya, open Payroll and start the month. Fix what it asks, then send it for approval. Approve it as the owner. As Priya again, download the bank file, mark it as paid and share the payslips. Asha then has a new payslip.

## What works today

Each of these has a screen, an API and tests.

| Area | What people can do |
|---|---|
| Users and roles | Invite people by link, change roles, remove access, two-step sign-in with backup codes, sign out other devices |
| People | Profiles, CSV import with a check first, org chart, joining and leaving |
| Pay | Salaries with start dates and history, bank account, PAN and UAN (encrypted), a second person approves changes |
| Payroll | Prepare, fix, approve by a second person, bank file, mark as paid, share payslips. One payroll for each month |
| Tax and compliance | Versioned rules, PF, ESI, professional tax and TDS, registers, PF return file, filing dates, Form 130 figures |
| Time | Clock in and out, corrections, leave and approvals, holidays, a list of shifts |
| Expenses | Claims, approval, paid with the next salary |
| Hiring and onboarding | Jobs, candidates by stage, joiner checklist |
| Goals, reviews, assets, documents | Goals with progress, ratings, who has which laptop, document numbers and expiry dates |
| Workspace | Audit log, company settings, security settings, brand colour, plans and GST invoices |

## What needs setting up first

These are written but do nothing until you add your own account details. See [DEPLOYMENT.md](docs/DEPLOYMENT.md).

- Email (`Smtp:*`). Without it, invitation links are shown to the owner to pass on.
- Single sign-on (`Sso:*`)
- Paying invoices online with Razorpay (`Razorpay:*`)
- The assistant (`Ai:*`). Without it, a few set questions are answered from the workspace's own data.

## What is not built

- Connections to Tally, Zoho Books, Slack, biometric devices, background checks or bank payouts. The Integrations page only records which ones a workspace wants.
- Sending webhooks. Addresses can be saved.
- Storing files, so no receipts or document scans. Only document numbers are kept.
- Filing anything with a government website. The app makes the figures and files, and a person files them.
- Hindi, Tamil or other languages
- Giving people a shift, one-off payments, and correcting a month that is already approved

## Before you pay anyone with this

The tax figures were checked against public sources, not by a chartered accountant. [docs/TAX-RULES.md](docs/TAX-RULES.md) lists each rule, its source and what an accountant still has to confirm.

## Test

```bash
dotnet test IndiaHcmPlatform.sln
cd src/web && npm run lint && npm run typecheck && npm test
```
