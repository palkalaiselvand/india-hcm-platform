namespace Hcm.Domain;

public sealed record Employee(
    Guid Id, Guid TenantId, string EmployeeCode, string FullName, string Email,
    string Department, string Designation, DateOnly JoiningDate,
    string Phone = "", string Location = "", string? ManagerEmployeeCode = null,
    string EmploymentType = "FullTime", string Status = "Active", string Grade = "") : ITenantOwned
{
    /// <summary>Last working day. Payroll pays up to and including it.</summary>
    public DateOnly? ExitDate { get; init; }
}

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

public sealed record EmployeeFilter(string? Search = null, string? Department = null, string? Status = null);
public sealed record Page<T>(IReadOnlyList<T> Items, int Total);

/// <summary>
/// Bank and statutory identity for one person. Full numbers are encrypted with ISecretBox;
/// only the last four characters are stored readable. AccountFingerprint is a keyed hash that
/// lets payroll spot two people sharing one account without decrypting anything.
/// </summary>
public sealed record PayDetails(Guid Id, Guid TenantId, string EmployeeCode) : ITenantOwned
{
    public string BankName { get; init; } = "";
    public string Ifsc { get; init; } = "";
    public string AccountCipher { get; init; } = "";
    public string AccountLast4 { get; init; } = "";
    public string AccountFingerprint { get; init; } = "";
    public string PanCipher { get; init; } = "";
    public string PanLast4 { get; init; } = "";
    public string UanCipher { get; init; } = "";
    public string UanLast4 { get; init; } = "";
    public string EsiCipher { get; init; } = "";
    public string EsiLast4 { get; init; } = "";
    public DateTimeOffset UpdatedAt { get; init; }

    public bool HasBankAccount => AccountCipher != "" && Ifsc != "";
}

/// <summary>
/// An identity document. PAN and similar numbers are encrypted; an Aadhaar number is only ever kept masked.
/// </summary>
public sealed record EmployeeDocument(Guid Id, Guid TenantId, string EmployeeCode, string DocType,
    string MaskedNumber, string FileName, string Status) : ITenantOwned
{
    public string NumberCipher { get; init; } = "";
    public DateOnly? ExpiresOn { get; init; }
}

public static class DocumentRules
{
    public static readonly string[] Types = ["PAN", "Aadhaar", "Passport", "Driving licence", "Voter ID", "Bank proof", "Degree", "Offer letter", "Other"];
    public const string Pending = "PendingVerification";
    public static readonly string[] Decisions = ["Verified", "Rejected"];
    public static bool KeepOnlyMasked(string docType) => docType.Equals("Aadhaar", StringComparison.OrdinalIgnoreCase);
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
