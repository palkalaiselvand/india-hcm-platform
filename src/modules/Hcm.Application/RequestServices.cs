using Hcm.Domain;

namespace Hcm.Application;

/// <summary>Who may see and decide other people's requests, in one place.</summary>
public static class Team
{
    /// <summary>HR and owners decide for everyone, a manager for their own reports, and nobody for themselves.</summary>
    public static bool CanDecide(Actor me, Employee person) =>
        me.Can(Permissions.LeaveApprove) && !me.Is(person.EmployeeCode)
        && (me.Can(Permissions.EmployeeWrite) || me.Is(person.ManagerEmployeeCode));

    /// <summary>HR, payroll and auditors see everyone's requests. A manager sees their reports' and their own.</summary>
    public static bool CanSee(Actor me, Employee person) =>
        me.Can(Permissions.EmployeeWrite) || me.Can(Permissions.PayrollRead) || me.Can(Permissions.AuditRead)
        || me.Is(person.EmployeeCode) || me.Is(person.ManagerEmployeeCode);

    public static async Task<Employee> MustDecide(IPeopleStore people, Actor me, string employeeCode)
    {
        var person = await people.FindEmployeeByCode(me.TenantId, employeeCode) ?? throw Rule.NotFound();
        if (me.Is(employeeCode)) throw Rule.Forbidden("Someone else has to decide your own request.");
        if (!CanDecide(me, person)) throw Rule.Forbidden($"Only {person.FullName}’s manager or HR can decide this.");
        return person;
    }

    public static string MustBeDecision(string? value) => RequestStatus.IsDecision(value) ? value!
        : throw Rule.Invalid("Choose Approved or Rejected.", "decision");
}

/// <summary>Messages people see under the bell. They are also emailed when SMTP is set up.</summary>
public sealed class Notifier(IPlatformStore platform)
{
    public Task Tell(Guid tenantId, string email, string subject, string body) => platform.AddNotification(Message(tenantId, email, subject, body));
    public static Notification Message(Guid tenantId, string email, string subject, string body) =>
        new(Guid.NewGuid(), tenantId, email, subject, body, "email", "Queued", DateTimeOffset.UtcNow);
}

public sealed record LeaveBalance(string LeaveType, decimal Quota, decimal Used, decimal Waiting)
{
    public decimal Balance => Quota - Used;
}

/// <summary>Leave, clock-in and attendance corrections, for a person themselves or for HR acting for them.</summary>
public sealed class TimeService(ITimeStore time, IPeopleStore people, ITenantStore tenants, PayrollService payroll,
    IAuditStore audit, Notifier notifier)
{
    private async Task<Employee> Working(Guid tenantId, string code)
    {
        var person = await people.FindEmployeeByCode(tenantId, code) ?? throw Rule.NotFound("We couldn’t find that person.");
        return person.Status == EmployeeStatus.Exited ? throw Rule.Conflict($"{person.FullName} has left the company.") : person;
    }

    private async Task<(HashSet<DateOnly> Holidays, TenantSettings Settings)> Calendar(Guid tenantId) =>
        ((await time.ListHolidays(tenantId)).Select(h => h.Date).ToHashSet(), await tenants.GetSettings(tenantId));

    public async Task<int> WorkingDaysBetween(Guid tenantId, DateOnly from, DateOnly to)
    {
        var (holidays, settings) = await Calendar(tenantId);
        return WorkingDays.Between(from, to, holidays, settings.Weekend);
    }

    /// <summary>Balances for a calendar year. Leave across new year counts in each year for the days that fall in it.</summary>
    public async Task<IReadOnlyList<LeaveBalance>> Balances(Guid tenantId, string code, int year)
    {
        var (holidays, settings) = await Calendar(tenantId);
        var (start, end) = (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        var leave = (await time.ListLeave(tenantId, code)).Where(l => l.From <= end && l.To >= start).ToList();
        decimal Sum(string type, string status) => leave.Where(l => l.LeaveType == type && l.Status == status).Sum(l =>
            l.From >= start && l.To <= end ? l.Days
            : WorkingDays.Between(l.From < start ? start : l.From, l.To > end ? end : l.To, holidays, settings.Weekend));
        return LeavePolicy.AnnualQuota.Select(q =>
            new LeaveBalance(q.Key, q.Value, Sum(q.Key, RequestStatus.Approved), Sum(q.Key, RequestStatus.Pending))).ToList();
    }

    public async Task<LeaveRequest> RequestLeave(Guid tenantId, string code, string? type, DateOnly from, DateOnly to, string? reason)
    {
        var person = await Working(tenantId, code);
        new Checks().OneOf(type, [.. LeavePolicy.AnnualQuota.Keys], "leaveType", "Leave type")
            .That(from != default, "from", "Choose the first day.")
            .That(to >= from, "to", "The last day can’t be before the first day.")
            .That(to.DayNumber - from.DayNumber <= 366, "to", "Leave can’t be longer than a year.")
            .That(from >= person.JoiningDate, "from", $"{person.FullName} joined on {person.JoiningDate:d MMMM yyyy}.")
            .Optional(reason, "reason").ThrowIfFailed();
        var days = await WorkingDaysBetween(tenantId, from, to);
        if (days == 0) throw Rule.Invalid("There are no working days in these dates. They are weekends or holidays.", "to");
        var clash = (await time.ListLeave(tenantId, person.EmployeeCode))
            .FirstOrDefault(l => l.Status is RequestStatus.Pending or RequestStatus.Approved && l.From <= to && from <= l.To);
        if (clash is not null) throw Rule.Conflict($"This overlaps {clash.LeaveType.ToLowerInvariant()} leave from {Dates(clash.From, clash.To)}.");
        await CheckBalance(tenantId, person.EmployeeCode, type!, from, to);
        await CheckPayIsOpen(tenantId, type!, from, to);
        var item = new LeaveRequest(Guid.NewGuid(), tenantId, person.EmployeeCode, type!, from, to, days, reason?.Trim() ?? "", RequestStatus.Pending)
            { RequestedAt = DateTimeOffset.UtcNow };
        await time.SaveLeave(item);
        await TellManager(person, $"{person.FullName} asked for leave", $"{type} leave, {Dates(from, to)}. {days} working {(days == 1 ? "day" : "days")}.");
        return item;
    }

    private async Task CheckBalance(Guid tenantId, string code, string type, DateOnly from, DateOnly to)
    {
        if (type == LeavePolicy.Unpaid) return;
        for (var year = from.Year; year <= to.Year; year++)
        {
            var start = from.Year == year ? from : new DateOnly(year, 1, 1);
            var end = to.Year == year ? to : new DateOnly(year, 12, 31);
            var needed = await WorkingDaysBetween(tenantId, start, end);
            var balance = (await Balances(tenantId, code, year)).First(b => b.LeaveType == type);
            var left = balance.Balance - balance.Waiting;
            if (needed > left)
                throw Rule.Invalid($"Only {Math.Max(0, left):0.#} {type.ToLowerInvariant()} {(left == 1 ? "day is" : "days are")} left in {year}. Take fewer days or choose another type.", "leaveType");
        }
    }

    /// <summary>Unpaid days change pay, so they are refused once that month's payroll has gone for approval.</summary>
    private async Task CheckPayIsOpen(Guid tenantId, string type, DateOnly from, DateOnly to)
    {
        if (type != LeavePolicy.Unpaid && !(await tenants.GetSettings(tenantId)).UnrecordedDaysAreUnpaid) return;
        if (await payroll.LockedRunCovering(tenantId, from, to) is { } run)
            throw Rule.Conflict($"{PayMonth.Label(run.Month)} payroll is already {PayrollService.Describe(run.Status)}, so this can’t change that month’s pay.");
    }

    public async Task<LeaveRequest> DecideLeave(Actor me, Guid id, string? decision, string? note)
    {
        Team.MustBeDecision(decision);
        var item = await time.FindLeave(me.TenantId, id) ?? throw Rule.NotFound();
        var person = await Team.MustDecide(people, me, item.EmployeeCode);
        if (item.Status != RequestStatus.Pending) throw Rule.Conflict($"This request is already {item.Status.ToLowerInvariant()}.");
        if (decision == RequestStatus.Approved) await CheckPayIsOpen(me.TenantId, item.LeaveType, item.From, item.To);
        var updated = item with { Status = decision!, DecidedBy = me.UserId, DecidedByName = me.FullName, DecidedAt = DateTimeOffset.UtcNow, DecisionNote = Note(note) };
        await time.SaveLeave(updated);
        await Tell(person, decision!, $"{item.LeaveType} leave, {Dates(item.From, item.To)}", note);
        await audit.AddAudit(me.Audit($"leave.{decision!.ToLowerInvariant()}", "LeaveRequest", id.ToString(),
            $"{item.LeaveType} leave {Word(decision!)} for {person.FullName}", Dates(item.From, item.To)));
        return updated;
    }

    /// <summary>Takes a decision back, so it can be made again.</summary>
    public async Task<LeaveRequest> ReopenLeave(Actor me, Guid id)
    {
        var item = await time.FindLeave(me.TenantId, id) ?? throw Rule.NotFound();
        var person = await Team.MustDecide(people, me, item.EmployeeCode);
        if (!RequestStatus.IsDecision(item.Status)) throw Rule.Conflict("There is no decision to undo.");
        if (item.Status == RequestStatus.Approved) await CheckPayIsOpen(me.TenantId, item.LeaveType, item.From, item.To);
        var updated = item with { Status = RequestStatus.Pending, DecidedBy = null, DecidedByName = "", DecidedAt = null, DecisionNote = "" };
        await time.SaveLeave(updated);
        await notifier.Tell(me.TenantId, person.Email, "Your leave is waiting again", $"The decision on {item.LeaveType.ToLowerInvariant()} leave, {Dates(item.From, item.To)}, was taken back.");
        await audit.AddAudit(me.Audit("leave.reopened", "LeaveRequest", id.ToString(), $"Leave decision undone for {person.FullName}", Dates(item.From, item.To)));
        return updated;
    }

    public async Task<LeaveRequest> CancelLeave(Actor me, Guid id)
    {
        var item = await time.FindLeave(me.TenantId, id);
        if (item is null || !me.Is(item.EmployeeCode)) throw Rule.NotFound();
        if (item.Status is not (RequestStatus.Pending or RequestStatus.Approved)) throw Rule.Conflict($"This request is already {item.Status.ToLowerInvariant()}.");
        if (item.Status == RequestStatus.Approved)
        {
            if (item.From <= IndiaTime.Today()) throw Rule.Conflict("This leave has started. Ask your manager or HR to change it.");
            await CheckPayIsOpen(me.TenantId, item.LeaveType, item.From, item.To);
        }
        var updated = item with { Status = RequestStatus.Cancelled };
        await time.SaveLeave(updated);
        await audit.AddAudit(me.Audit("leave.cancelled", "LeaveRequest", id.ToString(), $"{me.FullName} cancelled leave", Dates(item.From, item.To)));
        return updated;
    }

    // ---- Clocking in ----
    public async Task<AttendanceRecord> ClockIn(Guid tenantId, string code, string? source)
    {
        var person = await Working(tenantId, code);
        var today = IndiaTime.Today();
        var existing = await time.FindAttendance(tenantId, person.EmployeeCode, today);
        if (existing is { CheckIn: not null, CheckOut: null }) throw Rule.Conflict("You’re already clocked in today.");
        // Clocking in again after a break keeps the first punch of the day.
        var record = existing is null
            ? new AttendanceRecord(Guid.NewGuid(), tenantId, person.EmployeeCode, today, DateTimeOffset.UtcNow, null, "Present", Source(source))
            : existing with { CheckIn = existing.CheckIn ?? DateTimeOffset.UtcNow, CheckOut = null, Status = "Present" };
        await time.SaveAttendance(record);
        return record;
    }

    public async Task<AttendanceRecord> ClockOut(Guid tenantId, string code)
    {
        var person = await Working(tenantId, code);
        var existing = await time.FindAttendance(tenantId, person.EmployeeCode, IndiaTime.Today());
        if (existing?.CheckIn is null) throw Rule.Invalid("Clock in first.");
        if (existing.CheckOut is not null) throw Rule.Conflict("You’re already clocked out.");
        var updated = existing with { CheckOut = DateTimeOffset.UtcNow };
        await time.SaveAttendance(updated);
        return updated;
    }

    private static string Source(string? source) => source is "Web" or "Mobile" or "Biometric" ? source : "Web";

    public async Task<AttendanceRegularization> RequestFix(Guid tenantId, string code, DateOnly date, TimeOnly? checkIn, TimeOnly? checkOut, string? reason, bool byHr)
    {
        var person = await Working(tenantId, code);
        var today = IndiaTime.Today();
        new Checks().That(date != default && date <= today, "date", "Choose today or a day in the past.")
            .That(date >= person.JoiningDate, "date", $"{person.FullName} joined on {person.JoiningDate:d MMMM yyyy}.")
            .That(checkIn is null || checkOut is null || checkOut > checkIn, "checkOut", "The end time must be after the start time.")
            .Required(reason, "reason", "Say what happened in a few words.", 500).ThrowIfFailed();
        var settings = await tenants.GetSettings(tenantId);
        var locks = new DateOnly(date.Year, date.Month, Math.Min(settings.AttendanceLockDay, DateTime.DaysInMonth(date.Year, date.Month)));
        if (!byHr && date <= locks && today > locks)
            throw Rule.Conflict($"Attendance up to {locks:d MMMM} is locked. Ask HR to correct it.");
        if ((await time.ListRegularizations(tenantId, person.EmployeeCode)).Any(r => r.Date == date && r.Status == RequestStatus.Pending))
            throw Rule.Conflict("A correction for this day is already waiting for a decision.");
        await CheckAttendanceIsOpen(tenantId, person.EmployeeCode, date);
        var item = new AttendanceRegularization(Guid.NewGuid(), tenantId, person.EmployeeCode, date, reason!.Trim(), RequestStatus.Pending)
            { CheckIn = checkIn, CheckOut = checkOut, RequestedAt = DateTimeOffset.UtcNow };
        await time.SaveRegularization(item);
        await TellManager(person, $"{person.FullName} asked to fix attendance", $"{date:d MMMM}. {item.Reason}");
        return item;
    }

    private async Task CheckAttendanceIsOpen(Guid tenantId, string code, DateOnly date)
    {
        var settings = await tenants.GetSettings(tenantId);
        if (!settings.UnrecordedDaysAreUnpaid && (await time.FindAttendance(tenantId, code, date))?.Status != "Absent") return;
        if (await payroll.LockedRunCovering(tenantId, date, date) is { } run)
            throw Rule.Conflict($"{PayMonth.Label(run.Month)} payroll is already {PayrollService.Describe(run.Status)}, so this can’t change that month’s pay.");
    }

    public async Task<AttendanceRegularization> DecideFix(Actor me, Guid id, string? decision, string? note)
    {
        Team.MustBeDecision(decision);
        var item = await time.FindRegularization(me.TenantId, id) ?? throw Rule.NotFound();
        var person = await Team.MustDecide(people, me, item.EmployeeCode);
        if (item.Status != RequestStatus.Pending) throw Rule.Conflict($"This request is already {item.Status.ToLowerInvariant()}.");
        if (decision == RequestStatus.Approved)
        {
            await CheckAttendanceIsOpen(me.TenantId, item.EmployeeCode, item.Date);
            // A time in the request wins, then the real punch. The shift fills in only what nobody recorded.
            var existing = await time.FindAttendance(me.TenantId, item.EmployeeCode, item.Date);
            var shift = (await time.ListShifts(me.TenantId)).FirstOrDefault();
            DateTimeOffset At(TimeOnly t) => IndiaTime.At(item.Date, t);
            await time.SaveAttendance(new AttendanceRecord(existing?.Id ?? Guid.NewGuid(), me.TenantId, item.EmployeeCode, item.Date,
                item.CheckIn is { } a ? At(a) : existing?.CheckIn ?? At(shift?.Start ?? new TimeOnly(9, 0)),
                item.CheckOut is { } b ? At(b) : existing?.CheckOut ?? At(shift?.End ?? new TimeOnly(18, 0)), "Present", "Corrected"));
        }
        var updated = item with { Status = decision!, DecidedByName = me.FullName, DecisionNote = Note(note) };
        await time.SaveRegularization(updated);
        await Tell(person, decision!, $"Attendance fix for {item.Date:d MMMM}", note);
        await audit.AddAudit(me.Audit($"attendance.{decision!.ToLowerInvariant()}", "Attendance", id.ToString(),
            $"Attendance fix {Word(decision!)} for {person.FullName}", $"{item.Date:d MMMM yyyy}"));
        return updated;
    }

    private Task Tell(Employee person, string decision, string what, string? note) => notifier.Tell(person.TenantId, person.Email,
        decision == RequestStatus.Approved ? "Your request was approved" : "Your request was declined",
        $"{what}.{(string.IsNullOrWhiteSpace(note) ? "" : $" Note: {note.Trim()}")}");

    private async Task TellManager(Employee person, string subject, string body)
    {
        if (person.ManagerEmployeeCode is { } code && await people.FindEmployeeByCode(person.TenantId, code) is { } manager)
            await notifier.Tell(person.TenantId, manager.Email, subject, body);
    }

    internal static string Note(string? note) => note is { Length: > 500 } ? throw Rule.Invalid("Keep the note under 500 characters.", "note") : note?.Trim() ?? "";
    internal static string Word(string decision) => decision == RequestStatus.Approved ? "approved" : "declined";
    public static string Dates(DateOnly from, DateOnly to) => from == to ? $"{from:d MMMM}"
        : from.Month == to.Month && from.Year == to.Year ? $"{from:%d} to {to:d MMMM}" : $"{from:d MMMM} to {to:d MMMM}";
}

public sealed class ExpenseService(IPayrollStore payroll, IPeopleStore people, IAuditStore audit, Notifier notifier)
{
    public async Task<ExpenseClaim> Submit(Guid tenantId, string code, string? category, decimal amount, DateOnly date, string? description)
    {
        var person = await people.FindEmployeeByCode(tenantId, code) ?? throw Rule.NotFound("We couldn’t find that person.");
        var today = IndiaTime.Today();
        new Checks().OneOf(category, ExpenseRules.Categories, "category", "Category")
            .That(amount > 0, "amount", "Enter an amount above zero.").Money(amount, "amount", 1_000_000)
            .That(decimal.Round(amount, 2) == amount, "amount", "Use at most two decimal places.")
            .That(date <= today, "expenseDate", "This date is in the future.")
            .That(date > today.AddYears(-1), "expenseDate", "Claims can go back one year.")
            .Optional(description, "description").ThrowIfFailed();
        var claim = new ExpenseClaim(Guid.NewGuid(), tenantId, person.EmployeeCode, category!, amount, date, description?.Trim() ?? "", RequestStatus.Pending)
            { RequestedAt = DateTimeOffset.UtcNow };
        await payroll.SaveExpense(claim);
        if (person.ManagerEmployeeCode is { } m && await people.FindEmployeeByCode(tenantId, m) is { } manager)
            await notifier.Tell(tenantId, manager.Email, $"{person.FullName} sent a claim", $"{category}, {PayrollService.Rupees(amount)}.");
        return claim;
    }

    public async Task<ExpenseClaim> Decide(Actor me, Guid id, string? decision, string? note)
    {
        Team.MustBeDecision(decision);
        var claim = await payroll.FindExpense(me.TenantId, id) ?? throw Rule.NotFound();
        var person = await Team.MustDecide(people, me, claim.EmployeeCode);
        if (claim.Status != RequestStatus.Pending) throw Rule.Conflict($"This claim is already {claim.Status.ToLowerInvariant()}.");
        var updated = claim with { Status = decision!, DecidedBy = me.UserId, DecidedByName = me.FullName, DecidedAt = DateTimeOffset.UtcNow, DecisionNote = TimeService.Note(note) };
        await payroll.SaveExpense(updated);
        await notifier.Tell(me.TenantId, person.Email, $"Your claim was {TimeService.Word(decision!)}",
            $"{claim.Category}, {PayrollService.Rupees(claim.Amount)}.{(decision == RequestStatus.Approved ? " It’s paid with your next salary." : "")}{(string.IsNullOrWhiteSpace(note) ? "" : $" Note: {note.Trim()}")}");
        await audit.AddAudit(me.Audit($"expense.{decision!.ToLowerInvariant()}", "ExpenseClaim", id.ToString(),
            $"Claim {TimeService.Word(decision!)} for {person.FullName}", $"{claim.Category}, {PayrollService.Rupees(claim.Amount)}"));
        return updated;
    }

    public async Task<ExpenseClaim> Reopen(Actor me, Guid id)
    {
        var claim = await payroll.FindExpense(me.TenantId, id) ?? throw Rule.NotFound();
        var person = await Team.MustDecide(people, me, claim.EmployeeCode);
        if (claim.PaidMonth is { } month) throw Rule.Conflict($"This claim is already in {PayMonth.Label(month)} payroll.");
        if (!RequestStatus.IsDecision(claim.Status)) throw Rule.Conflict("There is no decision to undo.");
        var updated = claim with { Status = RequestStatus.Pending, DecidedBy = null, DecidedByName = "", DecidedAt = null, DecisionNote = "" };
        await payroll.SaveExpense(updated);
        await audit.AddAudit(me.Audit("expense.reopened", "ExpenseClaim", id.ToString(), $"Claim decision undone for {person.FullName}", $"{claim.Category}, {PayrollService.Rupees(claim.Amount)}"));
        return updated;
    }

    public async Task<ExpenseClaim> Cancel(Actor me, Guid id)
    {
        var claim = await payroll.FindExpense(me.TenantId, id);
        if (claim is null || !me.Is(claim.EmployeeCode)) throw Rule.NotFound();
        if (claim.Status != RequestStatus.Pending) throw Rule.Conflict($"This claim is already {claim.Status.ToLowerInvariant()}.");
        var updated = claim with { Status = RequestStatus.Cancelled };
        await payroll.SaveExpense(updated);
        return updated;
    }
}
