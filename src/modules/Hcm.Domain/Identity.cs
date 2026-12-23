namespace Hcm.Domain;

public sealed record Tenant(Guid Id, string Name, string Slug, string Plan, DateTimeOffset CreatedAt, bool IsActive = true);

public sealed record User(
    Guid Id, Guid TenantId, string FullName, string Email, string PasswordHash,
    IReadOnlyList<string> Roles, DateTimeOffset CreatedAt,
    string? EmployeeCode = null, string? TotpSecret = null, bool MfaEnabled = false) : ITenantOwned
{
    /// <summary>Secret from an unfinished enrolment. Two-step sign-in only changes once a code proves it works.</summary>
    public string? PendingTotpSecret { get; init; }
    /// <summary>Last accepted 30-second step, so one code cannot be used twice.</summary>
    public long LastTotpStep { get; init; }
    /// <summary>SHA-256 hashes of unused single-use backup codes.</summary>
    public IReadOnlyList<string> BackupCodeHashes { get; init; } = [];
    public string Status { get; init; } = UserStatus.Active;
    public DateTimeOffset? LastSeenAt { get; init; }
    public int FailedSignIns { get; init; }
    public DateTimeOffset? LockedUntil { get; init; }
}

public static class UserStatus
{
    public const string Invited = "Invited";
    public const string Active = "Active";
    public const string Disabled = "Disabled";
}

/// <summary>One signed-in device. The token itself is stored only as a SHA-256 hash.</summary>
public sealed record RefreshToken(Guid Id, Guid TenantId, Guid UserId, string TokenHash,
    DateTimeOffset ExpiresAt, bool Revoked = false) : ITenantOwned
{
    public string Device { get; init; } = "";
    public DateTimeOffset SignedInAt { get; init; }
    public DateTimeOffset LastUsedAt { get; init; }
}

/// <summary>Single-use link or device token (invite, password reset, trusted device), stored only as a hash.</summary>
public sealed record AccountToken(Guid Id, Guid TenantId, Guid UserId, string Purpose, string TokenHash,
    DateTimeOffset ExpiresAt, DateTimeOffset? UsedAt = null) : ITenantOwned;

public static class AccountTokenPurpose
{
    public const string Invite = "Invite";
    public const string PasswordReset = "PasswordReset";
    public const string TrustedDevice = "TrustedDevice";
    public const string SsoSignIn = "SsoSignIn";
}

public static class Permissions
{
    public const string EmployeeRead = "employee.read";
    public const string EmployeeWrite = "employee.write";
    public const string SalaryWrite = "salary.write";
    public const string PayDetailsManage = "paydetails.manage";
    public const string PayrollRead = "payroll.read";
    public const string PayrollPrepare = "payroll.prepare";
    public const string PayrollApprove = "payroll.approve";
    public const string TaxPropose = "tax.propose";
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
    public static readonly string[] All = [TenantAdmin, HrAdmin, PayrollAdmin, Manager, Employee, Auditor];

    // Preparing and approving payroll are separate permissions: only the owner can approve or publish tax rules.
    private static readonly IReadOnlyDictionary<string, string[]> Map = new Dictionary<string, string[]>
    {
        [TenantAdmin] = [Permissions.EmployeeRead, Permissions.EmployeeWrite, Permissions.SalaryWrite,
            Permissions.PayDetailsManage, Permissions.PayrollRead, Permissions.PayrollPrepare, Permissions.PayrollApprove,
            Permissions.TaxPropose, Permissions.TaxManage, Permissions.TenantAdmin, Permissions.AuditRead, Permissions.LeaveApprove],
        [HrAdmin] = [Permissions.EmployeeRead, Permissions.EmployeeWrite, Permissions.SalaryWrite,
            Permissions.PayDetailsManage, Permissions.AuditRead, Permissions.LeaveApprove],
        [PayrollAdmin] = [Permissions.EmployeeRead, Permissions.SalaryWrite, Permissions.PayDetailsManage,
            Permissions.PayrollRead, Permissions.PayrollPrepare, Permissions.TaxPropose],
        [Manager] = [Permissions.EmployeeRead, Permissions.LeaveApprove],
        [Employee] = [],
        [Auditor] = [Permissions.EmployeeRead, Permissions.PayrollRead, Permissions.AuditRead],
    };

    public static IReadOnlyList<string> PermissionsFor(IEnumerable<string> roles) =>
        roles.SelectMany(r => Map.TryGetValue(r, out var p) ? p : []).Distinct().ToList();

    public static bool Has(IEnumerable<string> roles, string permission) =>
        PermissionsFor(roles).Contains(permission);

    /// <summary>Roles that can change pay or people, so the admin two-step rule applies to them.</summary>
    public static bool IsAdmin(IEnumerable<string> roles) =>
        roles.Any(r => r is TenantAdmin or HrAdmin or PayrollAdmin);
}

/// <summary>Workspace settings. Stored as one JSON document per tenant, so a missing field takes its default.</summary>
public sealed record TenantSettings(Guid TenantId) : ITenantOwned
{
    public bool SecondApproverForPayroll { get; init; } = true;
    public bool SecondApproverForBankChanges { get; init; } = true;
    public bool FlagSharedBankAccounts { get; init; } = true;
    public bool MfaForAdmins { get; init; }
    public bool MfaForEveryone { get; init; }
    public bool EmailNewDevices { get; init; } = true;
    /// <summary>When on, a past working day with no clock-in, leave or holiday is unpaid.</summary>
    public bool UnrecordedDaysAreUnpaid { get; init; }

    public string LegalName { get; init; } = "";
    public string Pan { get; init; } = "";
    public string Tan { get; init; } = "";
    public string Gstin { get; init; } = "";
    public string PfCode { get; init; } = "";
    public string EsiCode { get; init; } = "";
    /// <summary>0 means the last day of the month; otherwise a day in the following month.</summary>
    public int Payday { get; init; }
    public int AttendanceLockDay { get; init; } = 22;
    public string Weekend { get; init; } = WeekendDays.SaturdayAndSunday;
    public string BrandColour { get; init; } = "Peacock";
    public string DebitAccountCipher { get; init; } = "";
    public string DebitAccountLast4 { get; init; } = "";
    public string DebitIfsc { get; init; } = "";

    public static readonly string[] BrandColours = ["Peacock", "Indigo", "Rani", "Slate"];
    public bool RequiresMfa(IEnumerable<string> roles) => MfaForEveryone || (MfaForAdmins && Roles.IsAdmin(roles));

    /// <summary>The date salaries for a month (yyyy-MM) are paid.</summary>
    public DateOnly PaydayFor(string month)
    {
        var first = PayMonth.FirstDay(month);
        return Payday == 0 ? first.AddMonths(1).AddDays(-1) : first.AddMonths(1).AddDays(Payday - 1);
    }
}
