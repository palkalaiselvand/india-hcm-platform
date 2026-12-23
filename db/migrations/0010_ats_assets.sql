CREATE TABLE job_openings (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    title text NOT NULL, department text NOT NULL, location text NOT NULL DEFAULT '',
    openings int NOT NULL DEFAULT 1, status text NOT NULL DEFAULT 'Open'
);
CREATE TABLE candidates (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    job_id uuid NOT NULL REFERENCES job_openings(id),
    name text NOT NULL, email text NOT NULL,
    stage text NOT NULL DEFAULT 'Applied', expected_ctc numeric(14,2) NOT NULL DEFAULT 0
);
CREATE TABLE assets (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    asset_tag text NOT NULL, name text NOT NULL, category text NOT NULL DEFAULT 'Laptop',
    assigned_to text, status text NOT NULL DEFAULT 'Available',
    UNIQUE (tenant_id, asset_tag)
);
ALTER TABLE job_openings ENABLE ROW LEVEL SECURITY;
ALTER TABLE candidates ENABLE ROW LEVEL SECURITY;
ALTER TABLE assets ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON job_openings
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON candidates
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
CREATE POLICY tenant_isolation ON assets
    USING (tenant_id = current_setting('app.tenant_id', true)::uuid)
    WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
