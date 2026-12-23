namespace Hcm.Domain;

public sealed record Goal(Guid Id, Guid TenantId, string EmployeeCode, string Title,
    string Description, int Weightage, int Progress, string Status, DateOnly DueDate) : ITenantOwned;
public sealed record PerformanceReview(Guid Id, Guid TenantId, string EmployeeCode, string Cycle,
    int SelfRating, int ManagerRating, string Comments, string Status) : ITenantOwned;

public sealed record ExpenseClaim(Guid Id, Guid TenantId, string EmployeeCode, string Category,
    decimal Amount, DateOnly ExpenseDate, string Description, string Status) : ITenantOwned
{
    public DateTimeOffset? RequestedAt { get; init; }
    public Guid? DecidedBy { get; init; }
    public string DecidedByName { get; init; } = "";
    public DateTimeOffset? DecidedAt { get; init; }
    public string DecisionNote { get; init; } = "";
    /// <summary>The payroll month (yyyy-MM) this claim was paid in.</summary>
    public string? PaidMonth { get; init; }
}

public static class ExpenseRules
{
    public static readonly string[] Categories = ["Travel", "Food", "Equipment", "Training", "Other"];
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
