using Hcm.Domain;
using Hcm.Infrastructure;
using Npgsql;

namespace Hcm.Tests;

/// <summary>What only a real database can show. These run when HCM_TEST_POSTGRES is set, as it is in CI.</summary>
[Trait("Category", "Integration")]
public class PostgresTests
{
    private sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute() { if (!TestDatabase.Available) Skip = "Set HCM_TEST_POSTGRES to run this."; }
    }
    private static Task Execute(string db, string sql) => TestDatabase.Execute(db, sql);
    private static Task<object?> Scalar(string db, string sql) => TestDatabase.Scalar(db, sql);

    [PostgresFact]
    public async Task EveryTenantTable_HasRowLevelSecurity_AndTheApiRoleCannotAvoidIt()
    {
        var open = await Scalar(TestDatabase.Owner, """
            SELECT string_agg(c.relname, ', ') FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
            WHERE c.relkind = 'r' AND c.relnamespace = 'public'::regnamespace
              AND (NOT c.relrowsecurity OR NOT EXISTS (SELECT 1 FROM pg_policies p WHERE p.tablename = c.relname AND p.policyname = 'tenant_isolation' AND p.with_check IS NOT NULL))
            """);
        Assert.True(open is DBNull or null, $"No Row-Level Security on: {open}");
        Assert.Equal(false, await Scalar(TestDatabase.App, "SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = current_user"));
        Assert.Equal(0L, await Scalar(TestDatabase.App, "SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tableowner = current_user"));
    }

    [PostgresFact]
    public async Task ApiRole_SeesAndWritesOnlyTheTenantThatIsSet()
    {
        var store = Stores.Open("postgres");
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        foreach (var id in new[] { a, b })
        {
            await store.AddTenant(new Tenant(id, $"T {id:N}", $"t-{id:N}", "Trial", DateTimeOffset.UtcNow));
            await store.EnsureDepartment(id, "Engineering");
        }
        // Queries with no tenant filter at all, the mistake RLS is there to catch.
        Assert.Equal(1L, await Count(a.ToString()));
        Assert.Equal(0L, await Count(""));
        Assert.Equal(0L, await Count(null));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Execute(TestDatabase.App,
            $"SELECT set_config('app.tenant_id', '{a}', false); INSERT INTO departments (id, tenant_id, name) VALUES (gen_random_uuid(), '{b}', 'Sneaky')"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);

        static async Task<long> Count(string? tenant)
        {
            await using var connection = new NpgsqlConnection(TestDatabase.App);
            await connection.OpenAsync();
            if (tenant is not null) await new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', false)", connection).ExecuteNonQueryAsync();
            return (long)(await new NpgsqlCommand("SELECT count(*) FROM departments", connection).ExecuteScalarAsync())!;
        }
    }

    [PostgresFact]
    public async Task ApiRole_CannotRewriteTheAuditLogOrSalaryHistory()
    {
        foreach (var sql in new[] { "UPDATE audit_log SET action = 'x'", "DELETE FROM audit_log", "UPDATE salary_revisions SET monthly_basic = 1", "DELETE FROM salary_revisions", "INSERT INTO schema_migrations(name) VALUES ('x')" })
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => Execute(TestDatabase.App, sql))).SqlState);
    }

    [PostgresFact]
    public async Task Startup_NothingPending_WorksWithTheRestrictedRole_AndPendingFailsLoudly()
    {
        Assert.Equal(0, await Migrator.Run(TestDatabase.App, null, TestDatabase.Migrations));
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var f in Directory.GetFiles(TestDatabase.Migrations)) File.Copy(f, Path.Combine(folder.FullName, Path.GetFileName(f)));
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "9999_new.sql"), "SELECT 1");
            Assert.Contains("HcmMigrations", (await Assert.ThrowsAsync<InvalidOperationException>(() => Migrator.Run(TestDatabase.App, null, folder.FullName))).Message);
        }
        finally { folder.Delete(true); }
        Assert.Throws<DirectoryNotFoundException>(() => Migrator.FindDirectory(Path.Combine(Path.GetTempPath(), "nowhere"), "."));
    }

    [PostgresFact]
    public async Task Migrations_TwoInstancesStartingTogether_ApplyEachFileOnce()
    {
        var db = await TestDatabase.Create();
        var applied = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Migrator.Run(db, null, TestDatabase.Migrations)));
        Assert.Equal(Directory.GetFiles(TestDatabase.Migrations, "*.sql").Length, applied.Sum());
    }

    [PostgresFact]
    public async Task Upgrade_FromTheVersionBefore_KeepsPayrollAndMarksDuplicateRuns()
    {
        var db = await TestDatabase.Create();
        var before = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var f in Directory.GetFiles(TestDatabase.Migrations).Where(f => string.CompareOrdinal(Path.GetFileName(f), "0012") < 0)) File.Copy(f, Path.Combine(before.FullName, Path.GetFileName(f)));
            await Migrator.Run(db, null, before.FullName);
        }
        finally { before.Delete(true); }
        Guid t = Guid.NewGuid(), user = Guid.NewGuid(), paid = Guid.NewGuid(), extra = Guid.NewGuid(), preview = Guid.NewGuid(), solo = Guid.NewGuid();
        await Execute(db, $"""
            INSERT INTO tenants (id, name, slug, plan) VALUES ('{t}', 'Old', 'old', 'Trial');
            INSERT INTO users (id, tenant_id, full_name, email, password_hash, roles, totp_secret, mfa_enabled) VALUES ('{user}', '{t}', 'A', 'a@old.example', 'h', ARRAY['TenantAdmin'], 'UNFINISHED', false);
            INSERT INTO employees (id, tenant_id, employee_code, full_name, email, department, designation, joining_date) VALUES (gen_random_uuid(), '{t}', 'E1', 'Asha', 'e@old.example', 'Eng', 'Dev', '2024-05-06');
            INSERT INTO salary_assignments (id, tenant_id, employee_code, monthly_basic, monthly_hra, monthly_allowances, state, regime, annual_deductions) VALUES (gen_random_uuid(), '{t}', 'E1', 50000, 20000, 10000, 'Karnataka', 'New', 0);
            INSERT INTO payroll_runs (id, tenant_id, month, status, employee_count, total_gross, total_net, tax_rule_version, created_at) VALUES
              ('{preview}', '{t}', '2026-11', 'Preview', 1, 80000, 78000, 1, '2026-11-27'), ('{paid}', '{t}', '2026-11', 'Approved', 1, 80000, 78000, 1, '2026-11-28'),
              ('{extra}', '{t}', '2026-11', 'Approved', 1, 80000, 78000, 1, '2026-11-29'), ('{solo}', '{t}', '2026-12', 'Preview', 1, 80000, 78000, 1, '2026-12-20');
            INSERT INTO payslips (id, tenant_id, payroll_run_id, employee_code, month, gross, pf, esi, professional_tax, tds, net, tax_rule_version)
              SELECT gen_random_uuid(), '{t}', id, 'E1', month, 80000, 1800, 0, 200, 0, 78000, 1 FROM payroll_runs;
            """);
        Assert.Equal(1, await Migrator.Run(db, null, TestDatabase.Migrations));

        await using var source = NpgsqlDataSource.Create(db);
        var store = new PostgresHcmStore(source);
        var runs = await store.ListPayrollRuns(t);
        Assert.Equal(4, runs.Count);                                                                 // nothing is lost
        Assert.Equal([paid, solo], runs.Where(r => !r.Duplicate).OrderBy(r => r.Month).Select(r => r.Id)); // the first approved run counts
        Assert.Equal(paid, (await store.FindPayrollRunForMonth(t, "2026-11"))!.Id);
        Assert.Equal("Asha", Assert.Single(await store.ListPayslips(t, paid)).Detail.EmployeeName);
        Assert.Single(await store.ListFinalPayslips(t, "2026-11", "2026-11"));                        // the duplicate does not count twice
        var salary = Assert.Single(await store.ListSalaries(t));
        Assert.Equal((80000m, new DateOnly(2024, 5, 6)), (salary.MonthlyGross, salary.EffectiveFrom));
        var upgraded = (await store.FindUserById(t, user))!;
        Assert.Equal((null, "UNFINISHED", false), (upgraded.TotpSecret, upgraded.PendingTotpSecret, upgraded.MfaEnabled));
        Assert.Equal("Active", upgraded.Status);
    }
}
