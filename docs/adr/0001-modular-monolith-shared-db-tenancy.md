# ADR 0001: Modular monolith, shared DB with tenant_id + RLS
Status: Accepted (Phase 0)
Decision: One deployable API with strict module boundaries. All customers
share one PostgreSQL database; every tenant-owned row carries tenant_id,
enforced by app-level filtering AND PostgreSQL Row-Level Security.
Why: fastest path to MVP, strongest isolation per rupee, and tenant_id
everywhere preserves a later move of a large tenant to a dedicated DB.
Consequence: cross-tenant tests are mandatory for every new resource.
