using Hcm.Domain;

namespace Hcm.Application;

// Persistence, one interface per module. Depend on the narrowest one a class needs; IHcmStore only
// exists so that both implementations can be registered and tested as a whole.
//
// Every method is tenant-scoped: tenantId comes from the authenticated token, never from the client.
// The three lookups by hash run before the tenant is known, so they return at most one row.

public interface ITenantStore
{
    Task<Tenant?> FindTenantBySlug(string slug);
    Task<Tenant?> FindTenant(Guid id);
    Task<IReadOnlyList<Tenant>> ListActiveTenants();
    Task AddTenant(Tenant tenant);
    Task UpdateTenant(Tenant tenant);
    Task<TenantSettings> GetSettings(Guid tenantId);
    Task SaveSettings(TenantSettings settings);
    /// <summary>Fails when the store cannot serve requests.</summary>
    Task Ping();
}

public interface IUserStore
{
    Task<User?> FindUser(Guid tenantId, string email);
    Task<User?> FindUserById(Guid tenantId, Guid userId);
    Task<IReadOnlyList<User>> ListUsers(Guid tenantId);
    Task AddUser(User user);
    Task UpdateUser(User user);
    Task SaveRefreshToken(RefreshToken item);
    Task<RefreshToken?> FindRefreshToken(string tokenHash);
    Task<IReadOnlyList<RefreshToken>> ListRefreshTokens(Guid tenantId, Guid userId);
    Task SaveAccountToken(AccountToken item);
    Task<AccountToken?> FindAccountToken(string tokenHash);
}

public interface IPeopleStore
{
    Task<IReadOnlyList<Employee>> ListEmployees(Guid tenantId);
    Task<Page<Employee>> QueryEmployees(Guid tenantId, EmployeeFilter filter, int page, int pageSize);
    Task<int> CountEmployees(Guid tenantId);
    Task<Employee?> FindEmployee(Guid tenantId, Guid employeeId);
    Task<Employee?> FindEmployeeByCode(Guid tenantId, string code);
    Task<bool> EmployeeCodeExists(Guid tenantId, string code);
    Task<bool> EmployeeEmailExists(Guid tenantId, string email);
    Task AddEmployee(Employee employee);
    /// <summary>All of them or none of them.</summary>
    Task AddEmployees(Guid tenantId, IReadOnlyList<Employee> employees);
    Task UpdateEmployee(Employee employee);
    Task<IReadOnlyList<Department>> ListDepartments(Guid tenantId);
    Task<Department> EnsureDepartment(Guid tenantId, string name);
    Task<IReadOnlyList<WorkLocation>> ListLocations(Guid tenantId);
    Task<WorkLocation> EnsureLocation(Guid tenantId, string name, string city = "", string state = "");
    Task<IReadOnlyList<OnboardingCase>> ListOnboarding(Guid tenantId);
    Task<OnboardingCase?> FindOnboarding(Guid tenantId, Guid id);
    Task SaveOnboarding(OnboardingCase item);
    Task<IReadOnlyList<EmployeeDocument>> ListDocuments(Guid tenantId, string? employeeCode = null);
    Task<EmployeeDocument?> FindDocument(Guid tenantId, Guid id);
    Task SaveDocument(EmployeeDocument item);
    Task<PayDetails?> FindPayDetails(Guid tenantId, string employeeCode);
    Task<IReadOnlyList<PayDetails>> ListPayDetails(Guid tenantId);
    Task SavePayDetails(PayDetails item);
}

public interface ITimeStore
{
    Task<IReadOnlyList<LeaveRequest>> ListLeave(Guid tenantId, string? employeeCode = null);
    Task<LeaveRequest?> FindLeave(Guid tenantId, Guid id);
    Task SaveLeave(LeaveRequest item);
    Task<IReadOnlyList<AttendanceRecord>> ListAttendance(Guid tenantId, DateOnly from, DateOnly to, string? employeeCode = null);
    Task<AttendanceRecord?> FindAttendance(Guid tenantId, string employeeCode, DateOnly date);
    Task SaveAttendance(AttendanceRecord item);
    Task<IReadOnlyList<AttendanceRegularization>> ListRegularizations(Guid tenantId, string? employeeCode = null);
    Task<AttendanceRegularization?> FindRegularization(Guid tenantId, Guid id);
    Task SaveRegularization(AttendanceRegularization item);
    Task<IReadOnlyList<Holiday>> ListHolidays(Guid tenantId, int? year = null);
    Task SaveHoliday(Holiday item);
    Task<IReadOnlyList<Shift>> ListShifts(Guid tenantId);
    Task SaveShift(Shift item);
}

public interface IPayrollStore
{
    /// <summary>Every version of the workspace's tax rules, oldest first; the built-in ones until it publishes its own.</summary>
    Task<IReadOnlyList<TaxRuleSet>> ListTaxRules(Guid tenantId);
    /// <summary>The version in force on a date (today when omitted).</summary>
    Task<TaxRuleSet> GetTaxRules(Guid tenantId, DateOnly? on = null);
    Task SaveTaxRules(Guid tenantId, TaxRuleSet rules);

    /// <summary>Full salary history, oldest first within a person.</summary>
    Task<IReadOnlyList<SalaryAssignment>> ListSalaries(Guid tenantId, string? employeeCode = null);
    /// <summary>Adds a line to the history. Existing lines never change.</summary>
    Task AddSalary(SalaryAssignment item);

    Task<IReadOnlyList<PayrollRun>> ListPayrollRuns(Guid tenantId);
    Task<PayrollRun?> FindPayrollRun(Guid tenantId, Guid id);
    /// <summary>The one run that counts for a month, if any.</summary>
    Task<PayrollRun?> FindPayrollRunForMonth(Guid tenantId, string month);
    /// <summary>
    /// Saves a preview and all its payslips in one transaction, replacing the previous preview of the
    /// same run. Returns false, and writes nothing, when the month already has another run or this run
    /// is no longer a preview.
    /// </summary>
    Task<bool> SavePayrollPreview(PayrollRun run, IReadOnlyList<Payslip> payslips);
    /// <summary>
    /// Moves a run on only if it still has the expected status, so two people cannot approve at once.
    /// Claims, notifications and the audit line are part of the same transaction.
    /// </summary>
    Task<bool> MovePayrollRun(PayrollRun run, string expectedStatus, PayrollSideEffects effects);
    Task<bool> DeletePayrollPreview(Guid tenantId, Guid runId);
    Task<IReadOnlyList<Payslip>> ListPayslips(Guid tenantId, Guid runId);
    Task<IReadOnlyList<Payslip>> ListPayslipsForEmployee(Guid tenantId, string employeeCode);
    /// <summary>Payslips from approved or paid runs between two months, inclusive.</summary>
    Task<IReadOnlyList<Payslip>> ListFinalPayslips(Guid tenantId, string fromMonth, string toMonth);

    Task<IReadOnlyList<ChangeRequest>> ListChangeRequests(Guid tenantId, string? status = null);
    Task<ChangeRequest?> FindChangeRequest(Guid tenantId, Guid id);
    Task AddChangeRequest(ChangeRequest item);
    /// <summary>Records a decision only if the request is still pending.</summary>
    Task<bool> DecideChangeRequest(ChangeRequest item);
    Task<IReadOnlyList<ComplianceFiling>> ListFilings(Guid tenantId);
    Task SaveFiling(ComplianceFiling item);

    Task<IReadOnlyList<ExpenseClaim>> ListExpenses(Guid tenantId, string? employeeCode = null);
    Task<ExpenseClaim?> FindExpense(Guid tenantId, Guid id);
    Task SaveExpense(ExpenseClaim item);
}

/// <summary>
/// Everything that must be saved together with a payroll status change. Claims in the run are reserved
/// for its month when it is submitted, released when it is sent back, and marked paid with it, so no
/// claim can be paid in two months.
/// </summary>
public sealed record PayrollSideEffects(AuditEntry Audit, IReadOnlyList<Notification>? Notifications = null,
    IReadOnlyList<Guid>? Claims = null);

public interface ITalentStore
{
    Task<IReadOnlyList<Goal>> ListGoals(Guid tenantId, string? employeeCode = null);
    Task<Goal?> FindGoal(Guid tenantId, Guid id);
    Task SaveGoal(Goal item);
    Task<IReadOnlyList<PerformanceReview>> ListReviews(Guid tenantId, string? employeeCode = null);
    Task SaveReview(PerformanceReview item);
    Task<IReadOnlyList<JobOpening>> ListJobs(Guid tenantId);
    Task<JobOpening?> FindJob(Guid tenantId, Guid id);
    Task SaveJob(JobOpening item);
    Task<IReadOnlyList<Candidate>> ListCandidates(Guid tenantId, Guid? jobId = null);
    Task<Candidate?> FindCandidate(Guid tenantId, Guid id);
    Task SaveCandidate(Candidate item);
    Task<IReadOnlyList<Asset>> ListAssets(Guid tenantId);
    Task<Asset?> FindAsset(Guid tenantId, Guid id);
    Task SaveAsset(Asset item);
}

public interface IPlatformStore
{
    Task<IReadOnlyList<TenantAppInstall>> ListInstalls(Guid tenantId);
    Task SaveInstall(TenantAppInstall item);
    Task<IReadOnlyList<ApiKeyRecord>> ListApiKeys(Guid tenantId);
    Task<ApiKeyRecord?> FindApiKeyByHash(string keyHash);
    Task SaveApiKey(ApiKeyRecord item);
    Task<IReadOnlyList<WebhookSubscription>> ListWebhooks(Guid tenantId);
    Task SaveWebhook(WebhookSubscription item);
    Task AddNotification(Notification item);
    Task<IReadOnlyList<Notification>> ListNotifications(Guid tenantId, string? recipientEmail = null, string? status = null);
    Task MarkNotificationSent(Guid tenantId, Guid id, string status);
    Task MarkNotificationsRead(Guid tenantId, string recipientEmail);
    Task<Subscription?> GetSubscription(Guid tenantId);
    Task SaveSubscription(Subscription item);
    Task<IReadOnlyList<Invoice>> ListInvoices(Guid tenantId);
    Task<Invoice?> FindInvoice(Guid tenantId, Guid id);
    Task SaveInvoice(Invoice item);
}

public interface IAuditStore
{
    Task AddAudit(AuditEntry entry);
    Task<Page<AuditEntry>> QueryAudit(Guid tenantId, AuditFilter filter, int page, int pageSize);
}
public sealed record AuditFilter(string? Search = null, string? Area = null, DateTimeOffset? Since = null);

public interface IHcmStore : ITenantStore, IUserStore, IPeopleStore, ITimeStore, IPayrollStore,
    ITalentStore, IPlatformStore, IAuditStore;

/// <summary>A save lost a race for something that must be unique, such as an employee code. The API answers 409.</summary>
public sealed class DuplicateException(string message, Exception? inner = null) : Exception(message, inner);
