# Deployment

For whoever runs the servers. The aim is Azure Container Apps in Central India or AWS ECS in Mumbai, with the data kept in India.

## What runs

- **API**: the `Dockerfile` in the root, port 8080
- **Web**: `src/web/Dockerfile`, port 3000. The address of the API is written into the pages when they are built, so pass it then: `docker build --build-arg NEXT_PUBLIC_API_URL=https://api.example.in src/web`
- **PostgreSQL 16**, managed, with point-in-time backups

The container images have been written but not built or run on this change's development computer. CI builds them.

## Settings

Keep secrets in a secret store, never in the repository. The API stops at startup, and says why, when a required one is missing or is a value that was once published.

| Setting | Needed | What it does |
|---|---|---|
| `Auth__SigningKey` | Yes | Signs sign-in tokens. 32 characters or more. Changing it signs everyone out. |
| `Security__DataKey` | Yes | Encrypts PAN, bank and UAN numbers. **Back it up separately.** Without it those numbers can't be read, and there is no way yet to change it. |
| `ConnectionStrings__Hcm` | Yes | The database, as the restricted `hcm_app` role |
| `ConnectionStrings__HcmMigrations` | Yes, with `hcm_app` | The database, as the owner of the tables. Used only at startup. |
| `App__WebUrl` | Yes | The web address, for links in emails |
| `Cors__Origins__0` | Yes | The web address again, so browsers may call the API |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | Behind a proxy | Set to `true`. Without it every visitor seems to share one address, and one sign-in limit. Set it only when the API can't be reached except through the proxy. |
| `SeedDemo` | | `false`, which is what the container uses |
| `Smtp__Host`, `Port`, `User`, `Password`, `From` | For email | Invitations, password resets and alerts. The password reset page needs it. |
| `Razorpay__KeyId`, `KeySecret`, `WebhookSecret` | To take payments | All three, or paying online stays off. Point Razorpay's `payment.captured` webhook at `/api/v1/billing/razorpay/webhook`. |
| `Sso__*`, `Ai__*` | Optional | Single sign-on and the assistant |

## The database, first time

1. Start the API once with `ConnectionStrings__Hcm` set to the owner. It creates the tables.
2. As the owner, create the restricted role:
   `psql "$OWNER_URL" -v app_password="'a-long-password'" -f db/app-role.sql`
3. Set `ConnectionStrings__Hcm` to `hcm_app` and `ConnectionStrings__HcmMigrations` to the owner, and restart.

From then on Row-Level Security applies to everything the API does. The audit log and salary history can only be added to.

Migrations run at startup, once each, in name order. Only one instance applies them at a time. If the API can't apply one, it stops instead of running on an old schema.

## Upgrading a workspace from before this release

- **New keys.** `Auth__SigningKey` must be new, because the old default was public. Everyone signs in again.
- **PAN numbers must be entered again.** They used to be stored already masked, so the full number can't be recovered. Compliance lists who is missing one.
- **Duplicate payrolls.** If a month was run more than once, the first approved run is kept and the others are marked as copies. They no longer count in returns, payslips or totals. Check them against what the bank paid.
- **.NET 10 and Node 22 or later** on any computer that builds it.

Try the upgrade on a copy of the database first.

## Releases

- Release once a week. Watch `/health/ready` and roll back if it fails.
- No risky releases in the last three days of a month.
- Migrations only add. Remove a column one release after nothing uses it.
