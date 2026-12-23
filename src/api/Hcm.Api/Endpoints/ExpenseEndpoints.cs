using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public static class ExpenseEndpoints
{
    public static void MapExpenses(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/expenses");
        group.MapGet("", async (string? employeeCode, Actor me, IPayrollStore payroll, IPeopleStore people) =>
        {
            var visible = await TimeEndpoints.Visible(me, people);
            return Summary((await payroll.ListExpenses(me.TenantId, employeeCode)).Where(e => visible.ContainsKey(e.EmployeeCode)).ToList(), visible);
        }).Needs(Permissions.EmployeeRead);
        group.MapPost("", async (ExpenseBody body, Actor me, ExpenseService service) =>
        {
            var claim = await service.Submit(me.TenantId, body.EmployeeCode ?? "", body.Category, body.Amount, body.ExpenseDate, body.Description);
            return Results.Created($"/api/v1/expenses/{claim.Id}", claim);
        }).Needs(Permissions.EmployeeWrite);
        group.MapPost("/{id:guid}/decision", (Guid id, DecisionRequest body, Actor me, ExpenseService service) => service.Decide(me, id, body.Decision, body.Note)).Needs(Permissions.LeaveApprove);
        group.MapPost("/{id:guid}/reopen", (Guid id, Actor me, ExpenseService service) => service.Reopen(me, id)).Needs(Permissions.LeaveApprove);
    }

    public static object Summary(IReadOnlyList<ExpenseClaim> items, IReadOnlyDictionary<string, Employee>? people = null)
    {
        var yearStart = new DateOnly(IndiaTime.Today().Year, 1, 1);
        return new
        {
            items = items.Select(e => new
            {
                e.Id, e.EmployeeCode, employeeName = people?.GetValueOrDefault(e.EmployeeCode)?.FullName, department = people?.GetValueOrDefault(e.EmployeeCode)?.Department,
                e.Category, e.Amount, e.ExpenseDate, e.Description, e.Status, e.RequestedAt, e.DecidedByName, e.DecisionNote, e.PaidMonth,
            }),
            pendingTotal = items.Where(e => e.Status == RequestStatus.Pending).Sum(e => e.Amount),
            approvedTotal = items.Where(e => e.Status == RequestStatus.Approved).Sum(e => e.Amount),
            paidThisYear = items.Where(e => e.Status == RequestStatus.Paid && e.ExpenseDate >= yearStart).Sum(e => e.Amount),
        };
    }
}
