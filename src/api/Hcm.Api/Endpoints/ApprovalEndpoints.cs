using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

/// <summary>Everything waiting for the signed-in person, and the numbers on their home page.</summary>
public static class ApprovalEndpoints
{
    public sealed record Fact(string Label, string Value);
    public sealed record Approval(Guid Id, string Kind, string Name, string? EmployeeCode, string Title, string Short, string Reason,
        DateTimeOffset? RequestedAt, bool Urgent, IReadOnlyList<Fact> Facts);

    public static void MapApprovals(this RouteGroupBuilder api)
    {
        // Open to everyone signed in: the list is empty for people who decide nothing.
        api.MapGet("/approvals", async (Actor me, IPeopleStore people, ITimeStore time, IPayrollStore payroll, ITenantStore tenants, PayrollFlow flow) =>
            new { items = await Waiting(me, people, time, payroll, tenants) });
        api.MapGet("/approvals/count", async (Actor me, IPeopleStore people, ITimeStore time, IPayrollStore payroll, ITenantStore tenants) =>
            new { count = (await Waiting(me, people, time, payroll, tenants)).Count });
        // ChangeService checks the permission for the kind of change, and that nobody decides their own.
        api.MapPost("/changes/{id:guid}/decision", async (Guid id, DecisionRequest body, Actor me, ChangeService changes) =>
        {
            var c = await changes.Decide(me, id, body.Decision, body.Note);
            return new { c.Id, c.Status, c.DecidedByName };
        }).Needs(Permissions.PayrollApprove, Permissions.PayDetailsManage, Permissions.TaxManage);
        api.MapPost("/changes/{id:guid}/withdraw", async (Guid id, Actor me, ChangeService changes) => new { (await changes.Withdraw(me, id)).Status });
        api.MapGet("/home", Home);
    }

    private static async Task<IReadOnlyList<Approval>> Waiting(Actor me, IPeopleStore people, ITimeStore time, IPayrollStore payroll, ITenantStore tenants)
    {
        var items = new List<Approval>();
        static string On(DateTimeOffset? at) => at is { } t ? $"{IndiaTime.Today(t):d MMMM}" : "Not recorded";
        static string Days(decimal n) => $"{n:0.#} {(n == 1 ? "day" : "days")}";
        if (me.Can(Permissions.LeaveApprove))
        {
            var team = (await people.ListEmployees(me.TenantId)).Where(e => Team.CanDecide(me, e)).ToDictionary(e => e.EmployeeCode, StringComparer.OrdinalIgnoreCase);
            var names = (await people.ListEmployees(me.TenantId)).ToDictionary(e => e.EmployeeCode, StringComparer.OrdinalIgnoreCase);
            var leave = await time.ListLeave(me.TenantId);
            var today = IndiaTime.Today();
            foreach (var l in leave.Where(l => l.Status == RequestStatus.Pending && team.ContainsKey(l.EmployeeCode)))
            {
                var used = leave.Where(o => o.Status == RequestStatus.Approved && o.LeaveType == l.LeaveType && o.From.Year == l.From.Year && o.EmployeeCode.Equals(l.EmployeeCode, StringComparison.OrdinalIgnoreCase)).Sum(o => o.Days);
                var quota = LeavePolicy.AnnualQuota.GetValueOrDefault(l.LeaveType);
                var away = leave.Where(o => o.Status == RequestStatus.Approved && o.From <= l.To && o.To >= l.From && names.TryGetValue(o.EmployeeCode, out var p) && p.Department == team[l.EmployeeCode].Department)
                    .Select(o => names[o.EmployeeCode].FullName).Distinct().ToList();
                var facts = new List<Fact>();
                if (quota > 0) facts.Add(new($"{l.LeaveType} leave left", $"{quota - used:0.#} of {quota:0.#} days"));
                facts.Add(new("Also away then", away.Count == 0 ? "Nobody on their team" : string.Join(", ", away.Take(3)) + (away.Count > 3 ? $" and {away.Count - 3} more" : "")));
                facts.Add(new("Asked on", On(l.RequestedAt)));
                items.Add(new(l.Id, "Leave", team[l.EmployeeCode].FullName, l.EmployeeCode, $"{l.LeaveType} leave, {TimeService.Dates(l.From, l.To)}", Days(l.Days), l.Reason, l.RequestedAt, l.From.DayNumber - today.DayNumber <= 5, facts));
            }
            foreach (var c in (await payroll.ListExpenses(me.TenantId)).Where(c => c.Status == RequestStatus.Pending && team.ContainsKey(c.EmployeeCode)))
                items.Add(new(c.Id, "Expense", team[c.EmployeeCode].FullName, c.EmployeeCode, $"{c.Category}, {c.ExpenseDate:d MMMM}", PayrollService.Rupees(c.Amount), c.Description, c.RequestedAt, false,
                    [new("Amount", PayrollService.Rupees(c.Amount)), new("Paid with", "The next payroll"), new("Asked on", On(c.RequestedAt))]));
            foreach (var r in (await time.ListRegularizations(me.TenantId)).Where(r => r.Status == RequestStatus.Pending && team.ContainsKey(r.EmployeeCode)))
            {
                var punch = await time.FindAttendance(me.TenantId, r.EmployeeCode, r.Date);
                static string At(DateTimeOffset? t) => t is { } x ? x.ToOffset(IndiaTime.Offset).ToString("h:mm tt").ToLowerInvariant() : "Nothing recorded";
                items.Add(new(r.Id, "Attendance", team[r.EmployeeCode].FullName, r.EmployeeCode, $"Fix attendance, {r.Date:d MMMM}", r.CheckOut is { } o ? $"{o:h:mm tt}".ToLowerInvariant() : r.CheckIn is { } i ? $"{i:h:mm tt}".ToLowerInvariant() : "1 day", r.Reason, r.RequestedAt, false,
                    [new("Clocked in", At(punch?.CheckIn)), new("Clocked out", At(punch?.CheckOut)),
                     new("Asked for", $"{(r.CheckIn is { } a ? $"{a:h:mm tt}".ToLowerInvariant() : "no change")} to {(r.CheckOut is { } b ? $"{b:h:mm tt}".ToLowerInvariant() : "no change")}"), new("Asked on", On(r.RequestedAt))]));
            }
        }
        foreach (var c in (await payroll.ListChangeRequests(me.TenantId, RequestStatus.Pending)).Where(c => ChangeService.WhyNot(me, c) is null))
            items.Add(new(c.Id, c.Kind, c.Title, null, c.Detail, "", "", c.RequestedAt, false, [new("Asked by", c.RequestedByName), new("Asked on", On(c.RequestedAt))]));
        if (me.Can(Permissions.PayrollApprove))
        {
            var second = (await tenants.GetSettings(me.TenantId)).SecondApproverForPayroll;
            foreach (var r in (await payroll.ListPayrollRuns(me.TenantId)).Where(r => r is { Status: PayrollStatus.PendingApproval, Duplicate: false } && (!second || r.PreparedBy != me.UserId)))
                items.Add(new(r.Id, "Payroll", $"{PayMonth.Label(r.Month)} payroll", null, $"{r.EmployeeCount} people, {PayrollService.Rupees(r.TotalNet)} net", PayrollService.Rupees(r.TotalNet), "", r.SubmittedAt, true,
                    [new("Prepared by", r.PreparedByName), new("People", r.EmployeeCount.ToString()), new("Net pay", PayrollService.Rupees(r.TotalNet)), new("Sent on", On(r.SubmittedAt))]));
        }
        return items.OrderByDescending(i => i.Urgent).ThenBy(i => i.RequestedAt).ToList();
    }

    private static async Task<object> Home(Actor me, IPeopleStore people, ITimeStore time, IPayrollStore payroll, ITenantStore tenants, PayrollService service, PayrollFlow flow, ComplianceService compliance)
    {
        var today = IndiaTime.Today();
        var settings = await tenants.GetSettings(me.TenantId);
        var visible = await TimeEndpoints.Visible(me, people);
        var leave = (await time.ListLeave(me.TenantId)).Where(l => l.Status == RequestStatus.Approved && visible.ContainsKey(l.EmployeeCode)).ToList();
        var approvals = await Waiting(me, people, time, payroll, tenants);

        object? run = null, filing = null;
        if (me.Can(Permissions.PayrollRead))
        {
            var current = await PayrollEndpoints.CurrentRun(me.TenantId, payroll);
            run = await PayrollEndpoints.Headline(me, current, today, payroll, service, flow, settings);
            filing = (await compliance.Filings(me.TenantId, today)).FirstOrDefault(f => f.Status is "Overdue" or "Ready") is { } next ? new { next.Title, next.Due, next.Status } : null;
        }
        var joiners = me.Can(Permissions.EmployeeWrite) ? (await people.ListOnboarding(me.TenantId)).Where(o => o.Status != "Joined").OrderBy(o => o.JoiningDate).ToList() : [];
        var coming = (await time.ListHolidays(me.TenantId)).Where(h => h.Date >= today && h.Date <= today.AddDays(45)).Select(h => new { date = h.Date, text = h.Kind == "Public" ? $"{h.Name}, office closed" : $"{h.Name}, optional holiday" })
            .Concat(joiners.Where(j => j.JoiningDate >= today && j.JoiningDate <= today.AddDays(30)).GroupBy(j => (j.JoiningDate, j.Department))
                .Select(g => new { date = g.Key.JoiningDate, text = g.Count() == 1 ? $"{g.First().CandidateName} starts{(g.Key.Department == "" ? "" : $" in {g.Key.Department}")}" : $"{g.Count()} people start{(g.Key.Department == "" ? "" : $" in {g.Key.Department}")}" }))
            .Concat(visible.Values.Where(e => e.Status != EmployeeStatus.Exited && Anniversary(e.JoiningDate, today) is { } d && d <= today.AddDays(14) && d.Year > e.JoiningDate.Year)
                .Select(e => new { date = Anniversary(e.JoiningDate, today)!.Value, text = $"{e.FullName} completes {(Anniversary(e.JoiningDate, today)!.Value.Year - e.JoiningDate.Year) switch { 1 => "1 year", var y => $"{y} years" }} here" }))
            .Append(new { date = NextPayday(settings, today), text = "Payday" }).OrderBy(c => c.date).Take(6);
        return new
        {
            today, payday = NextPayday(settings, today), approvals = approvals.Count, nextApproval = approvals.FirstOrDefault(), payroll = run, filing,
            joiners = joiners.Where(j => j.JoiningDate <= today.AddDays(30)).Select(j => new { name = j.CandidateName, j.JoiningDate }),
            away = leave.Where(l => l.From <= today && l.To >= today).Select(l => new { name = visible[l.EmployeeCode].FullName, back = l.To.AddDays(1) }), comingUp = coming,
        };
    }

    private static DateOnly? Anniversary(DateOnly joined, DateOnly today)
    {
        var thisYear = joined.AddYears(today.Year - joined.Year);
        return thisYear >= today ? thisYear : joined.AddYears(today.Year - joined.Year + 1);
    }

    public static DateOnly NextPayday(TenantSettings settings, DateOnly today)
    {
        for (var month = new DateOnly(today.Year, today.Month, 1).AddMonths(-1); ; month = month.AddMonths(1))
            if (settings.PaydayFor(PayMonth.Of(month)) is var day && day >= today) return day;
    }
}
