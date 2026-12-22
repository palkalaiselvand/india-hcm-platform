-- Payroll + versioned, data-driven tax rules. Same tenant_id + RLS pattern.
CREATE TABLE tax_rule_sets (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    version int NOT NULL, financial_year text NOT NULL, effective_from date NOT NULL,
    rules jsonb NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, version)
);
CREATE TABLE salary_assignments (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL,
    monthly_basic numeric(14,2) NOT NULL, monthly_hra numeric(14,2) NOT NULL,
    monthly_allowances numeric(14,2) NOT NULL, state text NOT NULL DEFAULT 'Karnataka',
    regime text NOT NULL DEFAULT 'New', annual_deductions numeric(14,2) NOT NULL DEFAULT 0,
    UNIQUE (tenant_id, employee_code)
);
CREATE TABLE payroll_runs (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    month text NOT NULL, status text NOT NULL DEFAULT 'Preview',
    employee_count int NOT NULL, total_gross numeric(16,2) NOT NULL,
    total_net numeric(16,2) NOT NULL, tax_rule_version int NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE payslips (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    payroll_run_id uuid NOT NULL REFERENCES payroll_runs(id),
    employee_code text NOT NULL, month text NOT NULL,
    gross numeric(14,2) NOT NULL, pf numeric(14,2) NOT NULL, esi numeric(14,2) NOT NULL,
    professional_tax numeric(14,2) NOT NULL, tds numeric(14,2) NOT NULL,
    net numeric(14,2) NOT NULL, tax_rule_version int NOT NULL
);
ALTER TABLE tax_rule_sets ENABLE ROW LEVEL SECURITY;
ALTER TABLE salary_assignments ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE payslips ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON tax_rule_sets
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON salary_assignments
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON payroll_runs
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON payslips
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
