# Production hardening checklist

- [ ] `SeedDemo=false`, demo tenants removed
- [ ] `Auth:SigningKey` from Key Vault/Secrets Manager (32+ chars), rotated quarterly
- [ ] PostgreSQL app role is NOT table owner/superuser (RLS must apply)
- [ ] `Cors:Origins` set to the real web origin only
- [ ] TLS everywhere; HSTS on (automatic outside Development)
- [ ] MFA enforced for TenantAdmin/PayrollAdmin
- [ ] SSO configured (Sso:*) or password policy reviewed
- [ ] SMTP configured (Smtp:*) and notification dispatch scheduled
- [ ] Backups: PITR enabled, restore drilled; India-region data residency
- [ ] Rate limits reviewed; WAF in front of API
- [ ] Audit log export + retention (DPDP), data-processing agreements signed
- [ ] Payroll freeze respected in release calendar
- [ ] VAPT before first paying customer; dependency scanning in CI
