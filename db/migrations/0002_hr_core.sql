-- Phase 1: HR Core — departments, locations, richer employee, lifecycle.
CREATE TABLE departments (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    name text NOT NULL, code text NOT NULL DEFAULT '',
    UNIQUE (tenant_id, name)
);
CREATE TABLE work_locations (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    name text NOT NULL, city text NOT NULL DEFAULT '', state text NOT NULL DEFAULT '',
    UNIQUE (tenant_id, name)
);
ALTER TABLE employees
    ADD COLUMN phone text NOT NULL DEFAULT '',
    ADD COLUMN location text NOT NULL DEFAULT '',
    ADD COLUMN manager_employee_code text,
    ADD COLUMN employment_type text NOT NULL DEFAULT 'FullTime',
    ADD COLUMN status text NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Probation','Active','OnNotice','Exited')),
    ADD COLUMN grade text NOT NULL DEFAULT '';
CREATE UNIQUE INDEX ux_employees_tenant_email ON employees (tenant_id, lower(email));
CREATE INDEX ix_employees_tenant_dept ON employees (tenant_id, department);
CREATE INDEX ix_employees_tenant_status ON employees (tenant_id, status);

ALTER TABLE departments ENABLE ROW LEVEL SECURITY;
ALTER TABLE work_locations ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON departments
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON work_locations
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
