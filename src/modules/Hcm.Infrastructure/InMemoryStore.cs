using System.Collections.Concurrent;
using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Infrastructure;

/// <summary>
/// In-memory store for local development and tests. Every method filters on tenantId, the same rule
/// PostgreSQL enforces with Row-Level Security. Data is lost on restart.
/// </summary>
public sealed class InMemoryHcmStore : IHcmStore
{
    /// <summary>The unique keys and their messages match the unique constraints in PostgreSQL.</summary>
    private sealed class Table<T>(Func<T, Guid> id, params (Func<T, string> Key, string Taken)[] unique) where T : class, ITenantOwned
    {
        private readonly ConcurrentDictionary<Guid, T> _rows = new();
        private readonly Lock _writing = new();
        public IEnumerable<T> Of(Guid tenantId) => _rows.Values.Where(r => r.TenantId == tenantId);
        /// <summary>Another tenant's row is not found, never returned.</summary>
        public T? Find(Guid tenantId, Guid rowId) => _rows.TryGetValue(rowId, out var r) && r.TenantId == tenantId ? r : null;
        /// <summary>For lookups that run before the tenant is known, by a hash that is unique everywhere.</summary>
        public T? Anywhere(Func<T, bool> match) => _rows.Values.FirstOrDefault(match);
        /// <summary>An update can never take over another tenant's row.</summary>
        public void Save(params IReadOnlyList<T> items)
        {
            lock (_writing)
            {
                // Everything is checked before anything is written, as in a transaction.
                foreach (var (key, taken) in unique)
                    foreach (var item in items)
                        if (Of(item.TenantId).Concat(items).Any(other => id(other) != id(item) && Same(key(other), key(item))))
                            throw new DuplicateException(taken);
                foreach (var item in items) _rows.AddOrUpdate(id(item), item, (_, old) => old.TenantId == item.TenantId ? item : old);
            }
        }
        public void Remove(Guid rowId) => _rows.TryRemove(rowId, out _);
    }

    private readonly ConcurrentDictionary<Guid, Tenant> _tenants = new();
    private readonly ConcurrentDictionary<Guid, TenantSettings> _settings = new();
    private readonly ConcurrentDictionary<(Guid Tenant, int Version), TaxRuleSet> _taxRules = new();
    private readonly Table<User> _users = new(x => x.Id, (x => x.Email, "Someone in this workspace already signs in with this email address."));
    private readonly Table<RefreshToken> _refreshTokens = new(x => x.Id);
    private readonly Table<AccountToken> _accountTokens = new(x => x.Id);
    private readonly Table<Employee> _employees = new(x => x.Id,
        (x => x.EmployeeCode, "This employee code is already used."), (x => x.Email, "Someone already uses this email address."));
    private readonly Table<Department> _departments = new(x => x.Id);
    private readonly Table<WorkLocation> _locations = new(x => x.Id);
    private readonly Table<OnboardingCase> _onboarding = new(x => x.Id);
    private readonly Table<EmployeeDocument> _documents = new(x => x.Id);
    private readonly Table<PayDetails> _payDetails = new(x => x.Id);
    private readonly Table<LeaveRequest> _leave = new(x => x.Id);
    private readonly Table<AttendanceRecord> _attendance = new(x => x.Id);
    private readonly Table<AttendanceRegularization> _regularizations = new(x => x.Id);
    private readonly Table<Holiday> _holidays = new(x => x.Id);
    private readonly Table<Shift> _shifts = new(x => x.Id);
    private readonly Table<SalaryAssignment> _salaries = new(x => x.Id);
    private readonly Table<PayrollRun> _runs = new(x => x.Id);
    private readonly Table<Payslip> _payslips = new(x => x.Id);
    private readonly Table<ChangeRequest> _changes = new(x => x.Id);
    private readonly Table<ComplianceFiling> _filings = new(x => x.Id);
    private readonly Table<ExpenseClaim> _expenses = new(x => x.Id);
    private readonly Table<Goal> _goals = new(x => x.Id);
    private readonly Table<PerformanceReview> _reviews = new(x => x.Id);
    private readonly Table<JobOpening> _jobs = new(x => x.Id);
    private readonly Table<Candidate> _candidates = new(x => x.Id);
    private readonly Table<Asset> _assets = new(x => x.Id, (x => x.AssetTag, "This asset tag is already used."));
    private readonly Table<TenantAppInstall> _installs = new(x => x.Id);
    private readonly Table<ApiKeyRecord> _apiKeys = new(x => x.Id);
    private readonly Table<WebhookSubscription> _webhooks = new(x => x.Id);
    private readonly Table<Notification> _notifications = new(x => x.Id);
    private readonly Table<Subscription> _subscriptions = new(x => x.Id);
    private readonly Table<Invoice> _invoices = new(x => x.Id);
    private readonly Table<AuditEntry> _audit = new(x => x.Id);
    // Stands in for a database transaction where several rows must change together.
    private readonly Lock _gate = new();

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static Task<IReadOnlyList<T>> List<T>(IEnumerable<T> rows) => Task.FromResult<IReadOnlyList<T>>(rows.ToList());
    private static Task Done(Action write) { write(); return Task.CompletedTask; }

    // ---- Tenants ----
    public Task Ping() => Task.CompletedTask;
    public Task<Tenant?> FindTenantBySlug(string slug) => Task.FromResult(_tenants.Values.FirstOrDefault(t => t.Slug == slug));
    public Task<Tenant?> FindTenant(Guid id) => Task.FromResult(_tenants.GetValueOrDefault(id));
    public Task<IReadOnlyList<Tenant>> ListActiveTenants() => List(_tenants.Values.Where(t => t.IsActive).OrderBy(t => t.CreatedAt));
    public Task AddTenant(Tenant tenant) => Done(() =>
    {
        lock (_gate)
        {
            if (_tenants.Values.Any(t => t.Slug == tenant.Slug)) throw new DuplicateException("A workspace with this company name already exists.");
            _tenants[tenant.Id] = tenant;
        }
    });
    public Task UpdateTenant(Tenant tenant) => Done(() => _tenants[tenant.Id] = tenant);
    public Task<TenantSettings> GetSettings(Guid tenantId) =>
        Task.FromResult(_settings.GetValueOrDefault(tenantId) ?? new TenantSettings(tenantId));
    public Task SaveSettings(TenantSettings settings) => Done(() => _settings[settings.TenantId] = settings);

    // ---- Users ----
    public Task<User?> FindUser(Guid tenantId, string email) => Task.FromResult(_users.Of(tenantId).FirstOrDefault(u => u.Email == email));
    public Task<User?> FindUserById(Guid tenantId, Guid userId) => Task.FromResult(_users.Find(tenantId, userId));
    public Task<IReadOnlyList<User>> ListUsers(Guid tenantId) => List(_users.Of(tenantId).OrderBy(u => u.CreatedAt).ThenBy(u => u.Email));
    public Task AddUser(User user) => Done(() => _users.Save(user));
    public Task UpdateUser(User user) => Done(() => _users.Save(user));
    public Task SaveRefreshToken(RefreshToken item) => Done(() => _refreshTokens.Save(item));
    public Task<RefreshToken?> FindRefreshToken(string tokenHash) =>
        Task.FromResult(_refreshTokens.Anywhere(t => t.TokenHash == tokenHash && !t.Revoked));
    public Task<IReadOnlyList<RefreshToken>> ListRefreshTokens(Guid tenantId, Guid userId) =>
        List(_refreshTokens.Of(tenantId).Where(t => t.UserId == userId).OrderByDescending(t => t.LastUsedAt));
    public Task SaveAccountToken(AccountToken item) => Done(() => _accountTokens.Save(item));
    public Task<AccountToken?> FindAccountToken(string tokenHash) =>
        Task.FromResult(_accountTokens.Anywhere(t => t.TokenHash == tokenHash));

    // ---- People ----
    public Task<IReadOnlyList<Employee>> ListEmployees(Guid tenantId) => List(_employees.Of(tenantId).OrderBy(e => e.EmployeeCode, StringComparer.Ordinal));
    public Task<Page<Employee>> QueryEmployees(Guid tenantId, EmployeeFilter filter, int page, int pageSize)
    {
        bool Contains(string value) => value.Contains(filter.Search!.Trim(), StringComparison.OrdinalIgnoreCase);
        var rows = _employees.Of(tenantId)
            .Where(e => string.IsNullOrWhiteSpace(filter.Search) || Contains(e.FullName) || Contains(e.EmployeeCode) || Contains(e.Email) || Contains(e.Designation))
            .Where(e => string.IsNullOrWhiteSpace(filter.Department) || Same(e.Department, filter.Department))
            .Where(e => string.IsNullOrWhiteSpace(filter.Status) || Same(e.Status, filter.Status))
            .OrderBy(e => e.EmployeeCode, StringComparer.Ordinal).ToList();
        return Task.FromResult(new Page<Employee>(rows.Skip((page - 1) * pageSize).Take(pageSize).ToList(), rows.Count));
    }
    public Task<int> CountEmployees(Guid tenantId) => Task.FromResult(_employees.Of(tenantId).Count(e => e.Status != EmployeeStatus.Exited));
    public Task<Employee?> FindEmployee(Guid tenantId, Guid employeeId) => Task.FromResult(_employees.Find(tenantId, employeeId));
    public Task<Employee?> FindEmployeeByCode(Guid tenantId, string code) => Task.FromResult(_employees.Of(tenantId).FirstOrDefault(e => Same(e.EmployeeCode, code)));
    public async Task<bool> EmployeeCodeExists(Guid tenantId, string code) => await FindEmployeeByCode(tenantId, code) is not null;
    public Task<bool> EmployeeEmailExists(Guid tenantId, string email) => Task.FromResult(_employees.Of(tenantId).Any(e => Same(e.Email, email)));
    public Task AddEmployee(Employee employee) => Done(() => _employees.Save(employee));
    public Task AddEmployees(Guid tenantId, IReadOnlyList<Employee> employees) =>
        Done(() => _employees.Save([.. employees.Select(e => e with { TenantId = tenantId })]));
    public Task UpdateEmployee(Employee employee) => Done(() =>
    {
        if (_employees.Find(employee.TenantId, employee.Id) is not null) _employees.Save(employee);
    });
    public Task<IReadOnlyList<Department>> ListDepartments(Guid tenantId) => List(_departments.Of(tenantId).OrderBy(d => d.Name));
    public Task<Department> EnsureDepartment(Guid tenantId, string name)
    {
        lock (_gate)
        {
            var row = _departments.Of(tenantId).FirstOrDefault(d => Same(d.Name, name.Trim())) ?? new Department(Guid.NewGuid(), tenantId, name.Trim());
            _departments.Save(row);
            return Task.FromResult(row);
        }
    }
    public Task<IReadOnlyList<WorkLocation>> ListLocations(Guid tenantId) => List(_locations.Of(tenantId).OrderBy(l => l.Name));
    public Task<WorkLocation> EnsureLocation(Guid tenantId, string name, string city = "", string state = "")
    {
        lock (_gate)
        {
            var row = _locations.Of(tenantId).FirstOrDefault(l => Same(l.Name, name.Trim())) ?? new WorkLocation(Guid.NewGuid(), tenantId, name.Trim(), city, state);
            _locations.Save(row);
            return Task.FromResult(row);
        }
    }
    public Task<IReadOnlyList<OnboardingCase>> ListOnboarding(Guid tenantId) => List(_onboarding.Of(tenantId).OrderBy(o => o.JoiningDate));
    public Task<OnboardingCase?> FindOnboarding(Guid tenantId, Guid id) => Task.FromResult(_onboarding.Find(tenantId, id));
    public Task SaveOnboarding(OnboardingCase item) => Done(() => _onboarding.Save(item));
    public Task<IReadOnlyList<EmployeeDocument>> ListDocuments(Guid tenantId, string? employeeCode = null) =>
        List(_documents.Of(tenantId).Where(d => employeeCode is null || Same(d.EmployeeCode, employeeCode)));
    public Task<EmployeeDocument?> FindDocument(Guid tenantId, Guid id) => Task.FromResult(_documents.Find(tenantId, id));
    public Task SaveDocument(EmployeeDocument item) => Done(() => _documents.Save(item));
    public Task<PayDetails?> FindPayDetails(Guid tenantId, string employeeCode) => Task.FromResult(_payDetails.Of(tenantId).FirstOrDefault(p => Same(p.EmployeeCode, employeeCode)));
    public Task<IReadOnlyList<PayDetails>> ListPayDetails(Guid tenantId) => List(_payDetails.Of(tenantId));
    public Task SavePayDetails(PayDetails item) => Done(() =>
    {
        lock (_gate)
        {
            var existing = _payDetails.Of(item.TenantId).FirstOrDefault(p => Same(p.EmployeeCode, item.EmployeeCode));
            _payDetails.Save(existing is null ? item : item with { Id = existing.Id });
        }
    });

    // ---- Time ----
    public Task<IReadOnlyList<LeaveRequest>> ListLeave(Guid tenantId, string? employeeCode = null) =>
        List(_leave.Of(tenantId).Where(l => employeeCode is null || Same(l.EmployeeCode, employeeCode)).OrderByDescending(l => l.From));
    public Task<LeaveRequest?> FindLeave(Guid tenantId, Guid id) => Task.FromResult(_leave.Find(tenantId, id));
    public Task SaveLeave(LeaveRequest item) => Done(() => _leave.Save(item));
    public Task<IReadOnlyList<AttendanceRecord>> ListAttendance(Guid tenantId, DateOnly from, DateOnly to, string? employeeCode = null) =>
        List(_attendance.Of(tenantId).Where(a => a.Date >= from && a.Date <= to && (employeeCode is null || Same(a.EmployeeCode, employeeCode)))
            .OrderBy(a => a.Date).ThenBy(a => a.EmployeeCode));
    public Task<AttendanceRecord?> FindAttendance(Guid tenantId, string employeeCode, DateOnly date) =>
        Task.FromResult(_attendance.Of(tenantId).FirstOrDefault(a => a.Date == date && Same(a.EmployeeCode, employeeCode)));
    public Task SaveAttendance(AttendanceRecord item) => Done(() => _attendance.Save(item));
    public Task<IReadOnlyList<AttendanceRegularization>> ListRegularizations(Guid tenantId, string? employeeCode = null) =>
        List(_regularizations.Of(tenantId).Where(r => employeeCode is null || Same(r.EmployeeCode, employeeCode)).OrderByDescending(r => r.Date));
    public Task<AttendanceRegularization?> FindRegularization(Guid tenantId, Guid id) => Task.FromResult(_regularizations.Find(tenantId, id));
    public Task SaveRegularization(AttendanceRegularization item) => Done(() => _regularizations.Save(item));
    public Task<IReadOnlyList<Holiday>> ListHolidays(Guid tenantId, int? year = null) =>
        List(_holidays.Of(tenantId).Where(h => year is null || h.Date.Year == year).OrderBy(h => h.Date));
    public Task SaveHoliday(Holiday item) => Done(() => _holidays.Save(item));
    public Task<IReadOnlyList<Shift>> ListShifts(Guid tenantId) => List(_shifts.Of(tenantId).OrderBy(s => s.Name));
    public Task SaveShift(Shift item) => Done(() => _shifts.Save(item));

    // ---- Payroll ----
    private List<TaxRuleSet> StoredRules(Guid tenantId) => _taxRules.Where(r => r.Key.Tenant == tenantId).Select(r => r.Value).OrderBy(r => r.Version).ToList();
    public Task<IReadOnlyList<TaxRuleSet>> ListTaxRules(Guid tenantId) => Task.FromResult(TaxRuleSet.WithBuiltIn(StoredRules(tenantId)));
    public async Task<TaxRuleSet> GetTaxRules(Guid tenantId, DateOnly? on = null) => TaxRuleSet.InForce(await ListTaxRules(tenantId), on ?? IndiaTime.Today());
    public Task SaveTaxRules(Guid tenantId, TaxRuleSet rules) => Done(() =>
    {
        lock (_gate)
        {
            if (StoredRules(tenantId).Count == 0)
                foreach (var v in TaxRuleSet.IndiaVersions.Where(v => v.Version < rules.Version)) _taxRules[(tenantId, v.Version)] = v;
            if (!_taxRules.TryAdd((tenantId, rules.Version), rules))
                throw new DuplicateException($"Version {rules.Version} of the tax rules already exists.");
        }
    });
    public Task<IReadOnlyList<SalaryAssignment>> ListSalaries(Guid tenantId, string? employeeCode = null) =>
        List(_salaries.Of(tenantId).Where(s => employeeCode is null || Same(s.EmployeeCode, employeeCode))
            .OrderBy(s => s.EmployeeCode, StringComparer.Ordinal).ThenBy(s => s.EffectiveFrom).ThenBy(s => s.CreatedAt));
    public Task AddSalary(SalaryAssignment item) => Done(() => _salaries.Save(item));
    public Task<IReadOnlyList<PayrollRun>> ListPayrollRuns(Guid tenantId) => List(_runs.Of(tenantId).OrderByDescending(r => r.Month));
    public Task<PayrollRun?> FindPayrollRun(Guid tenantId, Guid id) => Task.FromResult(_runs.Find(tenantId, id));
    public Task<PayrollRun?> FindPayrollRunForMonth(Guid tenantId, string month) => Task.FromResult(_runs.Of(tenantId).FirstOrDefault(r => r.Month == month));
    public Task<bool> SavePayrollPreview(PayrollRun run, IReadOnlyList<Payslip> payslips)
    {
        lock (_gate)
        {
            var existing = _runs.Of(run.TenantId).FirstOrDefault(r => r.Month == run.Month);
            if (existing is not null && (existing.Id != run.Id || existing.Status != PayrollStatus.Preview)) return Task.FromResult(false);
            RemoveSlips(run.TenantId, run.Id);
            _runs.Save(run);
            foreach (var p in payslips) _payslips.Save(p);
            return Task.FromResult(true);
        }
    }
    public Task<bool> MovePayrollRun(PayrollRun run, string expectedStatus, PayrollSideEffects effects)
    {
        lock (_gate)
        {
            if (_runs.Find(run.TenantId, run.Id)?.Status != expectedStatus) return Task.FromResult(false);
            _runs.Save(run);
            foreach (var id in effects.Claims ?? [])
                if (_expenses.Find(run.TenantId, id) is { Status: RequestStatus.Approved } claim)
                    _expenses.Save(claim with
                    {
                        PaidMonth = run.Status == PayrollStatus.Preview ? null : run.Month,
                        Status = run.Status == PayrollStatus.Paid ? RequestStatus.Paid : claim.Status,
                    });
            foreach (var n in effects.Notifications ?? []) _notifications.Save(n);
            _audit.Save(effects.Audit);
            return Task.FromResult(true);
        }
    }
    public Task<bool> DeletePayrollPreview(Guid tenantId, Guid runId)
    {
        lock (_gate)
        {
            if (_runs.Find(tenantId, runId)?.Status != PayrollStatus.Preview) return Task.FromResult(false);
            RemoveSlips(tenantId, runId);
            _runs.Remove(runId);
            return Task.FromResult(true);
        }
    }
    private void RemoveSlips(Guid tenantId, Guid runId)
    {
        foreach (var p in _payslips.Of(tenantId).Where(p => p.PayrollRunId == runId).ToList()) _payslips.Remove(p.Id);
    }
    public Task<IReadOnlyList<Payslip>> ListPayslips(Guid tenantId, Guid runId) =>
        List(_payslips.Of(tenantId).Where(p => p.PayrollRunId == runId).OrderBy(p => p.EmployeeCode, StringComparer.Ordinal));
    public Task<IReadOnlyList<Payslip>> ListPayslipsForEmployee(Guid tenantId, string employeeCode) =>
        List(_payslips.Of(tenantId).Where(p => Same(p.EmployeeCode, employeeCode)).OrderByDescending(p => p.Month));
    public Task<IReadOnlyList<Payslip>> ListFinalPayslips(Guid tenantId, string fromMonth, string toMonth)
    {
        var final = _runs.Of(tenantId).Where(r => PayrollStatus.IsFinal(r.Status)).Select(r => r.Id).ToHashSet();
        return List(_payslips.Of(tenantId).Where(p => final.Contains(p.PayrollRunId)
            && string.CompareOrdinal(p.Month, fromMonth) >= 0 && string.CompareOrdinal(p.Month, toMonth) <= 0).OrderBy(p => p.Month));
    }
    public Task<IReadOnlyList<ChangeRequest>> ListChangeRequests(Guid tenantId, string? status = null) =>
        List(_changes.Of(tenantId).Where(c => status is null || c.Status == status).OrderByDescending(c => c.RequestedAt));
    public Task<ChangeRequest?> FindChangeRequest(Guid tenantId, Guid id) => Task.FromResult(_changes.Find(tenantId, id));
    public Task AddChangeRequest(ChangeRequest item) => Done(() => _changes.Save(item));
    public Task<bool> DecideChangeRequest(ChangeRequest item)
    {
        lock (_gate)
        {
            if (_changes.Find(item.TenantId, item.Id)?.Status != RequestStatus.Pending) return Task.FromResult(false);
            _changes.Save(item);
            return Task.FromResult(true);
        }
    }
    public Task<IReadOnlyList<ComplianceFiling>> ListFilings(Guid tenantId) => List(_filings.Of(tenantId).OrderByDescending(f => f.FiledOn));
    public Task SaveFiling(ComplianceFiling item) => Done(() =>
    {
        lock (_gate)
        {
            var existing = _filings.Of(item.TenantId).FirstOrDefault(f => f.Kind == item.Kind && f.Period == item.Period);
            _filings.Save(existing is null ? item : item with { Id = existing.Id });
        }
    });
    public Task<IReadOnlyList<ExpenseClaim>> ListExpenses(Guid tenantId, string? employeeCode = null) =>
        List(_expenses.Of(tenantId).Where(e => employeeCode is null || Same(e.EmployeeCode, employeeCode)).OrderByDescending(e => e.ExpenseDate));
    public Task<ExpenseClaim?> FindExpense(Guid tenantId, Guid id) => Task.FromResult(_expenses.Find(tenantId, id));
    public Task SaveExpense(ExpenseClaim item) => Done(() => _expenses.Save(item));

    // ---- Talent ----
    public Task<IReadOnlyList<Goal>> ListGoals(Guid tenantId, string? employeeCode = null) =>
        List(_goals.Of(tenantId).Where(g => employeeCode is null || Same(g.EmployeeCode, employeeCode)).OrderBy(g => g.DueDate));
    public Task<Goal?> FindGoal(Guid tenantId, Guid id) => Task.FromResult(_goals.Find(tenantId, id));
    public Task SaveGoal(Goal item) => Done(() => _goals.Save(item));
    public Task<IReadOnlyList<PerformanceReview>> ListReviews(Guid tenantId, string? employeeCode = null) =>
        List(_reviews.Of(tenantId).Where(r => employeeCode is null || Same(r.EmployeeCode, employeeCode)).OrderByDescending(r => r.Cycle));
    public Task SaveReview(PerformanceReview item) => Done(() => _reviews.Save(item));
    public Task<IReadOnlyList<JobOpening>> ListJobs(Guid tenantId) => List(_jobs.Of(tenantId).OrderBy(j => j.Title));
    public Task<JobOpening?> FindJob(Guid tenantId, Guid id) => Task.FromResult(_jobs.Find(tenantId, id));
    public Task SaveJob(JobOpening item) => Done(() => _jobs.Save(item));
    public Task<IReadOnlyList<Candidate>> ListCandidates(Guid tenantId, Guid? jobId = null) =>
        List(_candidates.Of(tenantId).Where(c => jobId is null || c.JobId == jobId).OrderBy(c => c.Name));
    public Task<Candidate?> FindCandidate(Guid tenantId, Guid id) => Task.FromResult(_candidates.Find(tenantId, id));
    public Task SaveCandidate(Candidate item) => Done(() => _candidates.Save(item));
    public Task<IReadOnlyList<Asset>> ListAssets(Guid tenantId) => List(_assets.Of(tenantId).OrderBy(a => a.AssetTag));
    public Task<Asset?> FindAsset(Guid tenantId, Guid id) => Task.FromResult(_assets.Find(tenantId, id));
    public Task SaveAsset(Asset item) => Done(() => _assets.Save(item));

    // ---- Platform ----
    public Task<IReadOnlyList<TenantAppInstall>> ListInstalls(Guid tenantId) => List(_installs.Of(tenantId));
    public Task SaveInstall(TenantAppInstall item) => Done(() => _installs.Save(item));
    public Task<IReadOnlyList<ApiKeyRecord>> ListApiKeys(Guid tenantId) => List(_apiKeys.Of(tenantId).OrderByDescending(k => k.CreatedAt));
    public Task<ApiKeyRecord?> FindApiKeyByHash(string keyHash) => Task.FromResult(_apiKeys.Anywhere(k => k.KeyHash == keyHash && !k.Revoked));
    public Task SaveApiKey(ApiKeyRecord item) => Done(() => _apiKeys.Save(item));
    public Task<IReadOnlyList<WebhookSubscription>> ListWebhooks(Guid tenantId) => List(_webhooks.Of(tenantId));
    public Task SaveWebhook(WebhookSubscription item) => Done(() => _webhooks.Save(item));
    public Task AddNotification(Notification item) => Done(() => _notifications.Save(item));
    public Task<IReadOnlyList<Notification>> ListNotifications(Guid tenantId, string? recipientEmail = null, string? status = null) =>
        List(_notifications.Of(tenantId).Where(n => (recipientEmail is null || Same(n.RecipientEmail, recipientEmail)) && (status is null || n.Status == status))
            .OrderByDescending(n => n.CreatedAt));
    public Task MarkNotificationSent(Guid tenantId, Guid id, string status) => Done(() =>
    {
        if (_notifications.Find(tenantId, id) is { } n) _notifications.Save(n with { Status = status });
    });
    public Task MarkNotificationsRead(Guid tenantId, string recipientEmail) => Done(() =>
    {
        foreach (var n in _notifications.Of(tenantId).Where(n => n.ReadAt is null && Same(n.RecipientEmail, recipientEmail)).ToList())
            _notifications.Save(n with { ReadAt = DateTimeOffset.UtcNow });
    });
    public Task<Subscription?> GetSubscription(Guid tenantId) => Task.FromResult(_subscriptions.Of(tenantId).FirstOrDefault());
    public Task SaveSubscription(Subscription item) => Done(() => _subscriptions.Save(item));
    public Task<IReadOnlyList<Invoice>> ListInvoices(Guid tenantId) => List(_invoices.Of(tenantId).OrderByDescending(i => i.IssuedOn).ThenByDescending(i => i.Number));
    public Task<Invoice?> FindInvoice(Guid tenantId, Guid id) => Task.FromResult(_invoices.Find(tenantId, id));
    public Task SaveInvoice(Invoice item) => Done(() => _invoices.Save(item));

    // ---- Audit ----
    public Task AddAudit(AuditEntry entry) => Done(() => _audit.Save(entry));
    public Task<Page<AuditEntry>> QueryAudit(Guid tenantId, AuditFilter filter, int page, int pageSize)
    {
        bool Contains(string value) => value.Contains(filter.Search!.Trim(), StringComparison.OrdinalIgnoreCase);
        var rows = _audit.Of(tenantId)
            .Where(a => string.IsNullOrWhiteSpace(filter.Search) || Contains(a.Title) || Contains(a.Detail) || Contains(a.ActorName) || Contains(a.Action))
            .Where(a => string.IsNullOrWhiteSpace(filter.Area) || a.Area == filter.Area)
            .Where(a => filter.Since is null || a.At >= filter.Since)
            .OrderByDescending(a => a.At).ToList();
        return Task.FromResult(new Page<AuditEntry>(rows.Skip((page - 1) * pageSize).Take(pageSize).ToList(), rows.Count));
    }
}
