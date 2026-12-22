-- Phase 1b: Onboarding, Time, Leave. Same tenant_id + RLS pattern.
CREATE TABLE onboarding_cases (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    candidate_name text NOT NULL, email text NOT NULL,
    department text NOT NULL DEFAULT '', designation text NOT NULL DEFAULT '',
    joining_date date NOT NULL, status text NOT NULL DEFAULT 'Invited',
    checklist text[] NOT NULL DEFAULT '{}', completed text[] NOT NULL DEFAULT '{}'
);
CREATE TABLE leave_requests (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL, leave_type text NOT NULL,
    from_date date NOT NULL, to_date date NOT NULL, days numeric(5,1) NOT NULL,
    reason text NOT NULL DEFAULT '', status text NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending','Approved','Rejected'))
);
CREATE TABLE attendance_records (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL, date date NOT NULL,
    check_in timestamptz, check_out timestamptz,
    status text NOT NULL DEFAULT 'Present', source text NOT NULL DEFAULT 'Web',
    UNIQUE (tenant_id, employee_code, date)
);
ALTER TABLE onboarding_cases ENABLE ROW LEVEL SECURITY;
ALTER TABLE leave_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE attendance_records ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON onboarding_cases
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON leave_requests
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON attendance_records
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
