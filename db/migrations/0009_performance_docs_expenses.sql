CREATE TABLE goals (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL, title text NOT NULL, description text NOT NULL DEFAULT '',
    weightage int NOT NULL DEFAULT 0, progress int NOT NULL DEFAULT 0,
    status text NOT NULL DEFAULT 'Active', due_date date NOT NULL
);
CREATE TABLE performance_reviews (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL, cycle text NOT NULL,
    self_rating int NOT NULL DEFAULT 0, manager_rating int NOT NULL DEFAULT 0,
    comments text NOT NULL DEFAULT '', status text NOT NULL DEFAULT 'Draft'
);
CREATE TABLE employee_documents (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL, doc_type text NOT NULL,
    masked_number text NOT NULL, file_name text NOT NULL DEFAULT '',
    status text NOT NULL DEFAULT 'PendingVerification'
);
CREATE TABLE expense_claims (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    employee_code text NOT NULL, category text NOT NULL,
    amount numeric(12,2) NOT NULL, expense_date date NOT NULL,
    description text NOT NULL DEFAULT '', status text NOT NULL DEFAULT 'Pending'
);
ALTER TABLE goals ENABLE ROW LEVEL SECURITY;
ALTER TABLE performance_reviews ENABLE ROW LEVEL SECURITY;
ALTER TABLE employee_documents ENABLE ROW LEVEL SECURITY;
ALTER TABLE expense_claims ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON goals
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON performance_reviews
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON employee_documents
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON expense_claims
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
