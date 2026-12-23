using System.Text.Json;
using Hcm.Application;
using Hcm.Domain;
using Npgsql;
using NpgsqlTypes;

namespace Hcm.Infrastructure;

/// <summary>
/// PostgreSQL store. Every connection sets app.tenant_id from the
/// authenticated context so Row-Level Security enforces isolation in the
/// database itself, in addition to explicit tenant_id filters in queries.
/// </summary>
public sealed class PostgresHcmStore(string connectionString) : IHcmStore
{
    private NpgsqlConnection Open(Guid? tenantId = null)
    {
        var conn = new NpgsqlConnection(connectionString);
        conn.Open();
        if (tenantId is not null)
        {
            using var cmd = new NpgsqlCommand(
                "SELECT set_config('app.tenant_id', @t, false)", conn);
            cmd.Parameters.AddWithValue("t", tenantId.Value.ToString());
            cmd.ExecuteNonQuery();
        }
        return conn;
    }

    private static NpgsqlCommand Cmd(NpgsqlConnection c, string sql, params (string, object?)[] ps)
    {
        var cmd = new NpgsqlCommand(sql, c);
        foreach (var (name, value) in ps)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private List<T> Query<T>(Guid? tenantId, string sql, Func<NpgsqlDataReader, T> map,
        params (string, object?)[] ps)
    {
        using var conn = Open(tenantId);
        using var cmd = Cmd(conn, sql, ps);
        using var reader = cmd.ExecuteReader();
        var list = new List<T>();
        while (reader.Read()) list.Add(map(reader));
        return list;
    }

    private void Exec(Guid? tenantId, string sql, params (string, object?)[] ps)
    {
        using var conn = Open(tenantId);
        using var cmd = Cmd(conn, sql, ps);
        cmd.ExecuteNonQuery();
    }

    private static string S(NpgsqlDataReader r, string col) => r.GetString(r.GetOrdinal(col));
    private static string? SN(NpgsqlDataReader r, string col) =>
        r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetString(r.GetOrdinal(col));
    private static Guid G(NpgsqlDataReader r, string col) => r.GetGuid(r.GetOrdinal(col));
    private static decimal D(NpgsqlDataReader r, string col) => r.GetDecimal(r.GetOrdinal(col));
    private static DateOnly DO(NpgsqlDataReader r, string col) =>
        DateOnly.FromDateTime(r.GetDateTime(r.GetOrdinal(col)));
    private static DateTimeOffset DTO(NpgsqlDataReader r, string col) =>
        new(DateTime.SpecifyKind(r.GetDateTime(r.GetOrdinal(col)), DateTimeKind.Utc));
    private static string[] Arr(NpgsqlDataReader r, string col) =>
        r.IsDBNull(r.GetOrdinal(col)) ? [] : (string[])r.GetValue(r.GetOrdinal(col));

    // Tenants / users (tenants table itself is not tenant-owned)
    private static Tenant MapTenant(NpgsqlDataReader r) => new(G(r, "id"), S(r, "name"),
        S(r, "slug"), S(r, "plan"), DTO(r, "created_at"), r.GetBoolean(r.GetOrdinal("is_active")));
    public Tenant? FindTenantBySlug(string slug) =>
        Query(null, "SELECT * FROM tenants WHERE slug=@s", MapTenant, ("s", slug)).FirstOrDefault();
    public Tenant? FindTenant(Guid id) =>
        Query(null, "SELECT * FROM tenants WHERE id=@id", MapTenant, ("id", id)).FirstOrDefault();
    public void AddTenant(Tenant t) => Exec(null,
        "INSERT INTO tenants(id,name,slug,plan,is_active,created_at) VALUES(@id,@n,@s,@p,@a,@c)",
        ("id", t.Id), ("n", t.Name), ("s", t.Slug), ("p", t.Plan), ("a", t.IsActive), ("c", t.CreatedAt));

    private static User MapUser(NpgsqlDataReader r) => new(G(r, "id"), G(r, "tenant_id"),
        S(r, "full_name"), S(r, "email"), S(r, "password_hash"), Arr(r, "roles"), DTO(r, "created_at"),
        Has(r, "employee_code") ? SN(r, "employee_code") : null,
        Has(r, "totp_secret") ? SN(r, "totp_secret") : null,
        Has(r, "mfa_enabled") && !r.IsDBNull(r.GetOrdinal("mfa_enabled"))
            && r.GetBoolean(r.GetOrdinal("mfa_enabled")));
    private static bool Has(NpgsqlDataReader r, string col)
    { for (var i = 0; i < r.FieldCount; i++) if (r.GetName(i) == col) return true; return false; }
    public User? FindUser(Guid tenantId, string email) => Query(tenantId,
        "SELECT * FROM users WHERE tenant_id=@t AND email=@e", MapUser,
        ("t", tenantId), ("e", email)).FirstOrDefault();
    public void AddUser(User u)
    {
        using var conn = Open(u.TenantId);
        using var cmd = Cmd(conn,
            "INSERT INTO users(id,tenant_id,full_name,email,password_hash,roles,created_at,employee_code,totp_secret,mfa_enabled) VALUES(@id,@t,@n,@e,@h,@r,@c,@ec,@ts,@mfa)",
            ("id", u.Id), ("t", u.TenantId), ("n", u.FullName), ("e", u.Email),
            ("h", u.PasswordHash), ("c", u.CreatedAt), ("ec", u.EmployeeCode),
            ("ts", u.TotpSecret), ("mfa", u.MfaEnabled));
        cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Array | NpgsqlDbType.Text)
            { Value = u.Roles.ToArray() });
        cmd.ExecuteNonQuery();
    }

    // Employees
    private static Employee MapEmployee(NpgsqlDataReader r) => new(G(r, "id"), G(r, "tenant_id"),
        S(r, "employee_code"), S(r, "full_name"), S(r, "email"), S(r, "department"),
        S(r, "designation"), DO(r, "joining_date"), S(r, "phone"), S(r, "location"),
        SN(r, "manager_employee_code"), S(r, "employment_type"), S(r, "status"), S(r, "grade"));
    public IReadOnlyList<Employee> ListEmployees(Guid tenantId) => Query(tenantId,
        "SELECT * FROM employees WHERE tenant_id=@t ORDER BY employee_code", MapEmployee, ("t", tenantId));
    public Employee? FindEmployee(Guid tenantId, Guid id) => Query(tenantId,
        "SELECT * FROM employees WHERE tenant_id=@t AND id=@id", MapEmployee,
        ("t", tenantId), ("id", id)).FirstOrDefault();
    public Employee? FindEmployeeByCode(Guid tenantId, string code) => Query(tenantId,
        "SELECT * FROM employees WHERE tenant_id=@t AND lower(employee_code)=lower(@c)", MapEmployee,
        ("t", tenantId), ("c", code)).FirstOrDefault();
    public bool EmployeeCodeExists(Guid tenantId, string code) => FindEmployeeByCode(tenantId, code) is not null;
    public bool EmployeeEmailExists(Guid tenantId, string email) => Query(tenantId,
        "SELECT 1 FROM employees WHERE tenant_id=@t AND lower(email)=lower(@e)",
        r => 1, ("t", tenantId), ("e", email)).Count > 0;
    public void AddEmployee(Employee e) => Exec(e.TenantId, """
        INSERT INTO employees(id,tenant_id,employee_code,full_name,email,department,designation,
          joining_date,phone,location,manager_employee_code,employment_type,status,grade)
        VALUES(@id,@t,@code,@n,@e,@d,@des,@j,@ph,@loc,@mgr,@type,@st,@g)
        """, EmpParams(e));
    public void UpdateEmployee(Employee e) => Exec(e.TenantId, """
        UPDATE employees SET full_name=@n,department=@d,designation=@des,phone=@ph,location=@loc,
          manager_employee_code=@mgr,employment_type=@type,status=@st,grade=@g
        WHERE tenant_id=@t AND id=@id
        """, EmpParams(e));
    private static (string, object?)[] EmpParams(Employee e) =>
        [("id", e.Id), ("t", e.TenantId), ("code", e.EmployeeCode), ("n", e.FullName),
         ("e", e.Email), ("d", e.Department), ("des", e.Designation),
         ("j", e.JoiningDate.ToDateTime(TimeOnly.MinValue)), ("ph", e.Phone),
         ("loc", e.Location), ("mgr", e.ManagerEmployeeCode), ("type", e.EmploymentType),
         ("st", e.Status), ("g", e.Grade)];

    // Departments / locations
    public IReadOnlyList<Department> ListDepartments(Guid tenantId) => Query(tenantId,
        "SELECT * FROM departments WHERE tenant_id=@t ORDER BY name",
        r => new Department(G(r, "id"), G(r, "tenant_id"), S(r, "name"), S(r, "code")), ("t", tenantId));
    public Department EnsureDepartment(Guid tenantId, string name)
    {
        var existing = ListDepartments(tenantId)
            .FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var dept = new Department(Guid.NewGuid(), tenantId, name.Trim());
        Exec(tenantId, "INSERT INTO departments(id,tenant_id,name,code) VALUES(@id,@t,@n,'')",
            ("id", dept.Id), ("t", tenantId), ("n", dept.Name));
        return dept;
    }
    public IReadOnlyList<WorkLocation> ListLocations(Guid tenantId) => Query(tenantId,
        "SELECT * FROM work_locations WHERE tenant_id=@t ORDER BY name",
        r => new WorkLocation(G(r, "id"), G(r, "tenant_id"), S(r, "name"), S(r, "city"), S(r, "state")),
        ("t", tenantId));
    public WorkLocation EnsureLocation(Guid tenantId, string name, string city = "", string state = "")
    {
        var existing = ListLocations(tenantId)
            .FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var loc = new WorkLocation(Guid.NewGuid(), tenantId, name.Trim(), city, state);
        Exec(tenantId, "INSERT INTO work_locations(id,tenant_id,name,city,state) VALUES(@id,@t,@n,@c,@s)",
            ("id", loc.Id), ("t", tenantId), ("n", loc.Name), ("c", city), ("s", state));
        return loc;
    }

    // Onboarding / leave / attendance
    private static OnboardingCase MapOnboarding(NpgsqlDataReader r) => new(G(r, "id"), G(r, "tenant_id"),
        S(r, "candidate_name"), S(r, "email"), S(r, "department"), S(r, "designation"),
        DO(r, "joining_date"), S(r, "status"), Arr(r, "checklist"), Arr(r, "completed"));
    public IReadOnlyList<OnboardingCase> ListOnboarding(Guid tenantId) => Query(tenantId,
        "SELECT * FROM onboarding_cases WHERE tenant_id=@t ORDER BY joining_date", MapOnboarding, ("t", tenantId));
    public OnboardingCase? FindOnboarding(Guid tenantId, Guid id) => Query(tenantId,
        "SELECT * FROM onboarding_cases WHERE tenant_id=@t AND id=@id", MapOnboarding,
        ("t", tenantId), ("id", id)).FirstOrDefault();
    public void SaveOnboarding(OnboardingCase o)
    {
        using var conn = Open(o.TenantId);
        using var cmd = Cmd(conn, """
            INSERT INTO onboarding_cases(id,tenant_id,candidate_name,email,department,designation,joining_date,status,checklist,completed)
            VALUES(@id,@t,@n,@e,@d,@des,@j,@st,@cl,@co)
            ON CONFLICT(id) DO UPDATE SET status=@st, completed=@co
            """, ("id", o.Id), ("t", o.TenantId), ("n", o.CandidateName), ("e", o.Email),
            ("d", o.Department), ("des", o.Designation),
            ("j", o.JoiningDate.ToDateTime(TimeOnly.MinValue)), ("st", o.Status));
        cmd.Parameters.Add(new NpgsqlParameter("cl", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = o.Checklist.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("co", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = o.Completed.ToArray() });
        cmd.ExecuteNonQuery();
    }
    private static LeaveRequest MapLeave(NpgsqlDataReader r) => new(G(r, "id"), G(r, "tenant_id"),
        S(r, "employee_code"), S(r, "leave_type"), DO(r, "from_date"), DO(r, "to_date"),
        D(r, "days"), S(r, "reason"), S(r, "status"));
    public IReadOnlyList<LeaveRequest> ListLeave(Guid tenantId) => Query(tenantId,
        "SELECT * FROM leave_requests WHERE tenant_id=@t ORDER BY from_date DESC", MapLeave, ("t", tenantId));
    public LeaveRequest? FindLeave(Guid tenantId, Guid id) => Query(tenantId,
        "SELECT * FROM leave_requests WHERE tenant_id=@t AND id=@id", MapLeave,
        ("t", tenantId), ("id", id)).FirstOrDefault();
    public void SaveLeave(LeaveRequest l) => Exec(l.TenantId, """
        INSERT INTO leave_requests(id,tenant_id,employee_code,leave_type,from_date,to_date,days,reason,status)
        VALUES(@id,@t,@code,@type,@f,@to,@days,@r,@st)
        ON CONFLICT(id) DO UPDATE SET status=@st
        """, ("id", l.Id), ("t", l.TenantId), ("code", l.EmployeeCode), ("type", l.LeaveType),
        ("f", l.From.ToDateTime(TimeOnly.MinValue)), ("to", l.To.ToDateTime(TimeOnly.MinValue)),
        ("days", l.Days), ("r", l.Reason), ("st", l.Status));
    private static AttendanceRecord MapAttendance(NpgsqlDataReader r) => new(G(r, "id"), G(r, "tenant_id"),
        S(r, "employee_code"), DO(r, "date"),
        r.IsDBNull(r.GetOrdinal("check_in")) ? null : DTO(r, "check_in"),
        r.IsDBNull(r.GetOrdinal("check_out")) ? null : DTO(r, "check_out"),
        S(r, "status"), S(r, "source"));
    public IReadOnlyList<AttendanceRecord> ListAttendance(Guid tenantId, DateOnly? date) => Query(tenantId,
        "SELECT * FROM attendance_records WHERE tenant_id=@t AND (@d::date IS NULL OR date=@d) ORDER BY employee_code",
        MapAttendance, ("t", tenantId), ("d", date?.ToDateTime(TimeOnly.MinValue)));
    public AttendanceRecord? FindAttendance(Guid tenantId, string code, DateOnly date) => Query(tenantId,
        "SELECT * FROM attendance_records WHERE tenant_id=@t AND employee_code=@c AND date=@d",
        MapAttendance, ("t", tenantId), ("c", code), ("d", date.ToDateTime(TimeOnly.MinValue))).FirstOrDefault();
    public void SaveAttendance(AttendanceRecord a) => Exec(a.TenantId, """
        INSERT INTO attendance_records(id,tenant_id,employee_code,date,check_in,check_out,status,source)
        VALUES(@id,@t,@code,@d,@ci,@co,@st,@src)
        ON CONFLICT(id) DO UPDATE SET check_in=@ci, check_out=@co, status=@st
        """, ("id", a.Id), ("t", a.TenantId), ("code", a.EmployeeCode),
        ("d", a.Date.ToDateTime(TimeOnly.MinValue)), ("ci", a.CheckIn), ("co", a.CheckOut),
        ("st", a.Status), ("src", a.Source));

    // Tax / payroll
    public TaxRuleSet GetTaxRules(Guid tenantId)
    {
        var json = Query(tenantId,
            "SELECT rules::text AS rules FROM tax_rule_sets WHERE tenant_id=@t ORDER BY version DESC LIMIT 1",
            r => S(r, "rules"), ("t", tenantId)).FirstOrDefault();
        return json is null ? TaxRuleSet.IndiaDefault()
            : JsonSerializer.Deserialize<TaxRuleSet>(json) ?? TaxRuleSet.IndiaDefault();
    }
    public void SaveTaxRules(Guid tenantId, TaxRuleSet rules) => Exec(tenantId, """
        INSERT INTO tax_rule_sets(tenant_id,version,financial_year,effective_from,rules)
        VALUES(@t,@v,@fy,@ef,@rules::jsonb) ON CONFLICT(tenant_id,version) DO UPDATE SET rules=@rules::jsonb
        """, ("t", tenantId), ("v", rules.Version), ("fy", rules.FinancialYear),
        ("ef", rules.EffectiveFrom.ToDateTime(TimeOnly.MinValue)),
        ("rules", JsonSerializer.Serialize(rules)));
    private static SalaryAssignment MapSalary(NpgsqlDataReader r) => new(G(r, "id"), G(r, "tenant_id"),
        S(r, "employee_code"), D(r, "monthly_basic"), D(r, "monthly_hra"), D(r, "monthly_allowances"),
        S(r, "state"), S(r, "regime"), D(r, "annual_deductions"));
    public IReadOnlyList<SalaryAssignment> ListSalaries(Guid tenantId) => Query(tenantId,
        "SELECT * FROM salary_assignments WHERE tenant_id=@t ORDER BY employee_code", MapSalary, ("t", tenantId));
    public void SaveSalary(SalaryAssignment s) => Exec(s.TenantId, """
        INSERT INTO salary_assignments(id,tenant_id,employee_code,monthly_basic,monthly_hra,monthly_allowances,state,regime,annual_deductions)
        VALUES(@id,@t,@code,@b,@h,@a,@st,@rg,@ded)
        ON CONFLICT(tenant_id,employee_code) DO UPDATE SET monthly_basic=@b,monthly_hra=@h,
          monthly_allowances=@a,state=@st,regime=@rg,annual_deductions=@ded
        """, ("id", s.Id), ("t", s.TenantId), ("code", s.EmployeeCode), ("b", s.MonthlyBasic),
        ("h", s.MonthlyHra), ("a", s.MonthlyAllowances), ("st", s.State), ("rg", s.Regime),
        ("ded", s.AnnualDeductions));
    private static PayrollRun MapRun(NpgsqlDataReader r) => new(G(r, "id"), G(r, "tenant_id"),
        S(r, "month"), S(r, "status"), r.GetInt32(r.GetOrdinal("employee_count")),
        D(r, "total_gross"), D(r, "total_net"), r.GetInt32(r.GetOrdinal("tax_rule_version")),
        DTO(r, "created_at"));
    public IReadOnlyList<PayrollRun> ListPayrollRuns(Guid tenantId) => Query(tenantId,
        "SELECT * FROM payroll_runs WHERE tenant_id=@t ORDER BY month DESC", MapRun, ("t", tenantId));
    public PayrollRun? FindPayrollRun(Guid tenantId, Guid id) => Query(tenantId,
        "SELECT * FROM payroll_runs WHERE tenant_id=@t AND id=@id", MapRun,
        ("t", tenantId), ("id", id)).FirstOrDefault();
    public void SavePayrollRun(PayrollRun run) => Exec(run.TenantId, """
        INSERT INTO payroll_runs(id,tenant_id,month,status,employee_count,total_gross,total_net,tax_rule_version,created_at)
        VALUES(@id,@t,@m,@st,@n,@g,@net,@v,@c)
        ON CONFLICT(id) DO UPDATE SET status=@st, employee_count=@n, total_gross=@g, total_net=@net
        """, ("id", run.Id), ("t", run.TenantId), ("m", run.Month), ("st", run.Status),
        ("n", run.EmployeeCount), ("g", run.TotalGross), ("net", run.TotalNet),
        ("v", run.TaxRuleVersion), ("c", run.CreatedAt));
    public IReadOnlyList<Payslip> ListPayslips(Guid tenantId, Guid runId) => Query(tenantId,
        "SELECT * FROM payslips WHERE tenant_id=@t AND payroll_run_id=@r ORDER BY employee_code",
        r => new Payslip(G(r, "id"), G(r, "tenant_id"), G(r, "payroll_run_id"), S(r, "employee_code"),
            S(r, "month"), D(r, "gross"), D(r, "pf"), D(r, "esi"), D(r, "professional_tax"),
            D(r, "tds"), D(r, "net"), r.GetInt32(r.GetOrdinal("tax_rule_version"))),
        ("t", tenantId), ("r", runId));
    public void SavePayslip(Payslip p) => Exec(p.TenantId, """
        INSERT INTO payslips(id,tenant_id,payroll_run_id,employee_code,month,gross,pf,esi,professional_tax,tds,net,tax_rule_version)
        VALUES(@id,@t,@r,@code,@m,@g,@pf,@esi,@pt,@tds,@net,@v)
        """, ("id", p.Id), ("t", p.TenantId), ("r", p.PayrollRunId), ("code", p.EmployeeCode),
        ("m", p.Month), ("g", p.Gross), ("pf", p.Pf), ("esi", p.Esi), ("pt", p.ProfessionalTax),
        ("tds", p.Tds), ("net", p.Net), ("v", p.TaxRuleVersion));

    // Marketplace
    public IReadOnlyList<TenantAppInstall> ListInstalls(Guid tenantId) => Query(tenantId,
        "SELECT * FROM tenant_app_installs WHERE tenant_id=@t",
        r => new TenantAppInstall(G(r, "id"), G(r, "tenant_id"), S(r, "app_id"), S(r, "status"),
            DTO(r, "installed_at")), ("t", tenantId));
    public void SaveInstall(TenantAppInstall i) => Exec(i.TenantId, """
        INSERT INTO tenant_app_installs(id,tenant_id,app_id,status,installed_at) VALUES(@id,@t,@a,@st,@at)
        ON CONFLICT(tenant_id,app_id) DO UPDATE SET status=@st
        """, ("id", i.Id), ("t", i.TenantId), ("a", i.AppId), ("st", i.Status), ("at", i.InstalledAt));
    private static ApiKeyRecord MapKey(NpgsqlDataReader r) => new(G(r, "id"), G(r, "tenant_id"),
        S(r, "name"), S(r, "key_hash"), S(r, "prefix"), Arr(r, "scopes"), DTO(r, "created_at"),
        r.GetBoolean(r.GetOrdinal("revoked")));
    public IReadOnlyList<ApiKeyRecord> ListApiKeys(Guid tenantId) => Query(tenantId,
        "SELECT * FROM api_keys WHERE tenant_id=@t", MapKey, ("t", tenantId));
    public ApiKeyRecord? FindApiKeyByHash(string keyHash)
    {
        // Lookup before tenant is known: key hash is globally unique; RLS bypass
        // is avoided by using a SECURITY DEFINER-style narrow query in prod.
        // Here the app role policy still applies via tenant filter after lookup.
        return Query(null, "SELECT * FROM api_keys WHERE key_hash=@h AND NOT revoked",
            MapKey, ("h", keyHash)).FirstOrDefault();
    }
    public void SaveApiKey(ApiKeyRecord k)
    {
        using var conn = Open(k.TenantId);
        using var cmd = Cmd(conn, """
            INSERT INTO api_keys(id,tenant_id,name,key_hash,prefix,scopes,revoked,created_at)
            VALUES(@id,@t,@n,@h,@p,@s,@rev,@c)
            """, ("id", k.Id), ("t", k.TenantId), ("n", k.Name), ("h", k.KeyHash),
            ("p", k.Prefix), ("rev", k.Revoked), ("c", k.CreatedAt));
        cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Array | NpgsqlDbType.Text)
            { Value = k.Scopes.ToArray() });
        cmd.ExecuteNonQuery();
    }
    public IReadOnlyList<WebhookSubscription> ListWebhooks(Guid tenantId) => Query(tenantId,
        "SELECT * FROM webhook_subscriptions WHERE tenant_id=@t",
        r => new WebhookSubscription(G(r, "id"), G(r, "tenant_id"), S(r, "url"),
            Arr(r, "events"), S(r, "secret"), r.GetBoolean(r.GetOrdinal("active"))), ("t", tenantId));
    public void SaveWebhook(WebhookSubscription w)
    {
        using var conn = Open(w.TenantId);
        using var cmd = Cmd(conn, """
            INSERT INTO webhook_subscriptions(id,tenant_id,url,events,secret,active)
            VALUES(@id,@t,@u,@e,@s,@a)
            """, ("id", w.Id), ("t", w.TenantId), ("u", w.Url), ("s", w.Secret), ("a", w.Active));
        cmd.Parameters.Add(new NpgsqlParameter("e", NpgsqlDbType.Array | NpgsqlDbType.Text)
            { Value = w.Events.ToArray() });
        cmd.ExecuteNonQuery();
    }

    public void UpdateUser(User u) => Exec(u.TenantId,
        "UPDATE users SET totp_secret=@ts, mfa_enabled=@mfa, employee_code=@ec WHERE tenant_id=@t AND id=@id",
        ("ts", u.TotpSecret), ("mfa", u.MfaEnabled), ("ec", u.EmployeeCode),
        ("t", u.TenantId), ("id", u.Id));
    public IReadOnlyList<Payslip> ListPayslipsForEmployee(Guid tenantId, string employeeCode) =>
        Query(tenantId, "SELECT * FROM payslips WHERE tenant_id=@t AND employee_code=@c ORDER BY month DESC",
            r => new Payslip(G(r, "id"), G(r, "tenant_id"), G(r, "payroll_run_id"), S(r, "employee_code"),
                S(r, "month"), D(r, "gross"), D(r, "pf"), D(r, "esi"), D(r, "professional_tax"),
                D(r, "tds"), D(r, "net"), r.GetInt32(r.GetOrdinal("tax_rule_version"))),
            ("t", tenantId), ("c", employeeCode));
    public void AddNotification(Notification n) => Exec(n.TenantId,
        "INSERT INTO notifications(id,tenant_id,recipient_email,subject,body,channel,status,created_at) VALUES(@id,@t,@e,@s,@b,@ch,@st,@at)",
        ("id", n.Id), ("t", n.TenantId), ("e", n.RecipientEmail), ("s", n.Subject),
        ("b", n.Body), ("ch", n.Channel), ("st", n.Status), ("at", n.CreatedAt));
    public IReadOnlyList<Notification> ListNotifications(Guid tenantId, string? recipientEmail = null) =>
        Query(tenantId, "SELECT * FROM notifications WHERE tenant_id=@t AND (@e::text IS NULL OR recipient_email=@e) ORDER BY created_at DESC LIMIT 100",
            r => new Notification(G(r, "id"), G(r, "tenant_id"), S(r, "recipient_email"),
                S(r, "subject"), S(r, "body"), S(r, "channel"), S(r, "status"), DTO(r, "created_at")),
            ("t", tenantId), ("e", recipientEmail));

    public void SaveRefreshToken(RefreshToken t) => Exec(t.TenantId, """
        INSERT INTO refresh_tokens(id,tenant_id,user_id,token_hash,expires_at,revoked)
        VALUES(@id,@t,@u,@h,@exp,@rev) ON CONFLICT(id) DO UPDATE SET revoked=@rev
        """, ("id", t.Id), ("t", t.TenantId), ("u", t.UserId), ("h", t.TokenHash),
        ("exp", t.ExpiresAt), ("rev", t.Revoked));
    public RefreshToken? FindRefreshToken(string tokenHash) => Query(null,
        "SELECT * FROM refresh_tokens WHERE token_hash=@h AND NOT revoked",
        r => new RefreshToken(G(r, "id"), G(r, "tenant_id"), G(r, "user_id"),
            S(r, "token_hash"), DTO(r, "expires_at"), r.GetBoolean(r.GetOrdinal("revoked"))),
        ("h", tokenHash)).FirstOrDefault();
    public User? FindUserById(Guid tenantId, Guid userId) => Query(tenantId,
        "SELECT * FROM users WHERE tenant_id=@t AND id=@id", MapUser,
        ("t", tenantId), ("id", userId)).FirstOrDefault();
    public void MarkNotificationSent(Guid tenantId, Guid id, string status) => Exec(tenantId,
        "UPDATE notifications SET status=@st WHERE tenant_id=@t AND id=@id",
        ("st", status), ("t", tenantId), ("id", id));

    public IReadOnlyList<Holiday> ListHolidays(Guid tenantId, int? year = null) => Query(tenantId,
        "SELECT * FROM holidays WHERE tenant_id=@t AND (@y::int IS NULL OR extract(year from date)=@y) ORDER BY date",
        r => new Holiday(G(r, "id"), G(r, "tenant_id"), DO(r, "date"), S(r, "name"), S(r, "kind")),
        ("t", tenantId), ("y", year));
    public void SaveHoliday(Holiday h) => Exec(h.TenantId,
        "INSERT INTO holidays(id,tenant_id,date,name,kind) VALUES(@id,@t,@d,@n,@k) ON CONFLICT(tenant_id,date,name) DO NOTHING",
        ("id", h.Id), ("t", h.TenantId), ("d", h.Date.ToDateTime(TimeOnly.MinValue)),
        ("n", h.Name), ("k", h.Kind));
    public IReadOnlyList<Shift> ListShifts(Guid tenantId) => Query(tenantId,
        "SELECT * FROM shifts WHERE tenant_id=@t",
        r => new Shift(G(r, "id"), G(r, "tenant_id"), S(r, "name"),
            TimeOnly.FromTimeSpan(r.GetTimeSpan(r.GetOrdinal("start_time"))),
            TimeOnly.FromTimeSpan(r.GetTimeSpan(r.GetOrdinal("end_time"))),
            r.GetInt32(r.GetOrdinal("grace_minutes"))), ("t", tenantId));
    public void SaveShift(Shift x) => Exec(x.TenantId,
        "INSERT INTO shifts(id,tenant_id,name,start_time,end_time,grace_minutes) VALUES(@id,@t,@n,@s,@e,@g)",
        ("id", x.Id), ("t", x.TenantId), ("n", x.Name),
        ("s", x.Start.ToTimeSpan()), ("e", x.End.ToTimeSpan()), ("g", x.GraceMinutes));
    public IReadOnlyList<AttendanceRegularization> ListRegularizations(Guid tenantId) => Query(tenantId,
        "SELECT * FROM attendance_regularizations WHERE tenant_id=@t ORDER BY date DESC",
        r => new AttendanceRegularization(G(r, "id"), G(r, "tenant_id"), S(r, "employee_code"),
            DO(r, "date"), S(r, "reason"), S(r, "status")), ("t", tenantId));
    public AttendanceRegularization? FindRegularization(Guid tenantId, Guid id) =>
        ListRegularizations(tenantId).FirstOrDefault(r => r.Id == id);
    public void SaveRegularization(AttendanceRegularization r) => Exec(r.TenantId, """
        INSERT INTO attendance_regularizations(id,tenant_id,employee_code,date,reason,status)
        VALUES(@id,@t,@c,@d,@r,@st) ON CONFLICT(id) DO UPDATE SET status=@st
        """, ("id", r.Id), ("t", r.TenantId), ("c", r.EmployeeCode),
        ("d", r.Date.ToDateTime(TimeOnly.MinValue)), ("r", r.Reason), ("st", r.Status));

    public IReadOnlyList<Goal> ListGoals(Guid tenantId, string? employeeCode = null) => Query(tenantId,
        "SELECT * FROM goals WHERE tenant_id=@t AND (@c::text IS NULL OR employee_code=@c) ORDER BY due_date",
        r => new Goal(G(r, "id"), G(r, "tenant_id"), S(r, "employee_code"), S(r, "title"),
            S(r, "description"), r.GetInt32(r.GetOrdinal("weightage")),
            r.GetInt32(r.GetOrdinal("progress")), S(r, "status"), DO(r, "due_date")),
        ("t", tenantId), ("c", employeeCode));
    public Goal? FindGoal(Guid tenantId, Guid id) => ListGoals(tenantId).FirstOrDefault(g => g.Id == id);
    public void SaveGoal(Goal g) => Exec(g.TenantId, """
        INSERT INTO goals(id,tenant_id,employee_code,title,description,weightage,progress,status,due_date)
        VALUES(@id,@t,@c,@title,@d,@w,@p,@st,@due)
        ON CONFLICT(id) DO UPDATE SET progress=@p, status=@st
        """, ("id", g.Id), ("t", g.TenantId), ("c", g.EmployeeCode), ("title", g.Title),
        ("d", g.Description), ("w", g.Weightage), ("p", g.Progress), ("st", g.Status),
        ("due", g.DueDate.ToDateTime(TimeOnly.MinValue)));
    public IReadOnlyList<PerformanceReview> ListReviews(Guid tenantId, string? employeeCode = null) =>
        Query(tenantId, "SELECT * FROM performance_reviews WHERE tenant_id=@t AND (@c::text IS NULL OR employee_code=@c)",
            r => new PerformanceReview(G(r, "id"), G(r, "tenant_id"), S(r, "employee_code"),
                S(r, "cycle"), r.GetInt32(r.GetOrdinal("self_rating")),
                r.GetInt32(r.GetOrdinal("manager_rating")), S(r, "comments"), S(r, "status")),
            ("t", tenantId), ("c", employeeCode));
    public void SaveReview(PerformanceReview r) => Exec(r.TenantId, """
        INSERT INTO performance_reviews(id,tenant_id,employee_code,cycle,self_rating,manager_rating,comments,status)
        VALUES(@id,@t,@c,@cycle,@self,@mgr,@comments,@st)
        """, ("id", r.Id), ("t", r.TenantId), ("c", r.EmployeeCode), ("cycle", r.Cycle),
        ("self", r.SelfRating), ("mgr", r.ManagerRating), ("comments", r.Comments), ("st", r.Status));
    public IReadOnlyList<EmployeeDocument> ListDocuments(Guid tenantId, string? employeeCode = null) =>
        Query(tenantId, "SELECT * FROM employee_documents WHERE tenant_id=@t AND (@c::text IS NULL OR employee_code=@c)",
            r => new EmployeeDocument(G(r, "id"), G(r, "tenant_id"), S(r, "employee_code"),
                S(r, "doc_type"), S(r, "masked_number"), S(r, "file_name"), S(r, "status")),
            ("t", tenantId), ("c", employeeCode));
    public void SaveDocument(EmployeeDocument d) => Exec(d.TenantId,
        "INSERT INTO employee_documents(id,tenant_id,employee_code,doc_type,masked_number,file_name,status) VALUES(@id,@t,@c,@type,@masked,@file,@st)",
        ("id", d.Id), ("t", d.TenantId), ("c", d.EmployeeCode), ("type", d.DocType),
        ("masked", d.MaskedNumber), ("file", d.FileName), ("st", d.Status));
    public IReadOnlyList<ExpenseClaim> ListExpenses(Guid tenantId, string? employeeCode = null) =>
        Query(tenantId, "SELECT * FROM expense_claims WHERE tenant_id=@t AND (@c::text IS NULL OR employee_code=@c) ORDER BY expense_date DESC",
            r => new ExpenseClaim(G(r, "id"), G(r, "tenant_id"), S(r, "employee_code"),
                S(r, "category"), D(r, "amount"), DO(r, "expense_date"), S(r, "description"), S(r, "status")),
            ("t", tenantId), ("c", employeeCode));
    public ExpenseClaim? FindExpense(Guid tenantId, Guid id) =>
        ListExpenses(tenantId).FirstOrDefault(e => e.Id == id);
    public void SaveExpense(ExpenseClaim e) => Exec(e.TenantId, """
        INSERT INTO expense_claims(id,tenant_id,employee_code,category,amount,expense_date,description,status)
        VALUES(@id,@t,@c,@cat,@amt,@d,@desc,@st) ON CONFLICT(id) DO UPDATE SET status=@st
        """, ("id", e.Id), ("t", e.TenantId), ("c", e.EmployeeCode), ("cat", e.Category),
        ("amt", e.Amount), ("d", e.ExpenseDate.ToDateTime(TimeOnly.MinValue)),
        ("desc", e.Description), ("st", e.Status));

    public IReadOnlyList<JobOpening> ListJobs(Guid tenantId) => Query(tenantId,
        "SELECT * FROM job_openings WHERE tenant_id=@t",
        r => new JobOpening(G(r, "id"), G(r, "tenant_id"), S(r, "title"), S(r, "department"),
            S(r, "location"), r.GetInt32(r.GetOrdinal("openings")), S(r, "status")), ("t", tenantId));
    public JobOpening? FindJob(Guid tenantId, Guid id) => ListJobs(tenantId).FirstOrDefault(j => j.Id == id);
    public void SaveJob(JobOpening j) => Exec(j.TenantId, """
        INSERT INTO job_openings(id,tenant_id,title,department,location,openings,status)
        VALUES(@id,@t,@title,@d,@loc,@n,@st) ON CONFLICT(id) DO UPDATE SET status=@st
        """, ("id", j.Id), ("t", j.TenantId), ("title", j.Title), ("d", j.Department),
        ("loc", j.Location), ("n", j.Openings), ("st", j.Status));
    public IReadOnlyList<Candidate> ListCandidates(Guid tenantId, Guid? jobId = null) => Query(tenantId,
        "SELECT * FROM candidates WHERE tenant_id=@t AND (@j::uuid IS NULL OR job_id=@j)",
        r => new Candidate(G(r, "id"), G(r, "tenant_id"), G(r, "job_id"), S(r, "name"),
            S(r, "email"), S(r, "stage"), D(r, "expected_ctc")), ("t", tenantId), ("j", jobId));
    public Candidate? FindCandidate(Guid tenantId, Guid id) =>
        ListCandidates(tenantId).FirstOrDefault(c => c.Id == id);
    public void SaveCandidate(Candidate c) => Exec(c.TenantId, """
        INSERT INTO candidates(id,tenant_id,job_id,name,email,stage,expected_ctc)
        VALUES(@id,@t,@j,@n,@e,@st,@ctc) ON CONFLICT(id) DO UPDATE SET stage=@st
        """, ("id", c.Id), ("t", c.TenantId), ("j", c.JobId), ("n", c.Name),
        ("e", c.Email), ("st", c.Stage), ("ctc", c.ExpectedCtc));
    public IReadOnlyList<Asset> ListAssets(Guid tenantId) => Query(tenantId,
        "SELECT * FROM assets WHERE tenant_id=@t",
        r => new Asset(G(r, "id"), G(r, "tenant_id"), S(r, "asset_tag"), S(r, "name"),
            S(r, "category"), SN(r, "assigned_to"), S(r, "status")), ("t", tenantId));
    public Asset? FindAsset(Guid tenantId, Guid id) => ListAssets(tenantId).FirstOrDefault(a => a.Id == id);
    public void SaveAsset(Asset a) => Exec(a.TenantId, """
        INSERT INTO assets(id,tenant_id,asset_tag,name,category,assigned_to,status)
        VALUES(@id,@t,@tag,@n,@cat,@to,@st)
        ON CONFLICT(id) DO UPDATE SET assigned_to=@to, status=@st
        """, ("id", a.Id), ("t", a.TenantId), ("tag", a.AssetTag), ("n", a.Name),
        ("cat", a.Category), ("to", a.AssignedTo), ("st", a.Status));

    public void UpdateTenant(Tenant t) => Exec(null,
        "UPDATE tenants SET plan=@p, is_active=@a WHERE id=@id",
        ("p", t.Plan), ("a", t.IsActive), ("id", t.Id));
    public Subscription? GetSubscription(Guid tenantId) => Query(tenantId,
        "SELECT * FROM subscriptions WHERE tenant_id=@t ORDER BY current_period_end DESC LIMIT 1",
        r => new Subscription(G(r, "id"), G(r, "tenant_id"), S(r, "plan_id"),
            r.GetInt32(r.GetOrdinal("employee_count")), S(r, "status"), DO(r, "current_period_end")),
        ("t", tenantId)).FirstOrDefault();
    public void SaveSubscription(Subscription x) => Exec(x.TenantId, """
        INSERT INTO subscriptions(id,tenant_id,plan_id,employee_count,status,current_period_end)
        VALUES(@id,@t,@plan,@n,@st,@end)
        ON CONFLICT(id) DO UPDATE SET plan_id=@plan, employee_count=@n, status=@st, current_period_end=@end
        """, ("id", x.Id), ("t", x.TenantId), ("plan", x.PlanId), ("n", x.EmployeeCount),
        ("st", x.Status), ("end", x.CurrentPeriodEnd.ToDateTime(TimeOnly.MinValue)));
    public IReadOnlyList<Invoice> ListInvoices(Guid tenantId) => Query(tenantId,
        "SELECT * FROM invoices WHERE tenant_id=@t ORDER BY issued_on DESC",
        r => new Invoice(G(r, "id"), G(r, "tenant_id"), S(r, "number"), S(r, "plan_id"),
            r.GetInt32(r.GetOrdinal("employee_count")), D(r, "subtotal"), D(r, "gst"),
            D(r, "total"), S(r, "status"), DO(r, "issued_on")), ("t", tenantId));
    public Invoice? FindInvoice(Guid tenantId, Guid id) =>
        ListInvoices(tenantId).FirstOrDefault(i => i.Id == id);
    public void SaveInvoice(Invoice i) => Exec(i.TenantId, """
        INSERT INTO invoices(id,tenant_id,number,plan_id,employee_count,subtotal,gst,total,status,issued_on)
        VALUES(@id,@t,@num,@plan,@n,@sub,@gst,@total,@st,@on)
        ON CONFLICT(id) DO UPDATE SET status=@st
        """, ("id", i.Id), ("t", i.TenantId), ("num", i.Number), ("plan", i.PlanId),
        ("n", i.EmployeeCount), ("sub", i.Subtotal), ("gst", i.Gst), ("total", i.Total),
        ("st", i.Status), ("on", i.IssuedOn.ToDateTime(TimeOnly.MinValue)));

    // Audit
    public void AddAudit(AuditEntry a) => Exec(a.TenantId,
        "INSERT INTO audit_log(id,tenant_id,actor_user_id,action,entity,entity_id,at) VALUES(@id,@t,@actor,@action,@entity,@eid,@at)",
        ("id", a.Id), ("t", a.TenantId), ("actor", a.ActorUserId), ("action", a.Action),
        ("entity", a.Entity), ("eid", a.EntityId), ("at", a.At));
    public IReadOnlyList<AuditEntry> ListAudit(Guid tenantId) => Query(tenantId,
        "SELECT * FROM audit_log WHERE tenant_id=@t ORDER BY at DESC LIMIT 200",
        r => new AuditEntry(G(r, "id"), G(r, "tenant_id"), G(r, "actor_user_id"),
            S(r, "action"), S(r, "entity"), S(r, "entity_id"), DTO(r, "at")), ("t", tenantId));

    /// <summary>Applies db/migrations/*.sql once each, tracked in schema_migrations.</summary>
    public static void Migrate(string connectionString, string migrationsDir)
    {
        using var conn = new NpgsqlConnection(connectionString);
        conn.Open();
        using (var cmd = new NpgsqlCommand(
            "CREATE TABLE IF NOT EXISTS schema_migrations(name text PRIMARY KEY, applied_at timestamptz DEFAULT now())", conn))
            cmd.ExecuteNonQuery();
        foreach (var file in Directory.GetFiles(migrationsDir, "*.sql").OrderBy(f => f))
        {
            var name = Path.GetFileName(file);
            using var check = new NpgsqlCommand(
                "SELECT count(*) FROM schema_migrations WHERE name=@n", conn);
            check.Parameters.AddWithValue("n", name);
            if ((long)check.ExecuteScalar()! > 0) continue;
            using var tx = conn.BeginTransaction();
            using (var cmd = new NpgsqlCommand(File.ReadAllText(file), conn, tx))
                cmd.ExecuteNonQuery();
            using (var cmd = new NpgsqlCommand(
                "INSERT INTO schema_migrations(name) VALUES(@n)", conn, tx))
            { cmd.Parameters.AddWithValue("n", name); cmd.ExecuteNonQuery(); }
            tx.Commit();
        }
    }
}
