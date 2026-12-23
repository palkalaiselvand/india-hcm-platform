namespace Hcm.Domain;

/// <summary>Every tenant-owned entity carries TenantId. No exceptions.</summary>
public interface ITenantOwned { Guid TenantId { get; } }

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

public static class Masking
{
    /// <summary>Shows the last four characters only, for example ABCDE1234F becomes XXXXXX234F.</summary>
    public static string Mask(string value)
    {
        var v = Compact(value);
        if (v.Length <= 4) return "XXXX";
        return new string('X', v.Length - 4) + v[^4..];
    }

    public static string Last4(string value)
    {
        var v = Compact(value);
        return v.Length <= 4 ? "" : v[^4..];
    }

    public static string Compact(string value) => value.Replace(" ", "").Replace("-", "").ToUpperInvariant();
}

/// <summary>Dates that people see are Indian dates, whatever time zone the server runs in.</summary>
public static class IndiaTime
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(5.5);
    public static DateOnly Today(DateTimeOffset? now = null) =>
        DateOnly.FromDateTime((now ?? DateTimeOffset.UtcNow).ToOffset(Offset).DateTime);
    public static DateTimeOffset At(DateOnly date, TimeOnly time) => new(date.ToDateTime(time), Offset);
}

/// <summary>
/// One line in the append-only audit trail. Title and Detail are shown to people with audit.read
/// and never contain full PAN, bank or UAN numbers.
/// </summary>
public sealed record AuditEntry(
    Guid Id, Guid TenantId, Guid ActorUserId, string Action, string Entity, string EntityId,
    DateTimeOffset At, string Title = "", string Detail = "", string ActorName = "") : ITenantOwned
{
    public string Area => AuditAreas.Prefixes.FirstOrDefault(a => a.Value.Contains(Action.Split('.')[0])).Key ?? AuditAreas.Workspace;
}

/// <summary>Groups audit actions for the filter on the audit screen, by the word before the dot.</summary>
public static class AuditAreas
{
    public const string Workspace = "Workspace";
    public static readonly IReadOnlyDictionary<string, string[]> Prefixes = new Dictionary<string, string[]>
    {
        ["Payroll"] = ["payroll", "tax", "salary", "compliance", "expense"],
        ["Security"] = ["auth", "mfa", "user", "api-key", "webhook", "settings", "paydetails"],
        ["People"] = ["employee", "onboarding", "leave", "attendance", "document", "goal", "review", "candidate", "job",
            "asset", "department", "location", "holiday", "shift"],
    };
}
