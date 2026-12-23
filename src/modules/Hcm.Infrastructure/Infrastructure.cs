using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Infrastructure;

/// <summary>
/// In-memory store for Phase 0 / local dev / tests. Tenant isolation is
/// enforced here by filtering on tenantId in every method — the same rule
/// PostgreSQL RLS enforces in production (db/migrations/0001).
/// </summary>
public sealed class InMemoryHcmStore : IHcmStore
{
    private readonly ConcurrentDictionary<Guid, Tenant> _tenants = new();
    private readonly ConcurrentDictionary<Guid, User> _users = new();
    private readonly ConcurrentDictionary<Guid, Employee> _employees = new();
    private readonly ConcurrentBag<AuditEntry> _audit = [];
    private readonly ConcurrentDictionary<Guid, Department> _departments = new();
    private readonly ConcurrentDictionary<Guid, WorkLocation> _locations = new();
    private readonly ConcurrentDictionary<Guid, OnboardingCase> _onboarding = new();
    private readonly ConcurrentDictionary<Guid, LeaveRequest> _leave = new();
    private readonly ConcurrentDictionary<Guid, AttendanceRecord> _attendance = new();
    private readonly ConcurrentDictionary<Guid, TaxRuleSet> _taxRules = new();
    private readonly ConcurrentDictionary<Guid, SalaryAssignment> _salaries = new();
    private readonly ConcurrentDictionary<Guid, PayrollRun> _payrollRuns = new();
    private readonly ConcurrentDictionary<Guid, Payslip> _payslips = new();
    private readonly ConcurrentDictionary<Guid, TenantAppInstall> _installs = new();
    private readonly ConcurrentDictionary<Guid, ApiKeyRecord> _apiKeys = new();
    private readonly ConcurrentDictionary<Guid, WebhookSubscription> _webhooks = new();
    private readonly ConcurrentBag<Notification> _notifications = new();
    private readonly ConcurrentDictionary<Guid, RefreshToken> _refreshTokens = new();
    private readonly ConcurrentDictionary<Guid, Holiday> _holidays = new();
    private readonly ConcurrentDictionary<Guid, Shift> _shifts = new();
    private readonly ConcurrentDictionary<Guid, AttendanceRegularization> _regularizations = new();
    private readonly ConcurrentDictionary<Guid, Goal> _goals = new();
    private readonly ConcurrentDictionary<Guid, PerformanceReview> _reviews = new();
    private readonly ConcurrentDictionary<Guid, EmployeeDocument> _documents = new();
    private readonly ConcurrentDictionary<Guid, ExpenseClaim> _expenses = new();
    private readonly ConcurrentDictionary<Guid, JobOpening> _jobs = new();
    private readonly ConcurrentDictionary<Guid, Candidate> _candidates = new();
    private readonly ConcurrentDictionary<Guid, Asset> _assets = new();
    private readonly ConcurrentDictionary<Guid, Subscription> _subscriptions = new();
    private readonly ConcurrentDictionary<Guid, Invoice> _invoices = new();

    public Tenant? FindTenantBySlug(string slug) =>
        _tenants.Values.FirstOrDefault(t => t.Slug == slug);
    public Tenant? FindTenant(Guid id) => _tenants.GetValueOrDefault(id);
    public void AddTenant(Tenant tenant) => _tenants[tenant.Id] = tenant;

    public User? FindUser(Guid tenantId, string email) =>
        _users.Values.FirstOrDefault(u => u.TenantId == tenantId && u.Email == email);
    public void AddUser(User user) => _users[user.Id] = user;

    public IReadOnlyList<Employee> ListEmployees(Guid tenantId) =>
        _employees.Values.Where(e => e.TenantId == tenantId)
            .OrderBy(e => e.EmployeeCode).ToList();

    /// <summary>Cross-tenant lookup returns null (→ 404), never the other tenant's row.</summary>
    public Employee? FindEmployee(Guid tenantId, Guid employeeId) =>
        _employees.TryGetValue(employeeId, out var e) && e.TenantId == tenantId ? e : null;

    public bool EmployeeCodeExists(Guid tenantId, string code) =>
        _employees.Values.Any(e => e.TenantId == tenantId &&
            string.Equals(e.EmployeeCode, code, StringComparison.OrdinalIgnoreCase));

    public void AddEmployee(Employee employee) => _employees[employee.Id] = employee;
    public Employee? FindEmployeeByCode(Guid tenantId, string code) =>
        _employees.Values.FirstOrDefault(e => e.TenantId == tenantId &&
            e.EmployeeCode.Equals(code, StringComparison.OrdinalIgnoreCase));
    public bool EmployeeEmailExists(Guid tenantId, string email) =>
        _employees.Values.Any(e => e.TenantId == tenantId &&
            e.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
    public void UpdateEmployee(Employee employee)
    {
        // Tenant guard: an update can never move a row to another tenant.
        if (_employees.TryGetValue(employee.Id, out var existing) && existing.TenantId == employee.TenantId)
            _employees[employee.Id] = employee;
    }
    public IReadOnlyList<Department> ListDepartments(Guid tenantId) =>
        _departments.Values.Where(d => d.TenantId == tenantId).OrderBy(d => d.Name).ToList();
    public Department EnsureDepartment(Guid tenantId, string name)
    {
        var existing = _departments.Values.FirstOrDefault(d => d.TenantId == tenantId &&
            d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var dept = new Department(Guid.NewGuid(), tenantId, name.Trim());
        _departments[dept.Id] = dept; return dept;
    }
    public IReadOnlyList<WorkLocation> ListLocations(Guid tenantId) =>
        _locations.Values.Where(l => l.TenantId == tenantId).OrderBy(l => l.Name).ToList();
    public WorkLocation EnsureLocation(Guid tenantId, string name, string city = "", string state = "")
    {
        var existing = _locations.Values.FirstOrDefault(l => l.TenantId == tenantId &&
            l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var loc = new WorkLocation(Guid.NewGuid(), tenantId, name.Trim(), city, state);
        _locations[loc.Id] = loc; return loc;
    }
    public IReadOnlyList<OnboardingCase> ListOnboarding(Guid tenantId) =>
        _onboarding.Values.Where(o => o.TenantId == tenantId).OrderBy(o => o.JoiningDate).ToList();
    public OnboardingCase? FindOnboarding(Guid tenantId, Guid id) =>
        _onboarding.TryGetValue(id, out var o) && o.TenantId == tenantId ? o : null;
    public void SaveOnboarding(OnboardingCase item) => _onboarding[item.Id] = item;
    public IReadOnlyList<LeaveRequest> ListLeave(Guid tenantId) =>
        _leave.Values.Where(l => l.TenantId == tenantId).OrderByDescending(l => l.From).ToList();
    public LeaveRequest? FindLeave(Guid tenantId, Guid id) =>
        _leave.TryGetValue(id, out var l) && l.TenantId == tenantId ? l : null;
    public void SaveLeave(LeaveRequest item) => _leave[item.Id] = item;
    public IReadOnlyList<AttendanceRecord> ListAttendance(Guid tenantId, DateOnly? date) =>
        _attendance.Values.Where(a => a.TenantId == tenantId && (date is null || a.Date == date))
            .OrderBy(a => a.EmployeeCode).ToList();
    public AttendanceRecord? FindAttendance(Guid tenantId, string employeeCode, DateOnly date) =>
        _attendance.Values.FirstOrDefault(a => a.TenantId == tenantId && a.Date == date &&
            a.EmployeeCode.Equals(employeeCode, StringComparison.OrdinalIgnoreCase));
    public void SaveAttendance(AttendanceRecord item) => _attendance[item.Id] = item;
    public TaxRuleSet GetTaxRules(Guid tenantId) =>
        _taxRules.GetOrAdd(tenantId, _ => TaxRuleSet.IndiaDefault());
    public void SaveTaxRules(Guid tenantId, TaxRuleSet rules) => _taxRules[tenantId] = rules;
    public IReadOnlyList<SalaryAssignment> ListSalaries(Guid tenantId) =>
        _salaries.Values.Where(x => x.TenantId == tenantId).OrderBy(x => x.EmployeeCode).ToList();
    public void SaveSalary(SalaryAssignment item)
    {
        var existing = _salaries.Values.FirstOrDefault(x => x.TenantId == item.TenantId
            && x.EmployeeCode.Equals(item.EmployeeCode, StringComparison.OrdinalIgnoreCase));
        _salaries[existing?.Id ?? item.Id] = existing is null ? item : item with { Id = existing.Id };
    }
    public IReadOnlyList<PayrollRun> ListPayrollRuns(Guid tenantId) =>
        _payrollRuns.Values.Where(r => r.TenantId == tenantId).OrderByDescending(r => r.Month).ToList();
    public PayrollRun? FindPayrollRun(Guid tenantId, Guid id) =>
        _payrollRuns.TryGetValue(id, out var r) && r.TenantId == tenantId ? r : null;
    public void SavePayrollRun(PayrollRun run) => _payrollRuns[run.Id] = run;
    public IReadOnlyList<Payslip> ListPayslips(Guid tenantId, Guid runId) =>
        _payslips.Values.Where(p => p.TenantId == tenantId && p.PayrollRunId == runId)
            .OrderBy(p => p.EmployeeCode).ToList();
    public void SavePayslip(Payslip slip) => _payslips[slip.Id] = slip;
    public IReadOnlyList<TenantAppInstall> ListInstalls(Guid tenantId) =>
        _installs.Values.Where(i => i.TenantId == tenantId).ToList();
    public void SaveInstall(TenantAppInstall item) => _installs[item.Id] = item;
    public IReadOnlyList<ApiKeyRecord> ListApiKeys(Guid tenantId) =>
        _apiKeys.Values.Where(k => k.TenantId == tenantId).ToList();
    public ApiKeyRecord? FindApiKeyByHash(string keyHash) =>
        _apiKeys.Values.FirstOrDefault(k => k.KeyHash == keyHash && !k.Revoked);
    public void SaveApiKey(ApiKeyRecord item) => _apiKeys[item.Id] = item;
    public IReadOnlyList<WebhookSubscription> ListWebhooks(Guid tenantId) =>
        _webhooks.Values.Where(w => w.TenantId == tenantId).ToList();
    public void SaveWebhook(WebhookSubscription item) => _webhooks[item.Id] = item;
    public void UpdateUser(User user) => _users[user.Id] = user;
    public IReadOnlyList<Payslip> ListPayslipsForEmployee(Guid tenantId, string employeeCode) =>
        _payslips.Values.Where(p => p.TenantId == tenantId && p.EmployeeCode == employeeCode)
            .OrderByDescending(p => p.Month).ToList();
    public void AddNotification(Notification item) => _notifications.Add(item);
    public IReadOnlyList<Notification> ListNotifications(Guid tenantId, string? recipientEmail = null) =>
        _notifications.Where(n => n.TenantId == tenantId &&
            (recipientEmail is null || n.RecipientEmail == recipientEmail))
            .OrderByDescending(n => n.CreatedAt).ToList();
    public void SaveRefreshToken(RefreshToken item) => _refreshTokens[item.Id] = item;
    public RefreshToken? FindRefreshToken(string tokenHash) =>
        _refreshTokens.Values.FirstOrDefault(t => t.TokenHash == tokenHash && !t.Revoked);
    public User? FindUserById(Guid tenantId, Guid userId) =>
        _users.Values.FirstOrDefault(u => u.TenantId == tenantId && u.Id == userId);
    public void MarkNotificationSent(Guid tenantId, Guid id, string status)
    {
        var items = _notifications.ToList();
        var old = items.FirstOrDefault(n => n.TenantId == tenantId && n.Id == id);
        if (old is null) return;
        // ConcurrentBag has no remove-by-id; rebuild (small outbox in dev store).
        while (_notifications.TryTake(out _)) { }
        foreach (var n in items) _notifications.Add(n.Id == id ? n with { Status = status } : n);
    }
    public IReadOnlyList<Holiday> ListHolidays(Guid tenantId, int? year = null) =>
        _holidays.Values.Where(h => h.TenantId == tenantId && (year is null || h.Date.Year == year))
            .OrderBy(h => h.Date).ToList();
    public void SaveHoliday(Holiday item) => _holidays[item.Id] = item;
    public IReadOnlyList<Shift> ListShifts(Guid tenantId) =>
        _shifts.Values.Where(x => x.TenantId == tenantId).ToList();
    public void SaveShift(Shift item) => _shifts[item.Id] = item;
    public IReadOnlyList<AttendanceRegularization> ListRegularizations(Guid tenantId) =>
        _regularizations.Values.Where(x => x.TenantId == tenantId).ToList();
    public AttendanceRegularization? FindRegularization(Guid tenantId, Guid id) =>
        _regularizations.TryGetValue(id, out var r) && r.TenantId == tenantId ? r : null;
    public void SaveRegularization(AttendanceRegularization item) => _regularizations[item.Id] = item;
    public IReadOnlyList<Goal> ListGoals(Guid tenantId, string? employeeCode = null) =>
        _goals.Values.Where(g => g.TenantId == tenantId && (employeeCode is null || g.EmployeeCode == employeeCode)).ToList();
    public Goal? FindGoal(Guid tenantId, Guid id) =>
        _goals.TryGetValue(id, out var g) && g.TenantId == tenantId ? g : null;
    public void SaveGoal(Goal item) => _goals[item.Id] = item;
    public IReadOnlyList<PerformanceReview> ListReviews(Guid tenantId, string? employeeCode = null) =>
        _reviews.Values.Where(r => r.TenantId == tenantId && (employeeCode is null || r.EmployeeCode == employeeCode)).ToList();
    public void SaveReview(PerformanceReview item) => _reviews[item.Id] = item;
    public IReadOnlyList<EmployeeDocument> ListDocuments(Guid tenantId, string? employeeCode = null) =>
        _documents.Values.Where(d => d.TenantId == tenantId && (employeeCode is null || d.EmployeeCode == employeeCode)).ToList();
    public void SaveDocument(EmployeeDocument item) => _documents[item.Id] = item;
    public IReadOnlyList<ExpenseClaim> ListExpenses(Guid tenantId, string? employeeCode = null) =>
        _expenses.Values.Where(e => e.TenantId == tenantId && (employeeCode is null || e.EmployeeCode == employeeCode)).ToList();
    public ExpenseClaim? FindExpense(Guid tenantId, Guid id) =>
        _expenses.TryGetValue(id, out var e) && e.TenantId == tenantId ? e : null;
    public void SaveExpense(ExpenseClaim item) => _expenses[item.Id] = item;
    public IReadOnlyList<JobOpening> ListJobs(Guid tenantId) =>
        _jobs.Values.Where(j => j.TenantId == tenantId).ToList();
    public JobOpening? FindJob(Guid tenantId, Guid id) =>
        _jobs.TryGetValue(id, out var j) && j.TenantId == tenantId ? j : null;
    public void SaveJob(JobOpening item) => _jobs[item.Id] = item;
    public IReadOnlyList<Candidate> ListCandidates(Guid tenantId, Guid? jobId = null) =>
        _candidates.Values.Where(c => c.TenantId == tenantId && (jobId is null || c.JobId == jobId)).ToList();
    public Candidate? FindCandidate(Guid tenantId, Guid id) =>
        _candidates.TryGetValue(id, out var c) && c.TenantId == tenantId ? c : null;
    public void SaveCandidate(Candidate item) => _candidates[item.Id] = item;
    public IReadOnlyList<Asset> ListAssets(Guid tenantId) =>
        _assets.Values.Where(a => a.TenantId == tenantId).ToList();
    public Asset? FindAsset(Guid tenantId, Guid id) =>
        _assets.TryGetValue(id, out var a) && a.TenantId == tenantId ? a : null;
    public void SaveAsset(Asset item) => _assets[item.Id] = item;
    public void UpdateTenant(Tenant tenant) => _tenants[tenant.Id] = tenant;
    public Subscription? GetSubscription(Guid tenantId) =>
        _subscriptions.Values.FirstOrDefault(x => x.TenantId == tenantId);
    public void SaveSubscription(Subscription item) => _subscriptions[item.Id] = item;
    public IReadOnlyList<Invoice> ListInvoices(Guid tenantId) =>
        _invoices.Values.Where(i => i.TenantId == tenantId).OrderByDescending(i => i.IssuedOn).ToList();
    public Invoice? FindInvoice(Guid tenantId, Guid id) =>
        _invoices.TryGetValue(id, out var i) && i.TenantId == tenantId ? i : null;
    public void SaveInvoice(Invoice item) => _invoices[item.Id] = item;
    public void AddAudit(AuditEntry entry) => _audit.Add(entry);
    public IReadOnlyList<AuditEntry> ListAudit(Guid tenantId) =>
        _audit.Where(a => a.TenantId == tenantId).OrderByDescending(a => a.At).ToList();
}

/// <summary>PBKDF2-HMAC-SHA256, 210k iterations, per-password salt.</summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const int Iterations = 210_000;
    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }
    public bool Verify(string password, string hash)
    {
        var parts = hash.Split('$');
        if (parts.Length != 4 || !int.TryParse(parts[1], out var iterations)) return false;
        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

/// <summary>
/// HS256 JWT issued/validated without external packages for Phase 0.
/// Claims carry tenant_id + roles; tenant is read ONLY from this token.
/// Phase 1: replace signing key with Key Vault secret / OIDC provider.
/// </summary>
public sealed class JwtTokenService(string signingKey) : ITokenService
{
    private readonly byte[] _key = Encoding.UTF8.GetBytes(
        signingKey.Length >= 32 ? signingKey : signingKey.PadRight(32, '0'));

    public string Issue(User user, Tenant tenant)
    {
        var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        var payload = B64(JsonSerializer.SerializeToUtf8Bytes(new
        {
            sub = user.Id.ToString(),
            tenant_id = tenant.Id.ToString(),
            tenant_slug = tenant.Slug,
            email = user.Email,
            roles = user.Roles,
            exp = DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeSeconds(),
            iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        }));
        return $"{header}.{payload}.{Sign($"{header}.{payload}")}";
    }

    public AuthenticatedUser? Validate(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) return null;
        var expected = Sign($"{parts[0]}.{parts[1]}");
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts[2]))) return null;
        try
        {
            using var doc = JsonDocument.Parse(UnB64(parts[1]));
            var root = doc.RootElement;
            if (root.GetProperty("exp").GetInt64() < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
            return new AuthenticatedUser(
                Guid.Parse(root.GetProperty("sub").GetString()!),
                Guid.Parse(root.GetProperty("tenant_id").GetString()!),
                root.GetProperty("email").GetString()!,
                root.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToList());
        }
        catch { return null; }
    }

    private string Sign(string data)
    {
        using var hmac = new HMACSHA256(_key);
        return B64(hmac.ComputeHash(Encoding.UTF8.GetBytes(data)));
    }
    private static string B64(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] UnB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

/// <summary>Deterministic demo tenants so isolation is visible immediately. Dev/demo only.</summary>
public static class DemoSeed
{
    public const string DemoPassword = "Demo@12345";

    public static void Seed(IHcmStore store, IPasswordHasher hasher)
    {
        SeedTenant(store, hasher, "TechNova Solutions", "admin@technova.example",
            [("TN-001", "Asha Raman", "asha@technova.example", "Engineering", "Senior Engineer"),
             ("TN-002", "Vikram Reddy", "vikram@technova.example", "Engineering", "Engineering Manager"),
             ("TN-003", "Meera Nair", "meera@technova.example", "People", "HR Business Partner")]);
        SeedTenant(store, hasher, "Shree Manufacturing", "admin@shree.example",
            [("SM-001", "Ramesh Patil", "ramesh@shree.example", "Production", "Plant Supervisor"),
             ("SM-002", "Sneha Kulkarni", "sneha@shree.example", "Finance", "Payroll Executive")]);
    }

    private static void SeedTenant(IHcmStore store, IPasswordHasher hasher, string company,
        string adminEmail, (string Code, string Name, string Email, string Dept, string Title)[] employees)
    {
        if (store.FindTenantBySlug(Slug.From(company)) is not null) return; // idempotent
        var tenant = new Tenant(Guid.NewGuid(), company, Slug.From(company), "Demo", DateTimeOffset.UtcNow);
        store.AddTenant(tenant);
        store.AddUser(new User(Guid.NewGuid(), tenant.Id, "Demo Admin", adminEmail,
            hasher.Hash(DemoPassword), [Roles.TenantAdmin], DateTimeOffset.UtcNow));
        foreach (var e in employees)
        {
            store.EnsureDepartment(tenant.Id, e.Dept);
            store.AddEmployee(new Employee(Guid.NewGuid(), tenant.Id, e.Code, e.Name, e.Email,
                e.Dept, e.Title, new DateOnly(2024, 4, 1),
                Location: company.Contains("TechNova") ? "Bengaluru" : "Pune",
                ManagerEmployeeCode: e.Code.EndsWith("001") ? employees[1].Code : null));
        }
        store.AddUser(new User(Guid.NewGuid(), tenant.Id, employees[0].Name, employees[0].Email,
            hasher.Hash(DemoPassword), [Roles.Employee], DateTimeOffset.UtcNow,
            EmployeeCode: employees[0].Code));
        store.EnsureLocation(tenant.Id, company.Contains("TechNova") ? "Bengaluru" : "Pune",
            company.Contains("TechNova") ? "Bengaluru" : "Pune",
            company.Contains("TechNova") ? "Karnataka" : "Maharashtra");
    }
}
