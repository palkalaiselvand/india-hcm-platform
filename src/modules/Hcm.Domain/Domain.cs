namespace Hcm.Domain;

/// <summary>Every tenant-owned entity carries TenantId. No exceptions.</summary>
public interface ITenantOwned { Guid TenantId { get; } }

public sealed record Tenant(Guid Id, string Name, string Slug, string Plan, DateTimeOffset CreatedAt, bool IsActive = true);

public sealed record User(
    Guid Id, Guid TenantId, string FullName, string Email, string PasswordHash,
    IReadOnlyList<string> Roles, DateTimeOffset CreatedAt,
    string? EmployeeCode = null, string? TotpSecret = null, bool MfaEnabled = false) : ITenantOwned;

public sealed record Notification(Guid Id, Guid TenantId, string RecipientEmail, string Subject,
    string Body, string Channel, string Status, DateTimeOffset CreatedAt) : ITenantOwned;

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

// ---- Payroll + customisable Tax ----
public sealed record TaxSlab(decimal From, decimal? To, decimal RatePercent);
public sealed record TaxRuleSet(
    int Version, string FinancialYear, DateOnly EffectiveFrom,
    IReadOnlyList<TaxSlab> NewRegimeSlabs, IReadOnlyList<TaxSlab> OldRegimeSlabs,
    decimal NewStandardDeduction, decimal OldStandardDeduction,
    decimal NewRebateLimit, decimal NewRebateMax, decimal OldRebateLimit, decimal OldRebateMax,
    decimal CessPercent, decimal PfRatePercent, decimal PfWageCeiling, bool PfOnActualBasic,
    decimal EsiEmployeeRatePercent, decimal EsiWageThreshold,
    IReadOnlyDictionary<string, decimal> ProfessionalTaxMonthlyByState)
{
    /// <summary>India FY 2025-26 defaults. Every value is data: publish a new
    /// version when rules change — no code release needed.</summary>
    public static TaxRuleSet IndiaDefault() => new(
        Version: 1, FinancialYear: "2025-26", EffectiveFrom: new DateOnly(2025, 4, 1),
        NewRegimeSlabs: [new(0,400000,0),new(400000,800000,5),new(800000,1200000,10),
            new(1200000,1600000,15),new(1600000,2000000,20),new(2000000,2400000,25),new(2400000,null,30)],
        OldRegimeSlabs: [new(0,250000,0),new(250000,500000,5),new(500000,1000000,20),new(1000000,null,30)],
        NewStandardDeduction: 75000, OldStandardDeduction: 50000,
        NewRebateLimit: 1200000, NewRebateMax: 60000, OldRebateLimit: 500000, OldRebateMax: 12500,
        CessPercent: 4, PfRatePercent: 12, PfWageCeiling: 15000, PfOnActualBasic: false,
        EsiEmployeeRatePercent: 0.75m, EsiWageThreshold: 21000,
        ProfessionalTaxMonthlyByState: new Dictionary<string, decimal>
            { ["Karnataka"]=200, ["Maharashtra"]=200, ["Tamil Nadu"]=208, ["Telangana"]=200,
              ["West Bengal"]=200, ["Gujarat"]=200, ["Kerala"]=208, ["Delhi"]=0, ["Haryana"]=0 });
}
public sealed record SalaryAssignment(Guid Id, Guid TenantId, string EmployeeCode,
    decimal MonthlyBasic, decimal MonthlyHra, decimal MonthlyAllowances, string State,
    string Regime, decimal AnnualDeductions) : ITenantOwned
{
    public decimal MonthlyGross => MonthlyBasic + MonthlyHra + MonthlyAllowances;
}
public sealed record Payslip(Guid Id, Guid TenantId, Guid PayrollRunId, string EmployeeCode,
    string Month, decimal Gross, decimal Pf, decimal Esi, decimal ProfessionalTax,
    decimal Tds, decimal Net, int TaxRuleVersion) : ITenantOwned;
public sealed record PayrollRun(Guid Id, Guid TenantId, string Month, string Status,
    int EmployeeCount, decimal TotalGross, decimal TotalNet, int TaxRuleVersion,
    DateTimeOffset CreatedAt) : ITenantOwned;

// ---- Marketplace ----
public sealed record MarketplaceApp(string Id, string Name, string Category, string Description, string[] Scopes);
public sealed record TenantAppInstall(Guid Id, Guid TenantId, string AppId, string Status, DateTimeOffset InstalledAt) : ITenantOwned;
public sealed record ApiKeyRecord(Guid Id, Guid TenantId, string Name, string KeyHash, string Prefix,
    IReadOnlyList<string> Scopes, DateTimeOffset CreatedAt, bool Revoked = false) : ITenantOwned;
public sealed record WebhookSubscription(Guid Id, Guid TenantId, string Url, IReadOnlyList<string> Events,
    string Secret, bool Active = true) : ITenantOwned;
public static class MarketplaceCatalogue
{
    public static readonly MarketplaceApp[] Apps =
    [
        new("tally", "TallyPrime Sync", "Accounting", "Push payroll journals to Tally", ["payroll.read"]),
        new("zoho-books", "Zoho Books", "Accounting", "Sync salary expenses and TDS payable", ["payroll.read"]),
        new("biometric-sync", "Biometric Device Sync", "Attendance", "Pull punches from fingerprint/face devices", ["attendance.write"]),
        new("bgv", "Background Verification", "Hiring", "PAN, education and employment checks", ["employee.read"]),
        new("bank-payouts", "Bank Payouts", "Payments", "Salary disbursement via NEFT/IMPS", ["payroll.read"]),
        new("slack-notify", "Slack Notifications", "Communication", "Leave and payroll alerts in Slack", ["leave.read"]),
    ];
}

public sealed record RefreshToken(Guid Id, Guid TenantId, Guid UserId, string TokenHash,
    DateTimeOffset ExpiresAt, bool Revoked = false) : ITenantOwned;

public sealed record Holiday(Guid Id, Guid TenantId, DateOnly Date, string Name, string Kind = "Public") : ITenantOwned;
public sealed record Shift(Guid Id, Guid TenantId, string Name, TimeOnly Start, TimeOnly End,
    int GraceMinutes = 15) : ITenantOwned;
public sealed record AttendanceRegularization(Guid Id, Guid TenantId, string EmployeeCode,
    DateOnly Date, string Reason, string Status) : ITenantOwned;

public static class IndiaHolidays
{
    // National holidays; state/regional holidays are tenant-configurable data.
    public static (DateOnly Date, string Name)[] ForYear(int year) =>
    [
        (new DateOnly(year, 1, 1), "New Year's Day"),
        (new DateOnly(year, 1, 26), "Republic Day"),
        (new DateOnly(year, 5, 1), "May Day"),
        (new DateOnly(year, 8, 15), "Independence Day"),
        (new DateOnly(year, 10, 2), "Gandhi Jayanti"),
        (new DateOnly(year, 12, 25), "Christmas"),
    ];
}

public static class WorkingDays
{
    public static int Between(DateOnly from, DateOnly to, IReadOnlySet<DateOnly> holidays)
    {
        var days = 0;
        for (var d = from; d <= to; d = d.AddDays(1))
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !holidays.Contains(d))
                days++;
        return days;
    }
}

/// <summary>CTC breakup: configurable percentages, employer PF/gratuity on top.</summary>
public sealed record SalaryStructure(decimal AnnualCtc, decimal BasicPercent = 40,
    decimal HraPercentOfBasic = 50, decimal EmployerPfPercent = 12, bool PfCapped = true)
{
    public object Breakup()
    {
        var basic = Math.Round(AnnualCtc * BasicPercent / 100m);
        var hra = Math.Round(basic * HraPercentOfBasic / 100m);
        var employerPf = PfCapped
            ? Math.Min(Math.Round(basic * EmployerPfPercent / 100m), 1800m * 12)
            : Math.Round(basic * EmployerPfPercent / 100m);
        var gratuity = Math.Round(basic * 4.81m / 100m);
        var allowances = AnnualCtc - basic - hra - employerPf - gratuity;
        return new
        {
            annualCtc = AnnualCtc,
            annual = new { basic, hra, allowances, employerPf, gratuity },
            monthly = new
            {
                basic = Math.Round(basic / 12m), hra = Math.Round(hra / 12m),
                allowances = Math.Round(allowances / 12m),
                gross = Math.Round((basic + hra + allowances) / 12m),
            },
        };
    }
}

public sealed record Goal(Guid Id, Guid TenantId, string EmployeeCode, string Title,
    string Description, int Weightage, int Progress, string Status, DateOnly DueDate) : ITenantOwned;
public sealed record PerformanceReview(Guid Id, Guid TenantId, string EmployeeCode, string Cycle,
    int SelfRating, int ManagerRating, string Comments, string Status) : ITenantOwned;
public sealed record EmployeeDocument(Guid Id, Guid TenantId, string EmployeeCode, string DocType,
    string MaskedNumber, string FileName, string Status) : ITenantOwned;
public sealed record ExpenseClaim(Guid Id, Guid TenantId, string EmployeeCode, string Category,
    decimal Amount, DateOnly ExpenseDate, string Description, string Status) : ITenantOwned;

public static class Masking
{
    /// <summary>PAN ABCDE1234F -> ABC****34F style; Aadhaar -> XXXX-XXXX-1234.</summary>
    public static string Mask(string value)
    {
        var v = value.Replace(" ", "").Replace("-", "");
        if (v.Length <= 4) return "XXXX";
        return new string('X', v.Length - 4) + v[^4..];
    }
}

public sealed record JobOpening(Guid Id, Guid TenantId, string Title, string Department,
    string Location, int Openings, string Status) : ITenantOwned;
public sealed record Candidate(Guid Id, Guid TenantId, Guid JobId, string Name, string Email,
    string Stage, decimal ExpectedCtc) : ITenantOwned;
public static class CandidateStages
{
    public static readonly string[] All = ["Applied", "Screening", "Interview", "Offer", "Hired", "Rejected"];
}
public sealed record Asset(Guid Id, Guid TenantId, string AssetTag, string Name, string Category,
    string? AssignedTo, string Status) : ITenantOwned;

public sealed record PricingPlan(string Id, string Name, decimal PricePerEmployeeMonthly,
    string[] Features, int MinEmployees);
public static class PricingPlans
{
    public static readonly PricingPlan[] All =
    [
        new("starter", "Starter", 49, ["HR Core", "Leave", "ESS"], 1),
        new("growth", "Growth", 99, ["HR Core", "Leave", "ESS", "Payroll", "Tax", "Compliance", "Marketplace"], 10),
        new("enterprise", "Enterprise", 199, ["Everything", "SSO", "AI Assistant", "ATS", "Performance", "Priority Support"], 50),
    ];
    public static PricingPlan? Find(string id) =>
        All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}
public sealed record Subscription(Guid Id, Guid TenantId, string PlanId, int EmployeeCount,
    string Status, DateOnly CurrentPeriodEnd) : ITenantOwned;
public sealed record Invoice(Guid Id, Guid TenantId, string Number, string PlanId,
    int EmployeeCount, decimal Subtotal, decimal Gst, decimal Total,
    string Status, DateOnly IssuedOn) : ITenantOwned;
