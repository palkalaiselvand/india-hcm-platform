# Demo seed
Phase 0 demo tenants are seeded by the API on startup (`SeedDemo=true`, default
for local/demo only — disable in production). See `DemoSeed` in
`src/modules/Hcm.Infrastructure`. SQL seeding arrives with the PostgreSQL
store in Phase 1; the seed must stay idempotent and tenant-scoped.
