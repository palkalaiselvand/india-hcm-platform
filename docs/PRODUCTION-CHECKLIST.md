# Before going live

## Pay is right
- [ ] A chartered accountant has signed off [TAX-RULES.md](TAX-RULES.md)
- [ ] One past month was run beside the current payroll, and every payslip matched
- [ ] The bank accepted a test upload of the bank file. Each bank has its own format, and the file is a general one.
- [ ] The EPFO portal accepted a test PF return file
- [ ] Second approval is on for payroll and bank changes

## Keys and access
- [ ] `Auth:SigningKey` and `Security:DataKey` are new, random and in a secret store
- [ ] `Security:DataKey` has a separate, tested backup
- [ ] The API connects as `hcm_app`, not as the owner of the tables
- [ ] `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` behind a proxy, and the API can't be reached around it
- [ ] `Cors:Origins` and `App:WebUrl` are the real web address only
- [ ] HTTPS everywhere
- [ ] Two-step sign-in is required for admins
- [ ] `SeedDemo=false`, and no demo workspaces

## Running it
- [ ] Email works: send yourself an invitation and a password reset
- [ ] Backups are on, and one was restored as a test
- [ ] Data stays in India
- [ ] Alerts on `/health/ready` and on errors in the log
- [ ] Rate limits suit the largest office, with a firewall in front

## Law and trust
- [ ] A security test by an outside firm, before the first paying customer
- [ ] How long to keep the audit log and personal data is decided (DPDP Act)
- [ ] Data-processing agreements are signed
