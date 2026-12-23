CREATE TABLE subscriptions (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    plan_id text NOT NULL, employee_count int NOT NULL,
    status text NOT NULL DEFAULT 'Active', current_period_end date NOT NULL
);
CREATE TABLE invoices (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    number text NOT NULL, plan_id text NOT NULL, employee_count int NOT NULL,
    subtotal numeric(12,2) NOT NULL, gst numeric(12,2) NOT NULL, total numeric(12,2) NOT NULL,
    status text NOT NULL DEFAULT 'Issued', issued_on date NOT NULL,
    UNIQUE (tenant_id, number)
);
ALTER TABLE subscriptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE invoices ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON subscriptions
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON invoices
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
