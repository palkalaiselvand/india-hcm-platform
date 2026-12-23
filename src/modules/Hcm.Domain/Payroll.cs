using System.Globalization;

namespace Hcm.Domain;

/// <summary>Helpers for a payroll month written as yyyy-MM.</summary>
public static class PayMonth
{
    public static bool TryParse(string? value, out DateOnly firstDay) =>
        DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out firstDay);
    public static DateOnly FirstDay(string month) =>
        TryParse(month, out var d) ? d : throw new FormatException("Month must be yyyy-MM.");
    public static DateOnly LastDay(string month) => FirstDay(month).AddMonths(1).AddDays(-1);
    public static string Of(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    public static string Previous(string month) => Of(FirstDay(month).AddMonths(-1));
    public static string Label(string month) => FirstDay(month).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>First month of the tax year (April to March) a date falls in.</summary>
    public static DateOnly TaxYearStart(DateOnly date) => new(date.Month >= 4 ? date.Year : date.Year - 1, 4, 1);
    public static string TaxYear(DateOnly date)
    {
        var start = TaxYearStart(date).Year;
        return $"{start}-{(start + 1) % 100:D2}";
    }
    /// <summary>First month of the ESI contribution period (April to September, October to March).</summary>
    public static DateOnly EsiPeriodStart(DateOnly date) => date.Month switch
    {
        >= 4 and <= 9 => new(date.Year, 4, 1),
        >= 10 => new(date.Year, 10, 1),
        _ => new(date.Year - 1, 10, 1),
    };
}

// ---- Tax rules (versioned, effective-dated data) ----
public sealed record TaxSlab(decimal From, decimal? To, decimal RatePercent);
public sealed record SurchargeSlab(decimal Above, decimal RatePercent);
/// <summary>Monthly professional tax once gross pay reaches FromGross. February can differ.</summary>
public sealed record ProfessionalTaxSlab(decimal FromGross, decimal Monthly, decimal? February = null);

public sealed record TaxRuleSet(
    int Version, string FinancialYear, DateOnly EffectiveFrom,
    IReadOnlyList<TaxSlab> NewRegimeSlabs, IReadOnlyList<TaxSlab> OldRegimeSlabs,
    decimal NewStandardDeduction, decimal OldStandardDeduction,
    decimal NewRebateLimit, decimal NewRebateMax, decimal OldRebateLimit, decimal OldRebateMax,
    decimal CessPercent, decimal PfRatePercent, decimal PfWageCeiling, bool PfOnActualBasic,
    decimal EsiEmployeeRatePercent, decimal EsiWageThreshold,
    IReadOnlyDictionary<string, decimal> ProfessionalTaxMonthlyByState)
{
    // Added after the first rule sets were stored. The defaults reproduce how those older versions
    // calculated, so a stored version always gives the figures it gave when it was published.
    /// <summary>Slabs by state. When null, the flat ProfessionalTaxMonthlyByState amount applies.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ProfessionalTaxSlab>>? ProfessionalTaxSlabs { get; init; }
    /// <summary>Limits tax just above the rebate limit to the income over that limit.</summary>
    public bool NewRebateMarginalRelief { get; init; }
    public IReadOnlyList<SurchargeSlab> NewSurcharge { get; init; } = [];
    public IReadOnlyList<SurchargeSlab> OldSurcharge { get; init; } = [];
    /// <summary>ESI shares round up to the next rupee instead of to the nearest one.</summary>
    public bool EsiRoundUp { get; init; }
    public decimal EsiEmployerRatePercent { get; init; } = 3.25m;
    public decimal PfEmployerRatePercent { get; init; } = 12;
    /// <summary>Part of the employer's PF share that goes to the pension scheme (EPS).</summary>
    public decimal EpsRatePercent { get; init; } = 8.33m;
    public decimal GratuityPercent { get; init; } = 4.81m;
    public string SalaryTdsCertificate { get; init; } = "Form 16";
    public string SalaryTdsReturn { get; init; } = "Form 24Q";
    /// <summary>What changed in this version, in one line.</summary>
    public string Summary { get; init; } = "";
    public string PublishedByName { get; init; } = "";
    public string ApprovedByName { get; init; } = "";
    public DateTimeOffset? PublishedAt { get; init; }

    public IEnumerable<string> States => (ProfessionalTaxSlabs?.Keys ?? ProfessionalTaxMonthlyByState.Keys).Order();

    /// <summary>The rules that apply today for a workspace that has not published its own.</summary>
    public static TaxRuleSet IndiaDefault() => IndiaVersions[^1];

    /// <summary>
    /// Built-in versions, oldest first. Version 1 is kept exactly as released because approved
    /// payslips refer to it. Every value is data: a law change is a new version, not a code change.
    /// A chartered accountant should sign these off before the first live payroll.
    /// </summary>
    public static readonly IReadOnlyList<TaxRuleSet> IndiaVersions = Build();

    private static List<TaxRuleSet> Build()
    {
        var first = new TaxRuleSet(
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
                  ["West Bengal"]=200, ["Gujarat"]=200, ["Kerala"]=208, ["Delhi"]=0, ["Haryana"]=0 })
            { Summary = "First rules for 2025-26" };

        var corrected = first with
        {
            Version = 2,
            Summary = "Relief just above ₹12 lakh, surcharge, ESI rounds up, state tax slabs",
            NewRebateMarginalRelief = true,
            NewSurcharge = [new(5000000,10), new(10000000,15), new(20000000,25)],
            OldSurcharge = [new(5000000,10), new(10000000,15), new(20000000,25), new(50000000,37)],
            EsiRoundUp = true,
            // Tamil Nadu and Kerala set half-yearly slabs; the monthly figure spreads the top slab.
            ProfessionalTaxSlabs = new Dictionary<string, IReadOnlyList<ProfessionalTaxSlab>>
            {
                ["Karnataka"] = [new(25000, 200, 300)],
                ["Maharashtra"] = [new(7501, 175), new(10001, 200, 300)],
                ["Telangana"] = [new(15001, 150), new(20001, 200)],
                ["Andhra Pradesh"] = [new(15001, 150), new(20001, 200)],
                ["West Bengal"] = [new(10001, 110), new(15001, 130), new(25001, 150), new(40001, 200)],
                ["Gujarat"] = [new(12001, 200)],
                ["Tamil Nadu"] = [new(12501, 208)],
                ["Kerala"] = [new(20834, 208)],
                ["Delhi"] = [], ["Haryana"] = [], ["Uttar Pradesh"] = [], ["Rajasthan"] = [],
            },
        };
        var taxYear2026 = corrected with
        {
            Version = 3, FinancialYear = "2026-27", EffectiveFrom = new DateOnly(2026, 4, 1),
            Summary = "Tax year 2026-27, Forms 130 and 138",
            SalaryTdsCertificate = "Form 130", SalaryTdsReturn = "Form 138",
        };
        var pfCeiling = taxYear2026 with
        {
            Version = 4, EffectiveFrom = new DateOnly(2026, 9, 17),
            Summary = "PF ceiling raised to ₹25,000", PfWageCeiling = 25000,
        };
        return [first, corrected, taxYear2026, pfCeiling];
    }

    /// <summary>
    /// A workspace's own versions with the built-in ones they grew from. Until it publishes one, the
    /// built-in versions apply. Workspaces that published before 2026 stored only their own, based on version 1.
    /// </summary>
    public static IReadOnlyList<TaxRuleSet> WithBuiltIn(IReadOnlyList<TaxRuleSet> stored) =>
        stored.Count == 0 ? IndiaVersions
        : stored.Any(v => v.Version == 1) ? stored
        : [IndiaVersions[0], .. stored];

    /// <summary>The version in force on a date: the newest one that has started.</summary>
    public static TaxRuleSet InForce(IEnumerable<TaxRuleSet> versions, DateOnly on)
    {
        var all = versions.OrderBy(v => v.Version).ToList();
        return all.LastOrDefault(v => v.EffectiveFrom <= on) ?? all[0];
    }
}

// ---- Salaries ----
/// <summary>
/// One line of a person's salary history. A change adds a new line with its own start date,
/// so past months can always be explained.
/// </summary>
public sealed record SalaryAssignment(Guid Id, Guid TenantId, string EmployeeCode,
    decimal MonthlyBasic, decimal MonthlyHra, decimal MonthlyAllowances, string State,
    string Regime, decimal AnnualDeductions) : ITenantOwned
{
    public DateOnly EffectiveFrom { get; init; } = new(2000, 1, 1);
    public string Reason { get; init; } = "Joined";
    public string ApprovedByName { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }

    public decimal MonthlyGross => MonthlyBasic + MonthlyHra + MonthlyAllowances;

    public static SalaryAssignment? InForce(IEnumerable<SalaryAssignment> history, DateOnly on) =>
        history.Where(s => s.EffectiveFrom <= on)
            .OrderByDescending(s => s.EffectiveFrom).ThenByDescending(s => s.CreatedAt).FirstOrDefault();
}

public static class SalaryRules
{
    public static readonly string[] Regimes = ["New", "Old"];
    public static readonly string[] Reasons = ["Joined", "Yearly review", "Promotion", "Correction"];
    /// <summary>Splits monthly pay when only the total is given: half basic, as the labour codes ask, and HRA at 40% of basic.</summary>
    public static (decimal Basic, decimal Hra, decimal Allowances) Split(decimal monthlyPay)
    {
        var basic = Math.Ceiling(monthlyPay * 0.5m);
        var hra = Math.Round(basic * 0.4m, 0, MidpointRounding.AwayFromZero);
        return (basic, hra, monthlyPay - basic - hra);
    }
}

/// <summary>CTC breakup: configurable percentages, employer PF and gratuity inside the CTC.</summary>
public sealed record SalaryStructure(decimal AnnualCtc, decimal BasicPercent = 50,
    decimal HraPercentOfBasic = 40, bool PfCapped = true, TaxRuleSet? Rules = null)
{
    public object Breakup()
    {
        var rules = Rules ?? TaxRuleSet.IndiaDefault();
        var basic = Rupees(AnnualCtc * BasicPercent / 100m);
        var hra = Rupees(basic * HraPercentOfBasic / 100m);
        var pfWage = PfCapped ? Math.Min(basic / 12m, rules.PfWageCeiling) : basic / 12m;
        var employerPf = Rupees(pfWage * rules.PfEmployerRatePercent / 100m) * 12;
        var gratuity = Rupees(basic * rules.GratuityPercent / 100m);
        var allowances = AnnualCtc - basic - hra - employerPf - gratuity;
        return new
        {
            annualCtc = AnnualCtc,
            annual = new { basic, hra, allowances, employerPf, gratuity },
            monthly = new
            {
                basic = Rupees(basic / 12m), hra = Rupees(hra / 12m),
                allowances = Rupees(allowances / 12m),
                gross = Rupees((basic + hra + allowances) / 12m),
            },
        };
    }
    private static decimal Rupees(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
}

// ---- Runs and payslips ----
public static class PayrollStatus
{
    public const string Preview = "Preview";
    public const string PendingApproval = "PendingApproval";
    public const string Approved = "Approved";
    public const string Paid = "Paid";
    /// <summary>Figures can no longer change.</summary>
    public static bool IsFinal(string status) => status is Approved or Paid;
}

public sealed record PayrollRun(Guid Id, Guid TenantId, string Month, string Status,
    int EmployeeCount, decimal TotalGross, decimal TotalNet, int TaxRuleVersion,
    DateTimeOffset CreatedAt) : ITenantOwned
{
    public Guid? PreparedBy { get; init; }
    public string PreparedByName { get; init; } = "";
    public DateTimeOffset? SubmittedAt { get; init; }
    public Guid? ApprovedBy { get; init; }
    public string ApprovedByName { get; init; } = "";
    public DateTimeOffset? ApprovedAt { get; init; }
    public DateTimeOffset? PaidAt { get; init; }
    /// <summary>When payslips were shared. Employees only ever see shared payslips.</summary>
    public DateTimeOffset? SharedAt { get; init; }
    /// <summary>Why the approver sent the run back.</summary>
    public string SentBackNote { get; init; } = "";
    /// <summary>An extra run for a month that already had one, from before each month was limited to one. It never counts.</summary>
    public bool Duplicate { get; init; }
    /// <summary>Decisions on the items to fix, keyed by issue. They survive a recalculation.</summary>
    public IReadOnlyDictionary<string, string> Decisions { get; init; } = new Dictionary<string, string>();
}

public sealed record Payslip(Guid Id, Guid TenantId, Guid PayrollRunId, string EmployeeCode,
    string Month, decimal Gross, decimal Pf, decimal Esi, decimal ProfessionalTax,
    decimal Tds, decimal Net, int TaxRuleVersion) : ITenantOwned
{
    public PayslipDetail Detail { get; init; } = new();
}

/// <summary>
/// Everything needed to explain, pay and report a payslip later, frozen with it. Compliance output
/// reads this and never the current employee, salary or tax rules.
/// </summary>
public sealed record PayslipDetail
{
    public string EmployeeName { get; init; } = "";
    public string Designation { get; init; } = "";
    public string Department { get; init; } = "";
    public int DaysInMonth { get; init; }
    public decimal PaidDays { get; init; }
    public decimal UnpaidDays { get; init; }
    public decimal FullMonthGross { get; init; }
    public decimal Basic { get; init; }
    public decimal Hra { get; init; }
    public decimal Allowances { get; init; }
    public decimal PfWage { get; init; }
    public decimal EmployerPf { get; init; }
    public decimal EmployerEps { get; init; }
    public decimal EmployerEsi { get; init; }
    public decimal Reimbursements { get; init; }
    public IReadOnlyList<Guid> ReimbursedClaims { get; init; } = [];
    public string State { get; init; } = "";
    public string Regime { get; init; } = "";
    public decimal AnnualDeductions { get; init; }
    public decimal ProjectedAnnualGross { get; init; }
    public decimal ProjectedAnnualTax { get; init; }
    public string BankName { get; init; } = "";
    public string Ifsc { get; init; } = "";
    public string AccountCipher { get; init; } = "";
    public string AccountLast4 { get; init; } = "";
    public string AccountFingerprint { get; init; } = "";
    public string PanCipher { get; init; } = "";
    public string PanLast4 { get; init; } = "";
    public string UanCipher { get; init; } = "";
    public string UanLast4 { get; init; } = "";
    public DateOnly? JoinedOn { get; init; }
    public DateOnly? LeftOn { get; init; }
    public bool OnHold { get; init; }
    public string HoldReason { get; init; } = "";
}

/// <summary>Something that needs a second person: a salary change, bank details or new tax rules.</summary>
public sealed record ChangeRequest(Guid Id, Guid TenantId, string Kind, string Subject, string Title,
    string Detail, string Payload, Guid RequestedBy, string RequestedByName, DateTimeOffset RequestedAt,
    string Status) : ITenantOwned
{
    public Guid? DecidedBy { get; init; }
    public string DecidedByName { get; init; } = "";
    public DateTimeOffset? DecidedAt { get; init; }
    public string Note { get; init; } = "";
}

public static class ChangeKind
{
    public const string Salary = "Salary";
    public const string PayDetails = "PayDetails";
    public const string TaxRules = "TaxRules";
}

/// <summary>A statutory payment or return that somebody has marked as done.</summary>
public sealed record ComplianceFiling(Guid Id, Guid TenantId, string Kind, string Period, decimal Amount,
    string Reference, DateOnly FiledOn, string FiledByName) : ITenantOwned;
