namespace Hcm.Domain;

/// <summary>Every tenant-owned entity carries TenantId. No exceptions.</summary>
public interface ITenantOwned { Guid TenantId { get; } }

public sealed record Tenant(Guid Id, string Name, string Slug, string Plan, DateTimeOffset CreatedAt, bool IsActive = true);

public sealed record User(
    Guid Id, Guid TenantId, string FullName, string Email, string PasswordHash,
    IReadOnlyList<string> Roles, DateTimeOffset CreatedAt) : ITenantOwned;

public sealed record Employee(
    Guid Id, Guid TenantId, string EmployeeCode, string FullName, string Email,
    string Department, string Designation, DateOnly JoiningDate,
    string Phone = "", string Location = "", string? ManagerEmployeeCode = null,
    string EmploymentType = "FullTime", string Status = "Active", string Grade = "") : ITenantOwned;

public sealed record Department(Guid Id, Guid TenantId, string Name, string Code = "") : ITenantOwned;
public sealed record WorkLocation(Guid Id, Guid TenantId, string Name, string City = "", string State = "") : ITenantOwned;

public static class EmployeeStatus
{
    public const string Probation = "Probation";
    public const string Active = "Active";
    public const string OnNotice = "OnNotice";
    public const string Exited = "Exited";
    public static readonly string[] All = [Probation, Active, OnNotice, Exited];
    public static bool IsValid(string s) => All.Contains(s, StringComparer.OrdinalIgnoreCase);
    public static string Normalize(string s) => All.First(a => a.Equals(s, StringComparison.OrdinalIgnoreCase));
}

public sealed record AuditEntry(
    Guid Id, Guid TenantId, Guid ActorUserId, string Action, string Entity, string EntityId,
    DateTimeOffset At) : ITenantOwned;

public static class Permissions
{
    public const string EmployeeRead = "employee.read";
    public const string EmployeeWrite = "employee.write";
    public const string PayrollRead = "payroll.read";
    public const string PayrollApprove = "payroll.approve";
    public const string TaxManage = "tax.manage";
    public const string TenantAdmin = "tenant.admin";
    public const string AuditRead = "audit.read";
    public const string LeaveApprove = "leave.approve";
}

public static class Roles
{
    public const string TenantAdmin = "TenantAdmin";
    public const string HrAdmin = "HrAdmin";
    public const string PayrollAdmin = "PayrollAdmin";
    public const string Manager = "Manager";
    public const string Employee = "Employee";
    public const string Auditor = "Auditor";

    private static readonly IReadOnlyDictionary<string, string[]> Map = new Dictionary<string, string[]>
    {
        [TenantAdmin] = [Permissions.EmployeeRead, Permissions.EmployeeWrite, Permissions.PayrollRead,
            Permissions.PayrollApprove, Permissions.TaxManage, Permissions.TenantAdmin, Permissions.AuditRead, Permissions.LeaveApprove],
        [HrAdmin] = [Permissions.EmployeeRead, Permissions.EmployeeWrite, Permissions.AuditRead, Permissions.LeaveApprove],
        [PayrollAdmin] = [Permissions.EmployeeRead, Permissions.PayrollRead, Permissions.PayrollApprove, Permissions.TaxManage],
        [Manager] = [Permissions.EmployeeRead, Permissions.LeaveApprove],
        [Employee] = [],
        [Auditor] = [Permissions.EmployeeRead, Permissions.PayrollRead, Permissions.AuditRead],
    };

    public static IReadOnlyList<string> PermissionsFor(IEnumerable<string> roles) =>
        roles.SelectMany(r => Map.TryGetValue(r, out var p) ? p : []).Distinct().ToList();

    public static bool Has(IEnumerable<string> roles, string permission) =>
        PermissionsFor(roles).Contains(permission);
}

public static class Slug
{
    public static string From(string name)
    {
        var chars = name.Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "tenant" : slug;
    }
}

public sealed record OnboardingCase(Guid Id, Guid TenantId, string CandidateName, string Email,
    string Department, string Designation, DateOnly JoiningDate, string Status,
    IReadOnlyList<string> Checklist, IReadOnlyList<string> Completed) : ITenantOwned;
public static class Onboarding
{
    public static readonly string[] DefaultChecklist =
        ["PAN verified","Aadhaar verified","Bank account added","Offer letter signed",
         "Policy acknowledged","Laptop allocated","Buddy assigned","Manager intro done"];
    public static readonly string[] Statuses = ["Invited","DocsPending","Verified","Ready","Joined"];
}
public sealed record LeaveRequest(Guid Id, Guid TenantId, string EmployeeCode, string LeaveType,
    DateOnly From, DateOnly To, decimal Days, string Reason, string Status) : ITenantOwned;
public sealed record AttendanceRecord(Guid Id, Guid TenantId, string EmployeeCode, DateOnly Date,
    DateTimeOffset? CheckIn, DateTimeOffset? CheckOut, string Status, string Source) : ITenantOwned;
public static class LeavePolicy
{
    public static readonly IReadOnlyDictionary<string, decimal> AnnualQuota =
        new Dictionary<string, decimal> { ["Casual"] = 12, ["Sick"] = 12, ["Earned"] = 15, ["Unpaid"] = 0 };
}
