namespace Hcm.Domain;

public static class RequestStatus
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";
    public const string Paid = "Paid";
    public static bool IsDecision(string? value) => value is Approved or Rejected;
}

public sealed record LeaveRequest(Guid Id, Guid TenantId, string EmployeeCode, string LeaveType,
    DateOnly From, DateOnly To, decimal Days, string Reason, string Status) : ITenantOwned
{
    public DateTimeOffset? RequestedAt { get; init; }
    public Guid? DecidedBy { get; init; }
    public string DecidedByName { get; init; } = "";
    public DateTimeOffset? DecidedAt { get; init; }
    public string DecisionNote { get; init; } = "";
}

public sealed record AttendanceRecord(Guid Id, Guid TenantId, string EmployeeCode, DateOnly Date,
    DateTimeOffset? CheckIn, DateTimeOffset? CheckOut, string Status, string Source) : ITenantOwned;

public sealed record AttendanceRegularization(Guid Id, Guid TenantId, string EmployeeCode,
    DateOnly Date, string Reason, string Status) : ITenantOwned
{
    public TimeOnly? CheckIn { get; init; }
    public TimeOnly? CheckOut { get; init; }
    public DateTimeOffset? RequestedAt { get; init; }
    public string DecidedByName { get; init; } = "";
    public string DecisionNote { get; init; } = "";
}

public static class LeavePolicy
{
    public const string Unpaid = "Unpaid";
    public static readonly IReadOnlyDictionary<string, decimal> AnnualQuota =
        new Dictionary<string, decimal> { ["Casual"] = 12, ["Sick"] = 12, ["Earned"] = 15, [Unpaid] = 0 };
}

public sealed record Holiday(Guid Id, Guid TenantId, DateOnly Date, string Name, string Kind = "Public") : ITenantOwned;
public sealed record Shift(Guid Id, Guid TenantId, string Name, TimeOnly Start, TimeOnly End,
    int GraceMinutes = 15) : ITenantOwned;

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

public static class WeekendDays
{
    public const string SaturdayAndSunday = "SaturdayAndSunday";
    public const string SundayOnly = "SundayOnly";
    public static readonly string[] All = [SaturdayAndSunday, SundayOnly];
    public static bool IsOff(DateOnly day, string weekend) =>
        day.DayOfWeek == DayOfWeek.Sunday || (weekend != SundayOnly && day.DayOfWeek == DayOfWeek.Saturday);
}

public static class WorkingDays
{
    public static IEnumerable<DateOnly> In(DateOnly from, DateOnly to, IReadOnlySet<DateOnly> holidays,
        string weekend = WeekendDays.SaturdayAndSunday)
    {
        for (var d = from; d <= to; d = d.AddDays(1))
            if (!WeekendDays.IsOff(d, weekend) && !holidays.Contains(d))
                yield return d;
    }

    public static int Between(DateOnly from, DateOnly to, IReadOnlySet<DateOnly> holidays,
        string weekend = WeekendDays.SaturdayAndSunday) => In(from, to, holidays, weekend).Count();
}
