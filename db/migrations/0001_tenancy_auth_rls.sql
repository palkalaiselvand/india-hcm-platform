-- Phase 0: tenancy + auth schema, PostgreSQL 16.
-- Shared database, every tenant-owned row isolated by tenant_id.
-- Defence in depth: app-level tenant filter AND Row-Level Security below.
-- The API sets the tenant per connection/transaction:
--   SELECT set_config('app.tenant_id', '<uuid-from-jwt>', true);

-- gen_random_uuid() is built into PostgreSQL 13+; no extension needed.

CREATE TABLE tenants (
    id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name        text NOT NULL,
    slug        text NOT NULL UNIQUE,
    plan        text NOT NULL DEFAULT 'Trial',
    is_active   boolean NOT NULL DEFAULT true,
    created_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE users (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id     uuid NOT NULL REFERENCES tenants(id),
    full_name     text NOT NULL,
    email         text NOT NULL,
    password_hash text NOT NULL,
    roles         text[] NOT NULL DEFAULT '{}',
    created_at    timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, email)              -- same email may exist in another tenant
);
CREATE INDEX ix_users_tenant ON users (tenant_id);

CREATE TABLE employees (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id     uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL,
    full_name     text NOT NULL,
    email         text NOT NULL,
    department    text NOT NULL DEFAULT '',
    designation   text NOT NULL DEFAULT '',
    joining_date  date NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, employee_code)      -- unique per tenant, never global
);
CREATE INDEX ix_employees_tenant ON employees (tenant_id);

CREATE TABLE audit_log (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id     uuid NOT NULL REFERENCES tenants(id),
    actor_user_id uuid NOT NULL,
    action        text NOT NULL,
    entity        text NOT NULL,
    entity_id     text NOT NULL,
    at            timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_audit_tenant_at ON audit_log (tenant_id, at DESC);

-- Row-Level Security: even a buggy query cannot cross tenants.
-- Apply this pattern to EVERY new tenant-owned table.
ALTER TABLE users     ENABLE ROW LEVEL SECURITY;
ALTER TABLE employees ENABLE ROW LEVEL SECURITY;
ALTER TABLE audit_log ENABLE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON users
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);

CREATE POLICY tenant_isolation ON employees
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);

CREATE POLICY tenant_isolation ON audit_log
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);

-- App role must NOT be superuser / BYPASSRLS, or policies are ignored.
-- CREATE ROLE hcm_app LOGIN PASSWORD '...'; GRANT SELECT,INSERT,UPDATE,DELETE
--   ON tenants, users, employees, audit_log TO hcm_app;
