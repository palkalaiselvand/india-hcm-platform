using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record DecisionRequest(string? Decision, string? Note = null);
public sealed record HolidayRequest(DateOnly Date, string? Name, string? Kind);
public sealed record ShiftRequest(string? Name, TimeOnly Start, TimeOnly End, int? GraceMinutes);

/// <summary>Leave and attendance of other people. A person's own are under /me.</summary>
public static class TimeEndpoints
{
    public static void MapTime(this RouteGroupBuilder api)
    {
        var leave = api.MapGroup("/leave");
        leave.MapGet("", async (string? status, Actor me, ITimeStore time, IPeopleStore people) =>
        {
            var visible = await Visible(me, people);
            return (await time.ListLeave(me.TenantId)).Where(l => visible.ContainsKey(l.EmployeeCode) && (string.IsNullOrWhiteSpace(status) || l.Status.Equals(status, StringComparison.OrdinalIgnoreCase)));
        }).Needs(Permissions.EmployeeRead);
        leave.MapPost("", async (LeaveBody body, Actor me, TimeService service, IAuditStore audit) =>
        {
            var item = await service.RequestLeave(me.TenantId, body.EmployeeCode ?? "", body.LeaveType, body.From, body.To, body.Reason);
            await audit.AddAudit(me.Audit("leave.requested", "LeaveRequest", item.Id.ToString(), $"Leave entered for {item.EmployeeCode}", TimeService.Dates(item.From, item.To)));
            return Results.Created($"/api/v1/leave/{item.Id}", item);
        }).Needs(Permissions.EmployeeWrite);
        leave.MapPost("/{id:guid}/decision", (Guid id, DecisionRequest body, Actor me, TimeService service) => service.DecideLeave(me, id, body.Decision, body.Note)).Needs(Permissions.LeaveApprove);
        leave.MapPost("/{id:guid}/reopen", (Guid id, Actor me, TimeService service) => service.ReopenLeave(me, id)).Needs(Permissions.LeaveApprove);
        leave.MapGet("/balance/{employeeCode}", async (string employeeCode, int? year, Actor me, TimeService service, IPeopleStore people) =>
        {
            var person = await people.FindEmployeeByCode(me.TenantId, employeeCode);
            return person is null || !Team.CanSee(me, person) ? throw Rule.NotFound() : await service.Balances(me.TenantId, person.EmployeeCode, year ?? IndiaTime.Today().Year);
        }).Needs(Permissions.EmployeeRead);
        leave.MapGet("/accrual/{employeeCode}", async (string employeeCode, Actor me, TimeService service, IPeopleStore people) =>
        {
            var person = await people.FindEmployeeByCode(me.TenantId, employeeCode);
            if (person is null || !Team.CanSee(me, person)) throw Rule.NotFound();
            var today = IndiaTime.Today();
            var start = person.JoiningDate.Year == today.Year ? person.JoiningDate : new DateOnly(today.Year, 1, 1);
            var months = person.JoiningDate > today ? 0 : today.Month - start.Month + 1;
            return (await service.Balances(me.TenantId, person.EmployeeCode, today.Year)).Select(b =>
            {
                var accrued = Math.Round(b.Quota * months / 12m, 1);
                return new { leaveType = b.LeaveType, annualQuota = b.Quota, accrued, used = b.Used, balance = accrued - b.Used };
            });
        }).Needs(Permissions.EmployeeRead);

        var attendance = api.MapGroup("/attendance");
        attendance.MapGet("", async (DateOnly? date, DateOnly? from, DateOnly? to, Actor me, ITimeStore time, IPeopleStore people) =>
        {
            var end = to ?? date ?? IndiaTime.Today(); var start = from ?? date ?? end;
            if (end.DayNumber - start.DayNumber > 92) throw Rule.Invalid("Choose at most three months.", "from");
            var visible = await Visible(me, people);
            return (await time.ListAttendance(me.TenantId, start, end)).Where(a => visible.ContainsKey(a.EmployeeCode));
        }).Needs(Permissions.EmployeeRead);
        attendance.MapPost("/clock-in", (ClockBody body, Actor me, TimeService service) => service.ClockIn(me.TenantId, body.EmployeeCode ?? "", body.Source)).Needs(Permissions.EmployeeWrite);
        attendance.MapPost("/clock-out", (ClockBody body, Actor me, TimeService service) => service.ClockOut(me.TenantId, body.EmployeeCode ?? "")).Needs(Permissions.EmployeeWrite);
        attendance.MapPost("/regularize", async (FixBody body, Actor me, TimeService service) =>
        {
            var item = await service.RequestFix(me.TenantId, body.EmployeeCode ?? "", body.Date, body.CheckIn, body.CheckOut, body.Reason, byHr: true);
            return Results.Created($"/api/v1/attendance/regularize/{item.Id}", item);
        }).Needs(Permissions.EmployeeWrite);
        attendance.MapPost("/regularize/{id:guid}/decision", (Guid id, DecisionRequest body, Actor me, TimeService service) => service.DecideFix(me, id, body.Decision, body.Note)).Needs(Permissions.LeaveApprove);

        api.MapGet("/holidays", async (int? year, Actor me, ITimeStore time) => await time.ListHolidays(me.TenantId, year)).Needs(Permissions.EmployeeRead);
        api.MapPost("/holidays", async (HolidayRequest body, Actor me, ITimeStore time, IAuditStore audit) =>
        {
            new Checks().Required(body.Name, "name", "Enter a name.", 80).That(body.Date.Year is >= 2000 and <= 2100, "date", "Choose a date.").OneOf(body.Kind ?? "Public", ["Public", "Optional"], "kind", "Kind").ThrowIfFailed();
            if ((await time.ListHolidays(me.TenantId, body.Date.Year)).Any(h => h.Date == body.Date && h.Name.Equals(body.Name!.Trim(), StringComparison.OrdinalIgnoreCase))) throw Rule.Conflict("This holiday is already in the calendar.");
            var holiday = new Holiday(Guid.NewGuid(), me.TenantId, body.Date, body.Name!.Trim(), body.Kind ?? "Public");
            await time.SaveHoliday(holiday);
            await audit.AddAudit(me.Audit("holiday.added", "Holiday", holiday.Id.ToString(), $"{holiday.Name} added", $"{holiday.Date:d MMMM yyyy}"));
            return Results.Created($"/api/v1/holidays/{holiday.Id}", holiday);
        }).Needs(Permissions.EmployeeWrite);
        api.MapPost("/holidays/seed-india/{year:int:range(2000,2100)}", async (int year, Actor me, ITimeStore time) =>
        {
            var existing = await time.ListHolidays(me.TenantId, year);
            foreach (var (date, name) in IndiaHolidays.ForYear(year))
                if (existing.All(h => h.Date != date || h.Name != name)) await time.SaveHoliday(new Holiday(Guid.NewGuid(), me.TenantId, date, name));
            return await time.ListHolidays(me.TenantId, year);
        }).Needs(Permissions.EmployeeWrite);

        api.MapGet("/shifts", async (Actor me, ITimeStore time) => await time.ListShifts(me.TenantId)).Needs(Permissions.EmployeeRead);
        api.MapPost("/shifts", async (ShiftRequest body, Actor me, ITimeStore time, IAuditStore audit) =>
        {
            new Checks().Required(body.Name, "name", "Enter a name.", 80).That(body.Start != body.End, "end", "The end time must differ from the start time.")
                .That(body.GraceMinutes is null or >= 0 and <= 120, "graceMinutes", "Choose 0 to 120 minutes.").ThrowIfFailed();
            var shift = new Shift(Guid.NewGuid(), me.TenantId, body.Name!.Trim(), body.Start, body.End, body.GraceMinutes ?? 15);
            await time.SaveShift(shift);
            await audit.AddAudit(me.Audit("shift.added", "Shift", shift.Id.ToString(), $"{shift.Name} shift added"));
            return Results.Created($"/api/v1/shifts/{shift.Id}", shift);
        }).Needs(Permissions.EmployeeWrite);
    }

    /// <summary>The people whose requests this person may see, by employee code.</summary>
    public static async Task<Dictionary<string, Employee>> Visible(Actor me, IPeopleStore people) =>
        (await people.ListEmployees(me.TenantId)).Where(e => Team.CanSee(me, e)).ToDictionary(e => e.EmployeeCode, StringComparer.OrdinalIgnoreCase);
}
