using Hcm.Domain;

namespace Hcm.Application;

/// <summary>
/// Store abstraction. Phase 0 ships an in-memory implementation so the
/// scaffold runs anywhere; Phase 1 swaps in PostgreSQL + RLS behind this
/// same interface (see db/migrations). Every method is tenant-scoped:
/// callers must pass tenantId from the authenticated token, never the client.
/// </summary>
public interface IHcmStore
{
    Tenant? FindTenantBySlug(string slug);
    Tenant? FindTenant(Guid id);
    void AddTenant(Tenant tenant);
    User? FindUser(Guid tenantId, string email);
    void AddUser(User user);
    IReadOnlyList<Employee> ListEmployees(Guid tenantId);
    Employee? FindEmployee(Guid tenantId, Guid employeeId);
    bool EmployeeCodeExists(Guid tenantId, string code);
    void AddEmployee(Employee employee);
    Employee? FindEmployeeByCode(Guid tenantId, string code);
    bool EmployeeEmailExists(Guid tenantId, string email);
    void UpdateEmployee(Employee employee);
    IReadOnlyList<Department> ListDepartments(Guid tenantId);
    Department EnsureDepartment(Guid tenantId, string name);
    IReadOnlyList<WorkLocation> ListLocations(Guid tenantId);
    WorkLocation EnsureLocation(Guid tenantId, string name, string city = "", string state = "");
    IReadOnlyList<OnboardingCase> ListOnboarding(Guid tenantId);
    OnboardingCase? FindOnboarding(Guid tenantId, Guid id);
    void SaveOnboarding(OnboardingCase item);
    IReadOnlyList<LeaveRequest> ListLeave(Guid tenantId);
    LeaveRequest? FindLeave(Guid tenantId, Guid id);
    void SaveLeave(LeaveRequest item);
    IReadOnlyList<AttendanceRecord> ListAttendance(Guid tenantId, DateOnly? date);
    AttendanceRecord? FindAttendance(Guid tenantId, string employeeCode, DateOnly date);
    void SaveAttendance(AttendanceRecord item);
    TaxRuleSet GetTaxRules(Guid tenantId);
    void SaveTaxRules(Guid tenantId, TaxRuleSet rules);
    IReadOnlyList<SalaryAssignment> ListSalaries(Guid tenantId);
    void SaveSalary(SalaryAssignment item);
    IReadOnlyList<PayrollRun> ListPayrollRuns(Guid tenantId);
    PayrollRun? FindPayrollRun(Guid tenantId, Guid id);
    void SavePayrollRun(PayrollRun run);
    IReadOnlyList<Payslip> ListPayslips(Guid tenantId, Guid runId);
    void SavePayslip(Payslip slip);
    IReadOnlyList<TenantAppInstall> ListInstalls(Guid tenantId);
    void SaveInstall(TenantAppInstall item);
    IReadOnlyList<ApiKeyRecord> ListApiKeys(Guid tenantId);
    ApiKeyRecord? FindApiKeyByHash(string keyHash);
    void SaveApiKey(ApiKeyRecord item);
    IReadOnlyList<WebhookSubscription> ListWebhooks(Guid tenantId);
    void SaveWebhook(WebhookSubscription item);
    void UpdateUser(User user);
    IReadOnlyList<Payslip> ListPayslipsForEmployee(Guid tenantId, string employeeCode);
    void AddNotification(Notification item);
    IReadOnlyList<Notification> ListNotifications(Guid tenantId, string? recipientEmail = null);
    void SaveRefreshToken(RefreshToken item);
    RefreshToken? FindRefreshToken(string tokenHash);
    User? FindUserById(Guid tenantId, Guid userId);
    void MarkNotificationSent(Guid tenantId, Guid id, string status);
    IReadOnlyList<Holiday> ListHolidays(Guid tenantId, int? year = null);
    void SaveHoliday(Holiday item);
    IReadOnlyList<Shift> ListShifts(Guid tenantId);
    void SaveShift(Shift item);
    IReadOnlyList<AttendanceRegularization> ListRegularizations(Guid tenantId);
    AttendanceRegularization? FindRegularization(Guid tenantId, Guid id);
    void SaveRegularization(AttendanceRegularization item);
    IReadOnlyList<Goal> ListGoals(Guid tenantId, string? employeeCode = null);
    Goal? FindGoal(Guid tenantId, Guid id);
    void SaveGoal(Goal item);
    IReadOnlyList<PerformanceReview> ListReviews(Guid tenantId, string? employeeCode = null);
    void SaveReview(PerformanceReview item);
    IReadOnlyList<EmployeeDocument> ListDocuments(Guid tenantId, string? employeeCode = null);
    void SaveDocument(EmployeeDocument item);
    IReadOnlyList<ExpenseClaim> ListExpenses(Guid tenantId, string? employeeCode = null);
    ExpenseClaim? FindExpense(Guid tenantId, Guid id);
    void SaveExpense(ExpenseClaim item);
    IReadOnlyList<JobOpening> ListJobs(Guid tenantId);
    JobOpening? FindJob(Guid tenantId, Guid id);
    void SaveJob(JobOpening item);
    IReadOnlyList<Candidate> ListCandidates(Guid tenantId, Guid? jobId = null);
    Candidate? FindCandidate(Guid tenantId, Guid id);
    void SaveCandidate(Candidate item);
    IReadOnlyList<Asset> ListAssets(Guid tenantId);
    Asset? FindAsset(Guid tenantId, Guid id);
    void SaveAsset(Asset item);
    void UpdateTenant(Tenant tenant);
    Subscription? GetSubscription(Guid tenantId);
    void SaveSubscription(Subscription item);
    IReadOnlyList<Invoice> ListInvoices(Guid tenantId);
    Invoice? FindInvoice(Guid tenantId, Guid id);
    void SaveInvoice(Invoice item);
    void AddAudit(AuditEntry entry);
    IReadOnlyList<AuditEntry> ListAudit(Guid tenantId);
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

public sealed record AuthenticatedUser(Guid UserId, Guid TenantId, string Email, IReadOnlyList<string> Roles);

public interface ITokenService
{
    string Issue(User user, Tenant tenant);
    AuthenticatedUser? Validate(string token);
}

public sealed class TenantOnboardingService(IHcmStore store, IPasswordHasher hasher)
{
    public (Tenant Tenant, User Admin) Signup(string companyName, string adminName, string email, string password)
    {
        var slug = Slug.From(companyName);
        if (store.FindTenantBySlug(slug) is not null)
            throw new InvalidOperationException("A workspace with this company name already exists. Try signing in.");

        var tenant = new Tenant(Guid.NewGuid(), companyName.Trim(), slug, "Trial", DateTimeOffset.UtcNow);
        var admin = new User(Guid.NewGuid(), tenant.Id, adminName.Trim(), email.Trim().ToLowerInvariant(),
            hasher.Hash(password), [Roles.TenantAdmin], DateTimeOffset.UtcNow);
        store.AddTenant(tenant);
        store.AddUser(admin);
        store.AddAudit(new AuditEntry(Guid.NewGuid(), tenant.Id, admin.Id, "tenant.created", "Tenant", tenant.Id.ToString(), DateTimeOffset.UtcNow));
        return (tenant, admin);
    }
}

public sealed class AuthService(IHcmStore store, IPasswordHasher hasher)
{
    /// <summary>Login is scoped to a tenant slug: the same email in another tenant is a different account.</summary>
    public (Tenant Tenant, User User)? Login(string tenantSlug, string email, string password)
    {
        var tenant = store.FindTenantBySlug(tenantSlug.Trim().ToLowerInvariant());
        if (tenant is null || !tenant.IsActive) return null;
        var user = store.FindUser(tenant.Id, email.Trim().ToLowerInvariant());
        if (user is null || !hasher.Verify(password, user.PasswordHash)) return null;
        return (tenant, user);
    }
}
