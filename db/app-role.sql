-- Run once, as the owner of the tables, to create the role the API uses in production.
--   psql "$OWNER_URL" -v app_password="'choose-a-long-password'" -f db/app-role.sql
-- The role owns nothing and cannot bypass Row-Level Security, so the tenant policies apply to it.
-- Then set ConnectionStrings:Hcm to this role and ConnectionStrings:HcmMigrations to the owner.
CREATE ROLE hcm_app LOGIN PASSWORD :app_password NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
GRANT USAGE ON SCHEMA public TO hcm_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO hcm_app;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO hcm_app;
-- Tables and functions from later migrations get the same rights.
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO hcm_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT EXECUTE ON FUNCTIONS TO hcm_app;
-- The audit log and salary history are append-only, and only the owner may record migrations.
REVOKE UPDATE, DELETE ON audit_log, salary_revisions FROM hcm_app;
REVOKE INSERT, UPDATE, DELETE ON schema_migrations FROM hcm_app;
