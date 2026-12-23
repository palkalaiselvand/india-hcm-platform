-- One payroll flow from invited users to a bank file, plus everything a restricted database role needs.
-- Expand only: every new column has a default or is nullable, so the previous API version keeps working
-- while this one rolls out. salary_assignments stays in place (unused) until a later contract migration.

-- ---- Users, devices and single-use links ----
ALTER TABLE users
    ADD COLUMN pending_totp_secret text,
    ADD COLUMN last_totp_step bigint NOT NULL DEFAULT 0,
    ADD COLUMN backup_code_hashes text[] NOT NULL DEFAULT '{}',
    ADD COLUMN status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Invited','Active','Disabled')),
    ADD COLUMN last_seen_at timestamptz,
    ADD COLUMN failed_sign_ins int NOT NULL DEFAULT 0,
    ADD COLUMN locked_until timestamptz;
-- The old enrolment stored a secret and switched MFA off before a code was checked. A secret without MFA
-- is an unfinished enrolment, so it is not a sign-in factor.
UPDATE users SET pending_totp_secret = totp_secret, totp_secret = NULL WHERE NOT mfa_enabled AND totp_secret IS NOT NULL;

ALTER TABLE refresh_tokens
    ADD COLUMN device text NOT NULL DEFAULT '',
    ADD COLUMN signed_in_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN last_used_at timestamptz NOT NULL DEFAULT now();
CREATE INDEX ix_refresh_tokens_user ON refresh_tokens (tenant_id, user_id);

CREATE TABLE account_tokens (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    user_id uuid NOT NULL REFERENCES users(id),
    purpose text NOT NULL, token_hash text NOT NULL UNIQUE,
    expires_at timestamptz NOT NULL, used_at timestamptz
);

CREATE TABLE tenant_settings (
    tenant_id uuid PRIMARY KEY REFERENCES tenants(id),
    settings jsonb NOT NULL
);

-- ---- People ----
ALTER TABLE employees ADD COLUMN exit_date date;
ALTER TABLE employee_documents
    ADD COLUMN number_cipher text NOT NULL DEFAULT '',
    ADD COLUMN expires_on date;

CREATE TABLE pay_details (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL,
    bank_name text NOT NULL DEFAULT '', ifsc text NOT NULL DEFAULT '',
    account_cipher text NOT NULL DEFAULT '', account_last4 text NOT NULL DEFAULT '',
    account_fingerprint text NOT NULL DEFAULT '',
    pan_cipher text NOT NULL DEFAULT '', pan_last4 text NOT NULL DEFAULT '',
    uan_cipher text NOT NULL DEFAULT '', uan_last4 text NOT NULL DEFAULT '',
    esi_cipher text NOT NULL DEFAULT '', esi_last4 text NOT NULL DEFAULT '',
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, employee_code)
);

-- ---- Time and claims: who decided, when and why ----
ALTER TABLE leave_requests
    ADD COLUMN requested_at timestamptz, ADD COLUMN decided_by uuid,
    ADD COLUMN decided_by_name text NOT NULL DEFAULT '', ADD COLUMN decided_at timestamptz,
    ADD COLUMN decision_note text NOT NULL DEFAULT '';
ALTER TABLE leave_requests DROP CONSTRAINT leave_requests_status_check;
ALTER TABLE leave_requests ADD CONSTRAINT leave_requests_status_check
    CHECK (status IN ('Pending','Approved','Rejected','Cancelled'));
CREATE INDEX ix_leave_tenant_employee ON leave_requests (tenant_id, lower(employee_code));

ALTER TABLE attendance_regularizations
    ADD COLUMN check_in time, ADD COLUMN check_out time, ADD COLUMN requested_at timestamptz,
    ADD COLUMN decided_by_name text NOT NULL DEFAULT '', ADD COLUMN decision_note text NOT NULL DEFAULT '';

ALTER TABLE expense_claims
    ADD COLUMN requested_at timestamptz, ADD COLUMN decided_by uuid,
    ADD COLUMN decided_by_name text NOT NULL DEFAULT '', ADD COLUMN decided_at timestamptz,
    ADD COLUMN decision_note text NOT NULL DEFAULT '', ADD COLUMN paid_month text;

-- ---- Salary history: a change adds a row and never overwrites one ----
CREATE TABLE salary_revisions (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL,
    monthly_basic numeric(14,2) NOT NULL, monthly_hra numeric(14,2) NOT NULL, monthly_allowances numeric(14,2) NOT NULL,
    state text NOT NULL, regime text NOT NULL DEFAULT 'New', annual_deductions numeric(14,2) NOT NULL DEFAULT 0,
    effective_from date NOT NULL, reason text NOT NULL DEFAULT 'Joined',
    approved_by_name text NOT NULL DEFAULT '', created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_salary_revisions_employee ON salary_revisions (tenant_id, lower(employee_code), effective_from);
INSERT INTO salary_revisions (tenant_id, employee_code, monthly_basic, monthly_hra, monthly_allowances, state, regime, annual_deductions, effective_from)
SELECT s.tenant_id, s.employee_code, s.monthly_basic, s.monthly_hra, s.monthly_allowances, s.state, s.regime, s.annual_deductions,
       COALESCE(e.joining_date, DATE '2000-01-01')
FROM salary_assignments s
LEFT JOIN employees e ON e.tenant_id = s.tenant_id AND lower(e.employee_code) = lower(s.employee_code);

-- ---- One payroll run a month, with a second person approving ----
ALTER TABLE payroll_runs
    ADD COLUMN live_month text,
    ADD COLUMN prepared_by uuid, ADD COLUMN prepared_by_name text NOT NULL DEFAULT '',
    ADD COLUMN submitted_at timestamptz,
    ADD COLUMN approved_by uuid, ADD COLUMN approved_by_name text NOT NULL DEFAULT '', ADD COLUMN approved_at timestamptz,
    ADD COLUMN paid_at timestamptz, ADD COLUMN shared_at timestamptz,
    ADD COLUMN sent_back_note text NOT NULL DEFAULT '',
    ADD COLUMN decisions jsonb NOT NULL DEFAULT '{}';
-- Months that already have several runs keep them all. The first approved run (or the latest preview) is the
-- one that counts; the others stay visible as duplicates with live_month NULL, so nothing is hidden or lost.
UPDATE payroll_runs r SET live_month = r.month
FROM (SELECT DISTINCT ON (tenant_id, month) id FROM payroll_runs
      ORDER BY tenant_id, month, (status = 'Approved') DESC,
               CASE WHEN status = 'Approved' THEN created_at END ASC, created_at DESC) keep
WHERE r.id = keep.id;
CREATE UNIQUE INDEX ux_payroll_runs_live_month ON payroll_runs (tenant_id, live_month);
-- Payslips from runs approved before sharing existed were already visible to employees.
UPDATE payroll_runs SET shared_at = created_at, approved_at = created_at WHERE status = 'Approved';

-- Everything needed to explain, pay and report a payslip later. Older payslips keep the figures they had.
ALTER TABLE payslips ADD COLUMN detail jsonb NOT NULL DEFAULT '{}';
UPDATE payslips p SET detail = jsonb_build_object('employeeName', e.full_name, 'designation', e.designation, 'department', e.department,
        'fullMonthGross', p.gross, 'joinedOn', e.joining_date)
FROM employees e WHERE e.tenant_id = p.tenant_id AND lower(e.employee_code) = lower(p.employee_code);
CREATE INDEX ix_payslips_run ON payslips (tenant_id, payroll_run_id);
CREATE INDEX ix_payslips_employee ON payslips (tenant_id, lower(employee_code), month);

CREATE TABLE change_requests (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    kind text NOT NULL, subject text NOT NULL, title text NOT NULL, detail text NOT NULL DEFAULT '',
    payload jsonb NOT NULL,
    requested_by uuid NOT NULL, requested_by_name text NOT NULL DEFAULT '', requested_at timestamptz NOT NULL DEFAULT now(),
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending','Approved','Rejected','Cancelled')),
    decided_by uuid, decided_by_name text NOT NULL DEFAULT '', decided_at timestamptz, note text NOT NULL DEFAULT ''
);
CREATE INDEX ix_change_requests_status ON change_requests (tenant_id, status);

CREATE TABLE compliance_filings (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    kind text NOT NULL, period text NOT NULL, amount numeric(16,2) NOT NULL DEFAULT 0,
    reference text NOT NULL DEFAULT '', filed_on date NOT NULL, filed_by_name text NOT NULL DEFAULT '',
    UNIQUE (tenant_id, kind, period)
);

-- ---- Platform ----
ALTER TABLE api_keys ADD COLUMN last_used_at timestamptz;
ALTER TABLE notifications ADD COLUMN read_at timestamptz;
UPDATE notifications SET read_at = created_at;
ALTER TABLE invoices ADD COLUMN payment_order_id text, ADD COLUMN payment_id text, ADD COLUMN paid_at timestamptz;
ALTER TABLE audit_log
    ADD COLUMN title text NOT NULL DEFAULT '', ADD COLUMN detail text NOT NULL DEFAULT '', ADD COLUMN actor_name text NOT NULL DEFAULT '';

-- ---- Row-Level Security ----
DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['account_tokens','tenant_settings','pay_details','salary_revisions','change_requests','compliance_filings'] LOOP
        EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON %I USING (true)', t);
    END LOOP;
    -- With no tenant set, current_setting returns '' on a reused connection and the cast to uuid fails.
    -- NULLIF makes that "no rows" instead of an error, on every tenant-owned table.
    FOR t IN SELECT tablename FROM pg_policies WHERE schemaname = current_schema() AND policyname = 'tenant_isolation' LOOP
        EXECUTE format('ALTER POLICY tenant_isolation ON %I
            USING (tenant_id = NULLIF(current_setting(''app.tenant_id'', true), '''')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting(''app.tenant_id'', true), '''')::uuid)', t);
    END LOOP;
END $$;

-- API keys, refresh tokens and account links arrive before the tenant is known, and RLS then hides every row.
-- This runs as the table owner but gives away only which tenant a hash belongs to. The API sets that tenant
-- and reads the row under its policy.
CREATE FUNCTION hcm_tenant_for_hash(p_kind text, p_hash text) RETURNS uuid
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, public AS $$
    SELECT CASE p_kind
        WHEN 'api_key' THEN (SELECT tenant_id FROM public.api_keys WHERE key_hash = p_hash)
        WHEN 'refresh' THEN (SELECT tenant_id FROM public.refresh_tokens WHERE token_hash = p_hash)
        WHEN 'account' THEN (SELECT tenant_id FROM public.account_tokens WHERE token_hash = p_hash)
    END
$$;
REVOKE ALL ON FUNCTION hcm_tenant_for_hash(text, text) FROM PUBLIC;
