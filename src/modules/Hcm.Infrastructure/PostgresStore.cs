using System.Text.Json;
using Hcm.Application;
using Hcm.Domain;
using Npgsql;
using NpgsqlTypes;

namespace Hcm.Infrastructure;

/// <summary>
/// PostgreSQL store. Each statement runs in a transaction that first sets app.tenant_id, so Row-Level
/// Security enforces isolation in the database as well as the tenant_id filter in every query.
/// </summary>
public sealed class PostgresHcmStore(NpgsqlDataSource db) : IHcmStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---- Plumbing ----
    private sealed record JsonValue(string Text);
    private static JsonValue ToJson<T>(T value) => new(JsonSerializer.Serialize(value, Json));
    private static T FromJson<T>(NpgsqlDataReader r, string column) => JsonSerializer.Deserialize<T>(r.GetString(r.GetOrdinal(column)), Json)!;

    private static NpgsqlParameter Parameter(string name, object? value) => value switch
    {
        null => new NpgsqlParameter(name, DBNull.Value),
        JsonValue j => new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = j.Text },
        DateTimeOffset at => new NpgsqlParameter(name, at.ToUniversalTime()),
        IReadOnlyList<string> list => new NpgsqlParameter(name, list.ToArray()),
        _ => new NpgsqlParameter(name, value),
    };

    private static NpgsqlBatchCommand Command(string sql, IEnumerable<(string Name, object? Value)> parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var (name, value) in parameters) command.Parameters.Add(Parameter(name, value));
        return command;
    }

    // Local to the transaction, so a pooled connection never carries one tenant into the next request.
    private static NpgsqlBatchCommand SetTenant(Guid tenantId) =>
        Command("SELECT set_config('app.tenant_id', @tenant, true)", [("tenant", tenantId.ToString())]);

    /// <summary>Runs the statements in one transaction and one round trip.</summary>
    private async Task Run(Guid? tenantId, params IEnumerable<NpgsqlBatchCommand> commands)
    {
        await using var batch = db.CreateBatch();
        if (tenantId is { } id) batch.BatchCommands.Add(SetTenant(id));
        foreach (var c in commands) batch.BatchCommands.Add(c);
        try { await batch.ExecuteNonQueryAsync(); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { throw Duplicate(e); }
    }

    private static DuplicateException Duplicate(PostgresException e) => new(e.ConstraintName switch
    {
        "employees_tenant_id_employee_code_key" => "This employee code is already used.",
        "ux_employees_tenant_email" => "Someone already uses this email address.",
        "users_tenant_id_email_key" => "Someone in this workspace already signs in with this email address.",
        "tenants_slug_key" => "A workspace with this company name already exists.",
        "assets_tenant_id_asset_tag_key" => "This asset tag is already used.",
        _ => "This was already saved. Refresh to see the latest.",
    }, e);

    private async Task<List<T>> Query<T>(Guid? tenantId, string sql, Func<NpgsqlDataReader, T> map, params (string, object?)[] parameters)
    {
        await using var batch = db.CreateBatch();
        if (tenantId is { } id) batch.BatchCommands.Add(SetTenant(id));
        batch.BatchCommands.Add(Command(sql, parameters));
        await using var reader = await batch.ExecuteReaderAsync();
        if (tenantId is not null) await reader.NextResultAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync()) rows.Add(map(reader));
        return rows;
    }

    /// <summary>Rows of a tenant-owned table. Table, filter and order are always constants in this file.</summary>
    private async Task<IReadOnlyList<T>> Select<T>(Guid tenantId, string table, Func<NpgsqlDataReader, T> map,
        string where = "", string order = "", params (string, object?)[] parameters) =>
        await Query(tenantId, $"SELECT * FROM {table} WHERE tenant_id=@t{(where == "" ? "" : $" AND {where}")}{(order == "" ? "" : $" ORDER BY {order}")}",
            map, [("t", tenantId), .. parameters]);

    private async Task<T?> One<T>(Guid tenantId, string table, Func<NpgsqlDataReader, T> map, Guid id) where T : class =>
        (await Select(tenantId, table, map, "id=@id", "", ("id", id))).FirstOrDefault();

    private static string ByCode(string? code) => code is null ? "" : "lower(employee_code)=lower(@code)";
    private static (string, object?)[] Code(string? code) => code is null ? [] : [("code", code)];

    /// <summary>Insert, or update the row with the same key. The WHERE stops an update from taking over another tenant's row.</summary>
    private static NpgsqlBatchCommand Upsert(string table, (string Column, object? Value)[] values, string key = "id")
    {
        var columns = values.Select(v => v.Column).ToList();
        var keys = key.Split(',');
        var updates = columns.Where(c => c != "id" && c != "tenant_id" && !keys.Contains(c)).Select(c => $"{c}=EXCLUDED.{c}");
        return Command($"INSERT INTO {table}({string.Join(",", columns)}) VALUES({string.Join(",", columns.Select(c => "@" + c))}) " +
            $"ON CONFLICT ({key}) DO UPDATE SET {string.Join(",", updates)} WHERE {table}.tenant_id=EXCLUDED.tenant_id", values);
    }
    private static NpgsqlBatchCommand Insert(string table, params (string Column, object? Value)[] values) =>
        Command($"INSERT INTO {table}({string.Join(",", values.Select(v => v.Column))}) VALUES({string.Join(",", values.Select(v => "@" + v.Column))})", values);
    private Task Save(Guid tenantId, string table, (string, object?)[] values, string key = "id") => Run(tenantId, Upsert(table, values, key));

    private static T Get<T>(NpgsqlDataReader r, string column) => r.GetFieldValue<T>(r.GetOrdinal(column));
    private static T? Null<T>(NpgsqlDataReader r, string column) where T : struct =>
        r.IsDBNull(r.GetOrdinal(column)) ? null : r.GetFieldValue<T>(r.GetOrdinal(column));
    private static string? NullText(NpgsqlDataReader r, string column) => r.IsDBNull(r.GetOrdinal(column)) ? null : r.GetString(r.GetOrdinal(column));
    private static string Text(NpgsqlDataReader r, string column) => r.GetString(r.GetOrdinal(column));
    private static Guid Id(NpgsqlDataReader r) => Get<Guid>(r, "id");
    private static Guid Owner(NpgsqlDataReader r) => Get<Guid>(r, "tenant_id");

    // ---- Tenants. The tenants table is not tenant-owned, so it has no RLS policy. ----
    public Task Ping() => Query(null, "SELECT 1", r => r.GetInt32(0));
    private static Tenant MapTenant(NpgsqlDataReader r) => new(Id(r), Text(r, "name"), Text(r, "slug"), Text(r, "plan"),
        Get<DateTimeOffset>(r, "created_at"), Get<bool>(r, "is_active"));
    public async Task<Tenant?> FindTenantBySlug(string slug) =>
        (await Query(null, "SELECT * FROM tenants WHERE slug=@s", MapTenant, ("s", slug))).FirstOrDefault();
    public async Task<Tenant?> FindTenant(Guid id) =>
        (await Query(null, "SELECT * FROM tenants WHERE id=@id", MapTenant, ("id", id))).FirstOrDefault();
    public async Task<IReadOnlyList<Tenant>> ListActiveTenants() =>
        await Query(null, "SELECT * FROM tenants WHERE is_active ORDER BY created_at", MapTenant);
    public Task AddTenant(Tenant t) => Run(null, Insert("tenants",
        ("id", t.Id), ("name", t.Name), ("slug", t.Slug), ("plan", t.Plan), ("is_active", t.IsActive), ("created_at", t.CreatedAt)));
    public Task UpdateTenant(Tenant t) => Run(null, Command("UPDATE tenants SET name=@n, plan=@p, is_active=@a WHERE id=@id",
        [("n", t.Name), ("p", t.Plan), ("a", t.IsActive), ("id", t.Id)]));
    public async Task<TenantSettings> GetSettings(Guid tenantId) =>
        (await Select(tenantId, "tenant_settings", r => FromJson<TenantSettings>(r, "settings"))).FirstOrDefault() ?? new TenantSettings(tenantId);
    public Task SaveSettings(TenantSettings s) => Save(s.TenantId, "tenant_settings", [("tenant_id", s.TenantId), ("settings", ToJson(s))], "tenant_id");

    // ---- Users ----
    private static User MapUser(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "full_name"), Text(r, "email"), Text(r, "password_hash"),
        Get<string[]>(r, "roles"), Get<DateTimeOffset>(r, "created_at"), NullText(r, "employee_code"), NullText(r, "totp_secret"), Get<bool>(r, "mfa_enabled"))
    {
        PendingTotpSecret = NullText(r, "pending_totp_secret"), LastTotpStep = Get<long>(r, "last_totp_step"),
        BackupCodeHashes = Get<string[]>(r, "backup_code_hashes"), Status = Text(r, "status"), LastSeenAt = Null<DateTimeOffset>(r, "last_seen_at"),
        FailedSignIns = Get<int>(r, "failed_sign_ins"), LockedUntil = Null<DateTimeOffset>(r, "locked_until"),
    };
    private static (string, object?)[] Row(User u) =>
    [
        ("id", u.Id), ("tenant_id", u.TenantId), ("full_name", u.FullName), ("email", u.Email), ("password_hash", u.PasswordHash),
        ("roles", u.Roles), ("created_at", u.CreatedAt), ("employee_code", u.EmployeeCode), ("totp_secret", u.TotpSecret), ("mfa_enabled", u.MfaEnabled),
        ("pending_totp_secret", u.PendingTotpSecret), ("last_totp_step", u.LastTotpStep), ("backup_code_hashes", u.BackupCodeHashes),
        ("status", u.Status), ("last_seen_at", u.LastSeenAt), ("failed_sign_ins", u.FailedSignIns), ("locked_until", u.LockedUntil),
    ];
    public async Task<User?> FindUser(Guid tenantId, string email) =>
        (await Select(tenantId, "users", MapUser, "email=@e", "", ("e", email))).FirstOrDefault();
    public Task<User?> FindUserById(Guid tenantId, Guid userId) => One(tenantId, "users", MapUser, userId);
    public Task<IReadOnlyList<User>> ListUsers(Guid tenantId) => Select(tenantId, "users", MapUser, "", "created_at, email");
    public Task AddUser(User u) => Run(u.TenantId, Insert("users", Row(u)));
    public Task UpdateUser(User u) => Save(u.TenantId, "users", Row(u));

    // These three rows are looked up by a hash before the tenant is known. The database function returns only
    // the tenant id; the row itself is then read under that tenant's policy.
    private async Task<T?> ByHash<T>(string kind, string hash, string table, string column, Func<NpgsqlDataReader, T> map) where T : class
    {
        var tenant = (await Query(null, "SELECT hcm_tenant_for_hash(@k,@h) AS tenant", r => Null<Guid>(r, "tenant"), ("k", kind), ("h", hash))).FirstOrDefault();
        return tenant is { } id ? (await Select(id, table, map, $"{column}=@h", "", ("h", hash))).FirstOrDefault() : null;
    }

    private static RefreshToken MapRefresh(NpgsqlDataReader r) => new(Id(r), Owner(r), Get<Guid>(r, "user_id"), Text(r, "token_hash"),
        Get<DateTimeOffset>(r, "expires_at"), Get<bool>(r, "revoked"))
        { Device = Text(r, "device"), SignedInAt = Get<DateTimeOffset>(r, "signed_in_at"), LastUsedAt = Get<DateTimeOffset>(r, "last_used_at") };
    public Task SaveRefreshToken(RefreshToken x) => Save(x.TenantId, "refresh_tokens",
        [("id", x.Id), ("tenant_id", x.TenantId), ("user_id", x.UserId), ("token_hash", x.TokenHash), ("expires_at", x.ExpiresAt), ("revoked", x.Revoked),
         ("device", x.Device), ("signed_in_at", x.SignedInAt), ("last_used_at", x.LastUsedAt)]);
    public async Task<RefreshToken?> FindRefreshToken(string tokenHash) =>
        await ByHash("refresh", tokenHash, "refresh_tokens", "token_hash", MapRefresh) is { Revoked: false } token ? token : null;
    public Task<IReadOnlyList<RefreshToken>> ListRefreshTokens(Guid tenantId, Guid userId) =>
        Select(tenantId, "refresh_tokens", MapRefresh, "user_id=@u", "last_used_at DESC", ("u", userId));
    public Task SaveAccountToken(AccountToken x) => Save(x.TenantId, "account_tokens",
        [("id", x.Id), ("tenant_id", x.TenantId), ("user_id", x.UserId), ("purpose", x.Purpose), ("token_hash", x.TokenHash), ("expires_at", x.ExpiresAt), ("used_at", x.UsedAt)]);
    public Task<AccountToken?> FindAccountToken(string tokenHash) => ByHash("account", tokenHash, "account_tokens", "token_hash",
        r => new AccountToken(Id(r), Owner(r), Get<Guid>(r, "user_id"), Text(r, "purpose"), Text(r, "token_hash"), Get<DateTimeOffset>(r, "expires_at"), Null<DateTimeOffset>(r, "used_at")));

    // ---- People ----
    private static Employee MapEmployee(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"), Text(r, "full_name"), Text(r, "email"),
        Text(r, "department"), Text(r, "designation"), Get<DateOnly>(r, "joining_date"), Text(r, "phone"), Text(r, "location"),
        NullText(r, "manager_employee_code"), Text(r, "employment_type"), Text(r, "status"), Text(r, "grade")) { ExitDate = Null<DateOnly>(r, "exit_date") };
    private static (string, object?)[] Row(Employee e) =>
    [
        ("id", e.Id), ("tenant_id", e.TenantId), ("employee_code", e.EmployeeCode), ("full_name", e.FullName), ("email", e.Email), ("department", e.Department),
        ("designation", e.Designation), ("joining_date", e.JoiningDate), ("phone", e.Phone), ("location", e.Location), ("manager_employee_code", e.ManagerEmployeeCode),
        ("employment_type", e.EmploymentType), ("status", e.Status), ("grade", e.Grade), ("exit_date", e.ExitDate),
    ];
    public Task<IReadOnlyList<Employee>> ListEmployees(Guid tenantId) => Select(tenantId, "employees", MapEmployee, "", "employee_code COLLATE \"C\"");
    public async Task<Page<Employee>> QueryEmployees(Guid tenantId, EmployeeFilter filter, int page, int pageSize)
    {
        var where = new List<string>(); var values = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            // strpos instead of LIKE, so % and _ in a search mean themselves.
            where.Add("strpos(lower(full_name || ' ' || employee_code || ' ' || email || ' ' || designation), lower(@q)) > 0");
            values.Add(("q", filter.Search.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(filter.Department)) { where.Add("lower(department)=lower(@d)"); values.Add(("d", filter.Department)); }
        if (!string.IsNullOrWhiteSpace(filter.Status)) { where.Add("lower(status)=lower(@s)"); values.Add(("s", filter.Status)); }
        return await Paged(tenantId, "employees", MapEmployee, string.Join(" AND ", where), "employee_code COLLATE \"C\"", page, pageSize, values);
    }
    private async Task<Page<T>> Paged<T>(Guid tenantId, string table, Func<NpgsqlDataReader, T> map, string where, string order,
        int page, int pageSize, List<(string, object?)> values)
    {
        var filter = where == "" ? "" : $" AND {where}";
        var total = (await Query(tenantId, $"SELECT count(*) FROM {table} WHERE tenant_id=@t{filter}", r => (int)r.GetInt64(0), [("t", tenantId), .. values]))[0];
        var rows = await Select(tenantId, table, map, where, $"{order} LIMIT @limit OFFSET @offset", [.. values, ("limit", pageSize), ("offset", (page - 1) * pageSize)]);
        return new Page<T>(rows, total);
    }
    public async Task<int> CountEmployees(Guid tenantId) =>
        (await Query(tenantId, "SELECT count(*) FROM employees WHERE tenant_id=@t AND status<>'Exited'", r => (int)r.GetInt64(0), ("t", tenantId)))[0];
    public Task<Employee?> FindEmployee(Guid tenantId, Guid employeeId) => One(tenantId, "employees", MapEmployee, employeeId);
    public async Task<Employee?> FindEmployeeByCode(Guid tenantId, string code) =>
        (await Select(tenantId, "employees", MapEmployee, ByCode(code), "", Code(code))).FirstOrDefault();
    public async Task<bool> EmployeeCodeExists(Guid tenantId, string code) => await FindEmployeeByCode(tenantId, code) is not null;
    public async Task<bool> EmployeeEmailExists(Guid tenantId, string email) =>
        (await Select(tenantId, "employees", Id, "lower(email)=lower(@e)", "", ("e", email))).Count > 0;
    public Task AddEmployee(Employee e) => Run(e.TenantId, Insert("employees", Row(e)));
    public Task AddEmployees(Guid tenantId, IReadOnlyList<Employee> employees) =>
        Run(tenantId, employees.Select(e => Insert("employees", Row(e with { TenantId = tenantId }))));
    public Task UpdateEmployee(Employee e) => Run(e.TenantId, Command("""
        UPDATE employees SET full_name=@full_name, email=@email, department=@department, designation=@designation, joining_date=@joining_date,
          phone=@phone, location=@location, manager_employee_code=@manager_employee_code, employment_type=@employment_type, status=@status,
          grade=@grade, exit_date=@exit_date
        WHERE tenant_id=@tenant_id AND id=@id
        """, Row(e).Where(v => v.Item1 != "employee_code")));
    public Task<IReadOnlyList<Department>> ListDepartments(Guid tenantId) =>
        Select(tenantId, "departments", r => new Department(Id(r), Owner(r), Text(r, "name"), Text(r, "code")), "", "name");
    public async Task<Department> EnsureDepartment(Guid tenantId, string name)
    {
        await Run(tenantId, Command("""
            INSERT INTO departments(id,tenant_id,name) SELECT @id,@t,@n
            WHERE NOT EXISTS (SELECT 1 FROM departments WHERE tenant_id=@t AND lower(name)=lower(@n)) ON CONFLICT DO NOTHING
            """, [("id", Guid.NewGuid()), ("t", tenantId), ("n", name.Trim())]));
        return (await ListDepartments(tenantId)).First(d => d.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
    }
    public Task<IReadOnlyList<WorkLocation>> ListLocations(Guid tenantId) =>
        Select(tenantId, "work_locations", r => new WorkLocation(Id(r), Owner(r), Text(r, "name"), Text(r, "city"), Text(r, "state")), "", "name");
    public async Task<WorkLocation> EnsureLocation(Guid tenantId, string name, string city = "", string state = "")
    {
        await Run(tenantId, Command("""
            INSERT INTO work_locations(id,tenant_id,name,city,state) SELECT @id,@t,@n,@c,@s
            WHERE NOT EXISTS (SELECT 1 FROM work_locations WHERE tenant_id=@t AND lower(name)=lower(@n)) ON CONFLICT DO NOTHING
            """, [("id", Guid.NewGuid()), ("t", tenantId), ("n", name.Trim()), ("c", city), ("s", state)]));
        return (await ListLocations(tenantId)).First(l => l.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
    }
    private static OnboardingCase MapOnboarding(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "candidate_name"), Text(r, "email"), Text(r, "department"),
        Text(r, "designation"), Get<DateOnly>(r, "joining_date"), Text(r, "status"), Get<string[]>(r, "checklist"), Get<string[]>(r, "completed"));
    public Task<IReadOnlyList<OnboardingCase>> ListOnboarding(Guid tenantId) => Select(tenantId, "onboarding_cases", MapOnboarding, "", "joining_date");
    public Task<OnboardingCase?> FindOnboarding(Guid tenantId, Guid id) => One(tenantId, "onboarding_cases", MapOnboarding, id);
    public Task SaveOnboarding(OnboardingCase x) => Save(x.TenantId, "onboarding_cases",
        [("id", x.Id), ("tenant_id", x.TenantId), ("candidate_name", x.CandidateName), ("email", x.Email), ("department", x.Department), ("designation", x.Designation),
         ("joining_date", x.JoiningDate), ("status", x.Status), ("checklist", x.Checklist), ("completed", x.Completed)]);
    private static EmployeeDocument MapDocument(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"), Text(r, "doc_type"), Text(r, "masked_number"),
        Text(r, "file_name"), Text(r, "status")) { NumberCipher = Text(r, "number_cipher"), ExpiresOn = Null<DateOnly>(r, "expires_on") };
    public Task<IReadOnlyList<EmployeeDocument>> ListDocuments(Guid tenantId, string? employeeCode = null) =>
        Select(tenantId, "employee_documents", MapDocument, ByCode(employeeCode), "employee_code, doc_type", Code(employeeCode));
    public Task<EmployeeDocument?> FindDocument(Guid tenantId, Guid id) => One(tenantId, "employee_documents", MapDocument, id);
    public Task SaveDocument(EmployeeDocument x) => Save(x.TenantId, "employee_documents",
        [("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode), ("doc_type", x.DocType), ("masked_number", x.MaskedNumber), ("file_name", x.FileName),
         ("status", x.Status), ("number_cipher", x.NumberCipher), ("expires_on", x.ExpiresOn)]);
    private static PayDetails MapPayDetails(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"))
    {
        BankName = Text(r, "bank_name"), Ifsc = Text(r, "ifsc"), AccountCipher = Text(r, "account_cipher"), AccountLast4 = Text(r, "account_last4"),
        AccountFingerprint = Text(r, "account_fingerprint"), PanCipher = Text(r, "pan_cipher"), PanLast4 = Text(r, "pan_last4"), UanCipher = Text(r, "uan_cipher"),
        UanLast4 = Text(r, "uan_last4"), EsiCipher = Text(r, "esi_cipher"), EsiLast4 = Text(r, "esi_last4"), UpdatedAt = Get<DateTimeOffset>(r, "updated_at"),
    };
    public async Task<PayDetails?> FindPayDetails(Guid tenantId, string employeeCode) =>
        (await Select(tenantId, "pay_details", MapPayDetails, ByCode(employeeCode), "", Code(employeeCode))).FirstOrDefault();
    public Task<IReadOnlyList<PayDetails>> ListPayDetails(Guid tenantId) => Select(tenantId, "pay_details", MapPayDetails);
    public Task SavePayDetails(PayDetails x) => Save(x.TenantId, "pay_details",
        [("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode), ("bank_name", x.BankName), ("ifsc", x.Ifsc), ("account_cipher", x.AccountCipher),
         ("account_last4", x.AccountLast4), ("account_fingerprint", x.AccountFingerprint), ("pan_cipher", x.PanCipher), ("pan_last4", x.PanLast4), ("uan_cipher", x.UanCipher),
         ("uan_last4", x.UanLast4), ("esi_cipher", x.EsiCipher), ("esi_last4", x.EsiLast4), ("updated_at", x.UpdatedAt)], "tenant_id,employee_code");

    // ---- Time ----
    private static LeaveRequest MapLeave(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"), Text(r, "leave_type"), Get<DateOnly>(r, "from_date"),
        Get<DateOnly>(r, "to_date"), Get<decimal>(r, "days"), Text(r, "reason"), Text(r, "status"))
    {
        RequestedAt = Null<DateTimeOffset>(r, "requested_at"), DecidedBy = Null<Guid>(r, "decided_by"), DecidedByName = Text(r, "decided_by_name"),
        DecidedAt = Null<DateTimeOffset>(r, "decided_at"), DecisionNote = Text(r, "decision_note"),
    };
    public Task<IReadOnlyList<LeaveRequest>> ListLeave(Guid tenantId, string? employeeCode = null) =>
        Select(tenantId, "leave_requests", MapLeave, ByCode(employeeCode), "from_date DESC", Code(employeeCode));
    public Task<LeaveRequest?> FindLeave(Guid tenantId, Guid id) => One(tenantId, "leave_requests", MapLeave, id);
    public Task SaveLeave(LeaveRequest x) => Save(x.TenantId, "leave_requests",
        [("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode), ("leave_type", x.LeaveType), ("from_date", x.From), ("to_date", x.To), ("days", x.Days),
         ("reason", x.Reason), ("status", x.Status), ("requested_at", x.RequestedAt), ("decided_by", x.DecidedBy), ("decided_by_name", x.DecidedByName),
         ("decided_at", x.DecidedAt), ("decision_note", x.DecisionNote)]);
    private static AttendanceRecord MapAttendance(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"), Get<DateOnly>(r, "date"),
        Null<DateTimeOffset>(r, "check_in"), Null<DateTimeOffset>(r, "check_out"), Text(r, "status"), Text(r, "source"));
    public Task<IReadOnlyList<AttendanceRecord>> ListAttendance(Guid tenantId, DateOnly from, DateOnly to, string? employeeCode = null) =>
        Select(tenantId, "attendance_records", MapAttendance, "date BETWEEN @from AND @to" + (employeeCode is null ? "" : $" AND {ByCode(employeeCode)}"),
            "date, employee_code", [("from", from), ("to", to), .. Code(employeeCode)]);
    public async Task<AttendanceRecord?> FindAttendance(Guid tenantId, string employeeCode, DateOnly date) =>
        (await ListAttendance(tenantId, date, date, employeeCode)).FirstOrDefault();
    public Task SaveAttendance(AttendanceRecord x) => Save(x.TenantId, "attendance_records",
        [("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode), ("date", x.Date), ("check_in", x.CheckIn), ("check_out", x.CheckOut),
         ("status", x.Status), ("source", x.Source)]);
    private static AttendanceRegularization MapRegularization(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"), Get<DateOnly>(r, "date"),
        Text(r, "reason"), Text(r, "status"))
    {
        CheckIn = Null<TimeOnly>(r, "check_in"), CheckOut = Null<TimeOnly>(r, "check_out"), RequestedAt = Null<DateTimeOffset>(r, "requested_at"),
        DecidedByName = Text(r, "decided_by_name"), DecisionNote = Text(r, "decision_note"),
    };
    public Task<IReadOnlyList<AttendanceRegularization>> ListRegularizations(Guid tenantId, string? employeeCode = null) =>
        Select(tenantId, "attendance_regularizations", MapRegularization, ByCode(employeeCode), "date DESC", Code(employeeCode));
    public Task<AttendanceRegularization?> FindRegularization(Guid tenantId, Guid id) => One(tenantId, "attendance_regularizations", MapRegularization, id);
    public Task SaveRegularization(AttendanceRegularization x) => Save(x.TenantId, "attendance_regularizations",
        [("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode), ("date", x.Date), ("reason", x.Reason), ("status", x.Status), ("check_in", x.CheckIn),
         ("check_out", x.CheckOut), ("requested_at", x.RequestedAt), ("decided_by_name", x.DecidedByName), ("decision_note", x.DecisionNote)]);
    public Task<IReadOnlyList<Holiday>> ListHolidays(Guid tenantId, int? year = null) =>
        Select(tenantId, "holidays", r => new Holiday(Id(r), Owner(r), Get<DateOnly>(r, "date"), Text(r, "name"), Text(r, "kind")),
            year is null ? "" : "extract(year FROM date)=@y", "date", year is null ? [] : [("y", year)]);
    public Task SaveHoliday(Holiday x) => Save(x.TenantId, "holidays", [("id", x.Id), ("tenant_id", x.TenantId), ("date", x.Date), ("name", x.Name), ("kind", x.Kind)]);
    public Task<IReadOnlyList<Shift>> ListShifts(Guid tenantId) => Select(tenantId, "shifts",
        r => new Shift(Id(r), Owner(r), Text(r, "name"), Get<TimeOnly>(r, "start_time"), Get<TimeOnly>(r, "end_time"), Get<int>(r, "grace_minutes")), "", "name");
    public Task SaveShift(Shift x) => Save(x.TenantId, "shifts",
        [("id", x.Id), ("tenant_id", x.TenantId), ("name", x.Name), ("start_time", x.Start), ("end_time", x.End), ("grace_minutes", x.GraceMinutes)]);

    // ---- Payroll ----
    private Task<IReadOnlyList<TaxRuleSet>> StoredRules(Guid tenantId) =>
        Select(tenantId, "tax_rule_sets", r => FromJson<TaxRuleSet>(r, "rules") with { Version = Get<int>(r, "version") }, "", "version");
    public async Task<IReadOnlyList<TaxRuleSet>> ListTaxRules(Guid tenantId) => TaxRuleSet.WithBuiltIn(await StoredRules(tenantId));
    public async Task<TaxRuleSet> GetTaxRules(Guid tenantId, DateOnly? on = null) => TaxRuleSet.InForce(await ListTaxRules(tenantId), on ?? IndiaTime.Today());
    public async Task SaveTaxRules(Guid tenantId, TaxRuleSet rules)
    {
        // Keep the built-in versions this one grew from, because payslips refer to them by number.
        var versions = (await StoredRules(tenantId)).Count > 0 ? [rules] : TaxRuleSet.IndiaVersions.Where(v => v.Version < rules.Version).Append(rules);
        await Run(tenantId, versions.Select(v => Insert("tax_rule_sets", ("id", Guid.NewGuid()), ("tenant_id", tenantId), ("version", v.Version),
            ("financial_year", v.FinancialYear), ("effective_from", v.EffectiveFrom), ("rules", ToJson(v)))));
    }

    private static SalaryAssignment MapSalary(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"), Get<decimal>(r, "monthly_basic"),
        Get<decimal>(r, "monthly_hra"), Get<decimal>(r, "monthly_allowances"), Text(r, "state"), Text(r, "regime"), Get<decimal>(r, "annual_deductions"))
    {
        EffectiveFrom = Get<DateOnly>(r, "effective_from"), Reason = Text(r, "reason"), ApprovedByName = Text(r, "approved_by_name"), CreatedAt = Get<DateTimeOffset>(r, "created_at"),
    };
    public Task<IReadOnlyList<SalaryAssignment>> ListSalaries(Guid tenantId, string? employeeCode = null) =>
        Select(tenantId, "salary_revisions", MapSalary, ByCode(employeeCode), "employee_code COLLATE \"C\", effective_from, created_at", Code(employeeCode));
    public Task AddSalary(SalaryAssignment x) => Run(x.TenantId, Insert("salary_revisions", ("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode),
        ("monthly_basic", x.MonthlyBasic), ("monthly_hra", x.MonthlyHra), ("monthly_allowances", x.MonthlyAllowances), ("state", x.State), ("regime", x.Regime),
        ("annual_deductions", x.AnnualDeductions), ("effective_from", x.EffectiveFrom), ("reason", x.Reason), ("approved_by_name", x.ApprovedByName), ("created_at", x.CreatedAt)));

    private static PayrollRun MapRun(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "month"), Text(r, "status"), Get<int>(r, "employee_count"),
        Get<decimal>(r, "total_gross"), Get<decimal>(r, "total_net"), Get<int>(r, "tax_rule_version"), Get<DateTimeOffset>(r, "created_at"))
    {
        PreparedBy = Null<Guid>(r, "prepared_by"), PreparedByName = Text(r, "prepared_by_name"), SubmittedAt = Null<DateTimeOffset>(r, "submitted_at"),
        ApprovedBy = Null<Guid>(r, "approved_by"), ApprovedByName = Text(r, "approved_by_name"), ApprovedAt = Null<DateTimeOffset>(r, "approved_at"),
        PaidAt = Null<DateTimeOffset>(r, "paid_at"), SharedAt = Null<DateTimeOffset>(r, "shared_at"), SentBackNote = Text(r, "sent_back_note"),
        Duplicate = NullText(r, "live_month") is null, Decisions = FromJson<Dictionary<string, string>>(r, "decisions"),
    };
    private static (string, object?)[] Row(PayrollRun x) =>
    [
        ("id", x.Id), ("tenant_id", x.TenantId), ("month", x.Month), ("live_month", x.Month), ("status", x.Status), ("employee_count", x.EmployeeCount),
        ("total_gross", x.TotalGross), ("total_net", x.TotalNet), ("tax_rule_version", x.TaxRuleVersion), ("created_at", x.CreatedAt), ("prepared_by", x.PreparedBy),
        ("prepared_by_name", x.PreparedByName), ("submitted_at", x.SubmittedAt), ("approved_by", x.ApprovedBy), ("approved_by_name", x.ApprovedByName),
        ("approved_at", x.ApprovedAt), ("paid_at", x.PaidAt), ("shared_at", x.SharedAt), ("sent_back_note", x.SentBackNote), ("decisions", ToJson(x.Decisions)),
    ];
    public Task<IReadOnlyList<PayrollRun>> ListPayrollRuns(Guid tenantId) => Select(tenantId, "payroll_runs", MapRun, "", "month DESC, created_at DESC");
    public Task<PayrollRun?> FindPayrollRun(Guid tenantId, Guid id) => One(tenantId, "payroll_runs", MapRun, id);
    public async Task<PayrollRun?> FindPayrollRunForMonth(Guid tenantId, string month) =>
        (await Select(tenantId, "payroll_runs", MapRun, "live_month=@m", "", ("m", month))).FirstOrDefault();

    /// <summary>
    /// Runs work that must see and change several rows together. The work returns the statements to run, or
    /// null to change nothing. The payroll run is locked first, so two people cannot move it at once.
    /// </summary>
    private async Task<bool> ChangeRun(Guid tenantId, Guid runId, Func<string?, IEnumerable<NpgsqlBatchCommand>?> work)
    {
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        string? status = null;
        await using (var read = new NpgsqlBatch(connection, transaction)
        {
            BatchCommands = { SetTenant(tenantId), Command("SELECT status FROM payroll_runs WHERE tenant_id=@t AND id=@id AND live_month IS NOT NULL FOR UPDATE", [("t", tenantId), ("id", runId)]) },
        })
        await using (var reader = await read.ExecuteReaderAsync())
        {
            await reader.NextResultAsync();
            if (await reader.ReadAsync()) status = reader.GetString(0);
        }
        if (work(status) is not { } commands) return false;
        await using var write = new NpgsqlBatch(connection, transaction);
        foreach (var c in commands) write.BatchCommands.Add(c);
        try { await write.ExecuteNonQueryAsync(); }
        // Another run for the same month was saved between our read and this write.
        catch (PostgresException e) when (e.ConstraintName == "ux_payroll_runs_live_month") { return false; }
        await transaction.CommitAsync();
        return true;
    }

    public Task<bool> SavePayrollPreview(PayrollRun run, IReadOnlyList<Payslip> payslips) => ChangeRun(run.TenantId, run.Id, status =>
        status is not null and not PayrollStatus.Preview ? null :
        [
            Upsert("payroll_runs", Row(run)),
            Command("DELETE FROM payslips WHERE tenant_id=@t AND payroll_run_id=@r", [("t", run.TenantId), ("r", run.Id)]),
            .. payslips.Select(p => Insert("payslips", ("id", p.Id), ("tenant_id", p.TenantId), ("payroll_run_id", p.PayrollRunId), ("employee_code", p.EmployeeCode),
                ("month", p.Month), ("gross", p.Gross), ("pf", p.Pf), ("esi", p.Esi), ("professional_tax", p.ProfessionalTax), ("tds", p.Tds), ("net", p.Net),
                ("tax_rule_version", p.TaxRuleVersion), ("detail", ToJson(p.Detail)))),
        ]);

    public Task<bool> MovePayrollRun(PayrollRun run, string expectedStatus, PayrollSideEffects effects) => ChangeRun(run.TenantId, run.Id, status =>
        status != expectedStatus ? null :
        [
            Upsert("payroll_runs", Row(run)),
            Command("UPDATE expense_claims SET paid_month=@m, status=CASE WHEN @paid THEN 'Paid' ELSE status END WHERE tenant_id=@t AND id=ANY(@ids) AND status='Approved'",
                [("m", run.Status == PayrollStatus.Preview ? null : run.Month), ("paid", run.Status == PayrollStatus.Paid), ("t", run.TenantId), ("ids", (effects.Claims ?? []).ToArray())]),
            .. (effects.Notifications ?? []).Select(Insert),
            Insert(effects.Audit),
        ]);

    public Task<bool> DeletePayrollPreview(Guid tenantId, Guid runId) => ChangeRun(tenantId, runId, status =>
        status != PayrollStatus.Preview ? null :
        [
            Command("DELETE FROM payslips WHERE tenant_id=@t AND payroll_run_id=@r", [("t", tenantId), ("r", runId)]),
            Command("DELETE FROM payroll_runs WHERE tenant_id=@t AND id=@r", [("t", tenantId), ("r", runId)]),
        ]);

    private static Payslip MapPayslip(NpgsqlDataReader r) => new(Id(r), Owner(r), Get<Guid>(r, "payroll_run_id"), Text(r, "employee_code"), Text(r, "month"),
        Get<decimal>(r, "gross"), Get<decimal>(r, "pf"), Get<decimal>(r, "esi"), Get<decimal>(r, "professional_tax"), Get<decimal>(r, "tds"), Get<decimal>(r, "net"),
        Get<int>(r, "tax_rule_version")) { Detail = FromJson<PayslipDetail>(r, "detail") };
    public Task<IReadOnlyList<Payslip>> ListPayslips(Guid tenantId, Guid runId) =>
        Select(tenantId, "payslips", MapPayslip, "payroll_run_id=@r", "employee_code COLLATE \"C\"", ("r", runId));
    public Task<IReadOnlyList<Payslip>> ListPayslipsForEmployee(Guid tenantId, string employeeCode) =>
        Select(tenantId, "payslips", MapPayslip, ByCode(employeeCode), "month DESC", Code(employeeCode));
    public Task<IReadOnlyList<Payslip>> ListFinalPayslips(Guid tenantId, string fromMonth, string toMonth) =>
        Select(tenantId, "payslips", MapPayslip, """
            month COLLATE "C" BETWEEN @a AND @b AND payroll_run_id IN
              (SELECT id FROM payroll_runs WHERE tenant_id=@t AND live_month IS NOT NULL AND status IN ('Approved','Paid'))
            """, "month", ("a", fromMonth), ("b", toMonth));

    private static ChangeRequest MapChange(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "kind"), Text(r, "subject"), Text(r, "title"), Text(r, "detail"),
        Text(r, "payload"), Get<Guid>(r, "requested_by"), Text(r, "requested_by_name"), Get<DateTimeOffset>(r, "requested_at"), Text(r, "status"))
    { DecidedBy = Null<Guid>(r, "decided_by"), DecidedByName = Text(r, "decided_by_name"), DecidedAt = Null<DateTimeOffset>(r, "decided_at"), Note = Text(r, "note") };
    public Task<IReadOnlyList<ChangeRequest>> ListChangeRequests(Guid tenantId, string? status = null) =>
        Select(tenantId, "change_requests", MapChange, status is null ? "" : "status=@s", "requested_at DESC", status is null ? [] : [("s", status)]);
    public Task<ChangeRequest?> FindChangeRequest(Guid tenantId, Guid id) => One(tenantId, "change_requests", MapChange, id);
    public Task AddChangeRequest(ChangeRequest x) => Run(x.TenantId, Insert("change_requests", ("id", x.Id), ("tenant_id", x.TenantId), ("kind", x.Kind),
        ("subject", x.Subject), ("title", x.Title), ("detail", x.Detail), ("payload", new JsonValue(x.Payload)), ("requested_by", x.RequestedBy),
        ("requested_by_name", x.RequestedByName), ("requested_at", x.RequestedAt), ("status", x.Status)));
    public async Task<bool> DecideChangeRequest(ChangeRequest x) => (await Query(x.TenantId, """
        UPDATE change_requests SET status=@s, decided_by=@by, decided_by_name=@name, decided_at=@at, note=@note
        WHERE tenant_id=@t AND id=@id AND status='Pending' RETURNING id
        """, r => r.GetGuid(0), ("s", x.Status), ("by", x.DecidedBy), ("name", x.DecidedByName), ("at", x.DecidedAt), ("note", x.Note), ("t", x.TenantId), ("id", x.Id))).Count == 1;
    public Task<IReadOnlyList<ComplianceFiling>> ListFilings(Guid tenantId) => Select(tenantId, "compliance_filings", r => new ComplianceFiling(Id(r), Owner(r),
        Text(r, "kind"), Text(r, "period"), Get<decimal>(r, "amount"), Text(r, "reference"), Get<DateOnly>(r, "filed_on"), Text(r, "filed_by_name")), "", "filed_on DESC");
    public Task SaveFiling(ComplianceFiling x) => Save(x.TenantId, "compliance_filings",
        [("id", x.Id), ("tenant_id", x.TenantId), ("kind", x.Kind), ("period", x.Period), ("amount", x.Amount), ("reference", x.Reference), ("filed_on", x.FiledOn),
         ("filed_by_name", x.FiledByName)], "tenant_id,kind,period");
    private static ExpenseClaim MapExpense(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"), Text(r, "category"), Get<decimal>(r, "amount"),
        Get<DateOnly>(r, "expense_date"), Text(r, "description"), Text(r, "status"))
    {
        RequestedAt = Null<DateTimeOffset>(r, "requested_at"), DecidedBy = Null<Guid>(r, "decided_by"), DecidedByName = Text(r, "decided_by_name"),
        DecidedAt = Null<DateTimeOffset>(r, "decided_at"), DecisionNote = Text(r, "decision_note"), PaidMonth = NullText(r, "paid_month"),
    };
    public Task<IReadOnlyList<ExpenseClaim>> ListExpenses(Guid tenantId, string? employeeCode = null) =>
        Select(tenantId, "expense_claims", MapExpense, ByCode(employeeCode), "expense_date DESC", Code(employeeCode));
    public Task<ExpenseClaim?> FindExpense(Guid tenantId, Guid id) => One(tenantId, "expense_claims", MapExpense, id);
    public Task SaveExpense(ExpenseClaim x) => Save(x.TenantId, "expense_claims",
        [("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode), ("category", x.Category), ("amount", x.Amount), ("expense_date", x.ExpenseDate),
         ("description", x.Description), ("status", x.Status), ("requested_at", x.RequestedAt), ("decided_by", x.DecidedBy), ("decided_by_name", x.DecidedByName),
         ("decided_at", x.DecidedAt), ("decision_note", x.DecisionNote), ("paid_month", x.PaidMonth)]);

    // ---- Talent ----
    private static Goal MapGoal(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "employee_code"), Text(r, "title"), Text(r, "description"),
        Get<int>(r, "weightage"), Get<int>(r, "progress"), Text(r, "status"), Get<DateOnly>(r, "due_date"));
    public Task<IReadOnlyList<Goal>> ListGoals(Guid tenantId, string? employeeCode = null) =>
        Select(tenantId, "goals", MapGoal, ByCode(employeeCode), "due_date", Code(employeeCode));
    public Task<Goal?> FindGoal(Guid tenantId, Guid id) => One(tenantId, "goals", MapGoal, id);
    public Task SaveGoal(Goal x) => Save(x.TenantId, "goals",
        [("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode), ("title", x.Title), ("description", x.Description), ("weightage", x.Weightage),
         ("progress", x.Progress), ("status", x.Status), ("due_date", x.DueDate)]);
    public Task<IReadOnlyList<PerformanceReview>> ListReviews(Guid tenantId, string? employeeCode = null) =>
        Select(tenantId, "performance_reviews", r => new PerformanceReview(Id(r), Owner(r), Text(r, "employee_code"), Text(r, "cycle"), Get<int>(r, "self_rating"),
            Get<int>(r, "manager_rating"), Text(r, "comments"), Text(r, "status")), ByCode(employeeCode), "cycle DESC", Code(employeeCode));
    public Task SaveReview(PerformanceReview x) => Save(x.TenantId, "performance_reviews",
        [("id", x.Id), ("tenant_id", x.TenantId), ("employee_code", x.EmployeeCode), ("cycle", x.Cycle), ("self_rating", x.SelfRating), ("manager_rating", x.ManagerRating),
         ("comments", x.Comments), ("status", x.Status)]);
    private static JobOpening MapJob(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "title"), Text(r, "department"), Text(r, "location"), Get<int>(r, "openings"), Text(r, "status"));
    public Task<IReadOnlyList<JobOpening>> ListJobs(Guid tenantId) => Select(tenantId, "job_openings", MapJob, "", "title");
    public Task<JobOpening?> FindJob(Guid tenantId, Guid id) => One(tenantId, "job_openings", MapJob, id);
    public Task SaveJob(JobOpening x) => Save(x.TenantId, "job_openings",
        [("id", x.Id), ("tenant_id", x.TenantId), ("title", x.Title), ("department", x.Department), ("location", x.Location), ("openings", x.Openings), ("status", x.Status)]);
    private static Candidate MapCandidate(NpgsqlDataReader r) => new(Id(r), Owner(r), Get<Guid>(r, "job_id"), Text(r, "name"), Text(r, "email"), Text(r, "stage"), Get<decimal>(r, "expected_ctc"));
    public Task<IReadOnlyList<Candidate>> ListCandidates(Guid tenantId, Guid? jobId = null) =>
        Select(tenantId, "candidates", MapCandidate, jobId is null ? "" : "job_id=@j", "name", jobId is null ? [] : [("j", jobId)]);
    public Task<Candidate?> FindCandidate(Guid tenantId, Guid id) => One(tenantId, "candidates", MapCandidate, id);
    public Task SaveCandidate(Candidate x) => Save(x.TenantId, "candidates",
        [("id", x.Id), ("tenant_id", x.TenantId), ("job_id", x.JobId), ("name", x.Name), ("email", x.Email), ("stage", x.Stage), ("expected_ctc", x.ExpectedCtc)]);
    private static Asset MapAsset(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "asset_tag"), Text(r, "name"), Text(r, "category"), NullText(r, "assigned_to"), Text(r, "status"));
    public Task<IReadOnlyList<Asset>> ListAssets(Guid tenantId) => Select(tenantId, "assets", MapAsset, "", "asset_tag");
    public Task<Asset?> FindAsset(Guid tenantId, Guid id) => One(tenantId, "assets", MapAsset, id);
    public Task SaveAsset(Asset x) => Save(x.TenantId, "assets",
        [("id", x.Id), ("tenant_id", x.TenantId), ("asset_tag", x.AssetTag), ("name", x.Name), ("category", x.Category), ("assigned_to", x.AssignedTo), ("status", x.Status)]);

    // ---- Platform ----
    public Task<IReadOnlyList<TenantAppInstall>> ListInstalls(Guid tenantId) => Select(tenantId, "tenant_app_installs",
        r => new TenantAppInstall(Id(r), Owner(r), Text(r, "app_id"), Text(r, "status"), Get<DateTimeOffset>(r, "installed_at")));
    public Task SaveInstall(TenantAppInstall x) => Save(x.TenantId, "tenant_app_installs",
        [("id", x.Id), ("tenant_id", x.TenantId), ("app_id", x.AppId), ("status", x.Status), ("installed_at", x.InstalledAt)], "tenant_id,app_id");
    private static ApiKeyRecord MapApiKey(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "name"), Text(r, "key_hash"), Text(r, "prefix"), Get<string[]>(r, "scopes"),
        Get<DateTimeOffset>(r, "created_at"), Get<bool>(r, "revoked")) { LastUsedAt = Null<DateTimeOffset>(r, "last_used_at") };
    public Task<IReadOnlyList<ApiKeyRecord>> ListApiKeys(Guid tenantId) => Select(tenantId, "api_keys", MapApiKey, "", "created_at DESC");
    public async Task<ApiKeyRecord?> FindApiKeyByHash(string keyHash) =>
        await ByHash("api_key", keyHash, "api_keys", "key_hash", MapApiKey) is { Revoked: false } key ? key : null;
    public Task SaveApiKey(ApiKeyRecord x) => Save(x.TenantId, "api_keys",
        [("id", x.Id), ("tenant_id", x.TenantId), ("name", x.Name), ("key_hash", x.KeyHash), ("prefix", x.Prefix), ("scopes", x.Scopes), ("created_at", x.CreatedAt),
         ("revoked", x.Revoked), ("last_used_at", x.LastUsedAt)]);
    public Task<IReadOnlyList<WebhookSubscription>> ListWebhooks(Guid tenantId) => Select(tenantId, "webhook_subscriptions",
        r => new WebhookSubscription(Id(r), Owner(r), Text(r, "url"), Get<string[]>(r, "events"), Text(r, "secret"), Get<bool>(r, "active")), "", "url");
    public Task SaveWebhook(WebhookSubscription x) => Save(x.TenantId, "webhook_subscriptions",
        [("id", x.Id), ("tenant_id", x.TenantId), ("url", x.Url), ("events", x.Events), ("secret", x.Secret), ("active", x.Active)]);
    private static Notification MapNotification(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "recipient_email"), Text(r, "subject"), Text(r, "body"),
        Text(r, "channel"), Text(r, "status"), Get<DateTimeOffset>(r, "created_at")) { ReadAt = Null<DateTimeOffset>(r, "read_at") };
    private static NpgsqlBatchCommand Insert(Notification x) => Insert("notifications", ("id", x.Id), ("tenant_id", x.TenantId), ("recipient_email", x.RecipientEmail),
        ("subject", x.Subject), ("body", x.Body), ("channel", x.Channel), ("status", x.Status), ("created_at", x.CreatedAt), ("read_at", x.ReadAt));
    public Task AddNotification(Notification x) => Run(x.TenantId, Insert(x));
    public Task<IReadOnlyList<Notification>> ListNotifications(Guid tenantId, string? recipientEmail = null, string? status = null)
    {
        var where = new List<string>(); var values = new List<(string, object?)>();
        if (recipientEmail is not null) { where.Add("lower(recipient_email)=lower(@e)"); values.Add(("e", recipientEmail)); }
        if (status is not null) { where.Add("status=@s"); values.Add(("s", status)); }
        return Select(tenantId, "notifications", MapNotification, string.Join(" AND ", where), "created_at DESC LIMIT 200", [.. values]);
    }
    public Task MarkNotificationSent(Guid tenantId, Guid id, string status) => Run(tenantId, Command(
        "UPDATE notifications SET status=@s WHERE tenant_id=@t AND id=@id", [("s", status), ("t", tenantId), ("id", id)]));
    public Task MarkNotificationsRead(Guid tenantId, string recipientEmail) => Run(tenantId, Command(
        "UPDATE notifications SET read_at=now() WHERE tenant_id=@t AND lower(recipient_email)=lower(@e) AND read_at IS NULL", [("t", tenantId), ("e", recipientEmail)]));
    public async Task<Subscription?> GetSubscription(Guid tenantId) => (await Select(tenantId, "subscriptions", r => new Subscription(Id(r), Owner(r), Text(r, "plan_id"),
        Get<int>(r, "employee_count"), Text(r, "status"), Get<DateOnly>(r, "current_period_end")), "", "current_period_end DESC")).FirstOrDefault();
    public Task SaveSubscription(Subscription x) => Save(x.TenantId, "subscriptions",
        [("id", x.Id), ("tenant_id", x.TenantId), ("plan_id", x.PlanId), ("employee_count", x.EmployeeCount), ("status", x.Status), ("current_period_end", x.CurrentPeriodEnd)]);
    private static Invoice MapInvoice(NpgsqlDataReader r) => new(Id(r), Owner(r), Text(r, "number"), Text(r, "plan_id"), Get<int>(r, "employee_count"), Get<decimal>(r, "subtotal"),
        Get<decimal>(r, "gst"), Get<decimal>(r, "total"), Text(r, "status"), Get<DateOnly>(r, "issued_on"))
    { PaymentOrderId = NullText(r, "payment_order_id"), PaymentId = NullText(r, "payment_id"), PaidAt = Null<DateTimeOffset>(r, "paid_at") };
    public Task<IReadOnlyList<Invoice>> ListInvoices(Guid tenantId) => Select(tenantId, "invoices", MapInvoice, "", "issued_on DESC, number DESC");
    public Task<Invoice?> FindInvoice(Guid tenantId, Guid id) => One(tenantId, "invoices", MapInvoice, id);
    public Task SaveInvoice(Invoice x) => Save(x.TenantId, "invoices",
        [("id", x.Id), ("tenant_id", x.TenantId), ("number", x.Number), ("plan_id", x.PlanId), ("employee_count", x.EmployeeCount), ("subtotal", x.Subtotal), ("gst", x.Gst),
         ("total", x.Total), ("status", x.Status), ("issued_on", x.IssuedOn), ("payment_order_id", x.PaymentOrderId), ("payment_id", x.PaymentId), ("paid_at", x.PaidAt)]);

    // ---- Audit ----
    private static NpgsqlBatchCommand Insert(AuditEntry x) => Insert("audit_log", ("id", x.Id), ("tenant_id", x.TenantId), ("actor_user_id", x.ActorUserId),
        ("action", x.Action), ("entity", x.Entity), ("entity_id", x.EntityId), ("at", x.At), ("title", x.Title), ("detail", x.Detail), ("actor_name", x.ActorName));
    public Task AddAudit(AuditEntry entry) => Run(entry.TenantId, Insert(entry));
    public Task<Page<AuditEntry>> QueryAudit(Guid tenantId, AuditFilter filter, int page, int pageSize)
    {
        var where = new List<string>(); var values = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            where.Add("strpos(lower(title || ' ' || detail || ' ' || actor_name || ' ' || action), lower(@q)) > 0");
            values.Add(("q", filter.Search.Trim()));
        }
        if (filter.Area == AuditAreas.Workspace)
        {
            where.Add("split_part(action,'.',1) <> ALL(@area)");
            values.Add(("area", AuditAreas.Prefixes.Values.SelectMany(p => p).ToArray()));
        }
        else if (!string.IsNullOrWhiteSpace(filter.Area))
        {
            where.Add("split_part(action,'.',1) = ANY(@area)");
            values.Add(("area", AuditAreas.Prefixes.GetValueOrDefault(filter.Area) ?? []));
        }
        if (filter.Since is { } since) { where.Add("at >= @since"); values.Add(("since", since)); }
        return Paged(tenantId, "audit_log", r => new AuditEntry(Id(r), Owner(r), Get<Guid>(r, "actor_user_id"), Text(r, "action"), Text(r, "entity"), Text(r, "entity_id"),
            Get<DateTimeOffset>(r, "at"), Text(r, "title"), Text(r, "detail"), Text(r, "actor_name")), string.Join(" AND ", where), "at DESC", page, pageSize, values);
    }
}
