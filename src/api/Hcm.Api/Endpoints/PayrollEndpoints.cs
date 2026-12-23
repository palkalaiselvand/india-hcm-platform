using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record SalaryBody(string? EmployeeCode, decimal? MonthlyBasic, decimal? MonthlyHra, decimal? MonthlyAllowances, decimal? MonthlyPay,
    string? State, string? Regime, decimal? AnnualDeductions, DateOnly? EffectiveFrom, string? Reason);
public sealed record StructureRequest(decimal AnnualCtc, decimal? BasicPercent, decimal? HraPercentOfBasic);
public sealed record RunRequest(string? Month);
public sealed record IssueRequest(string? Key, string? Action);
public sealed record NoteRequest(string? Note);
public sealed record TaxCalcRequest(decimal AnnualGross, string? Regime, decimal? AnnualDeductions);

public static class PayrollEndpoints
{
    /// <summary>A payslip without its encrypted numbers. The raw record must never be sent.</summary>
    public static object View(Payslip p, PayrollRun run) => new
    {
        p.Id, p.EmployeeCode, p.Month, label = PayMonth.Label(p.Month), p.Gross, p.Pf, p.Esi, p.ProfessionalTax, p.Tds, p.Net, p.TaxRuleVersion, status = run.Status, paidAt = run.PaidAt,
        employeeName = p.Detail.EmployeeName, p.Detail.Designation, p.Detail.Department, p.Detail.DaysInMonth, p.Detail.PaidDays, p.Detail.UnpaidDays, p.Detail.FullMonthGross, p.Detail.Basic, p.Detail.Hra,
        p.Detail.Allowances, p.Detail.Reimbursements, p.Detail.State, p.Detail.Regime, p.Detail.BankName, accountEnding = p.Detail.AccountLast4, panEnding = p.Detail.PanLast4, uanEnding = p.Detail.UanLast4,
        p.Detail.OnHold, p.Detail.HoldReason, p.Detail.EmployerPf, p.Detail.EmployerEsi, p.Detail.JoinedOn, p.Detail.LeftOn,
    };
    private static object View(PayrollRun r) => new
    {
        r.Id, r.Month, label = PayMonth.Label(r.Month), r.Status, r.EmployeeCount, r.TotalGross, r.TotalNet, r.TaxRuleVersion, r.CreatedAt, r.PreparedByName, r.SubmittedAt, r.ApprovedByName, r.ApprovedAt,
        r.PaidAt, r.SharedAt, r.SentBackNote, r.Duplicate,
    };

    public static void MapPayroll(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/payroll");
        MapSalaries(group);
        group.MapGet("/home", Home).Needs(Permissions.PayrollRead);

        var runs = group.MapGroup("/runs");
        runs.MapGet("", async (Actor me, IPayrollStore payroll) => (await payroll.ListPayrollRuns(me.TenantId)).Select(View)).Needs(Permissions.PayrollRead);
        runs.MapPost("", async (RunRequest body, Actor me, PayrollFlow flow, IPayrollStore payroll) =>
        {
            var run = await flow.Prepare(me, body.Month);
            return Results.Created($"/api/v1/payroll/runs/{run.Id}", new { run = View(run), payslips = (await payroll.ListPayslips(me.TenantId, run.Id)).Select(p => View(p, run)) });
        }).Needs(Permissions.PayrollPrepare);
        runs.MapGet("/{id:guid}", Detail).Needs(Permissions.PayrollRead);
        runs.MapDelete("/{id:guid}", async (Guid id, Actor me, PayrollFlow flow) => { await flow.Discard(me, id); return Results.NoContent(); }).Needs(Permissions.PayrollPrepare);
        runs.MapGet("/{id:guid}/payslips", async (Guid id, Actor me, PayrollFlow flow, IPayrollStore payroll) =>
        {
            var run = await flow.Find(me, id);
            return (await payroll.ListPayslips(me.TenantId, id)).Select(p => View(p, run));
        }).Needs(Permissions.PayrollRead);
        runs.MapPost("/{id:guid}/decisions", async (Guid id, IssueRequest body, Actor me, PayrollFlow flow) => View(await flow.Decide(me, id, body.Key, body.Action))).Needs(Permissions.PayrollPrepare);
        runs.MapPost("/{id:guid}/submit", async (Guid id, Actor me, PayrollFlow flow) => View(await flow.Submit(me, id))).Needs(Permissions.PayrollPrepare);
        runs.MapPost("/{id:guid}/send-back", async (Guid id, NoteRequest body, Actor me, PayrollFlow flow) => View(await flow.SendBack(me, id, body.Note))).Needs(Permissions.PayrollApprove, Permissions.PayrollPrepare);
        runs.MapPost("/{id:guid}/approve", async (Guid id, Actor me, PayrollFlow flow) => View(await flow.Approve(me, id))).Needs(Permissions.PayrollApprove);
        runs.MapPost("/{id:guid}/paid", async (Guid id, Actor me, PayrollFlow flow) => View(await flow.MarkPaid(me, id))).Needs(Permissions.PayrollPrepare);
        runs.MapPost("/{id:guid}/share", async (Guid id, Actor me, PayrollFlow flow) => View(await flow.Share(me, id))).Needs(Permissions.PayrollPrepare);
    }

    private static void MapSalaries(RouteGroupBuilder group)
    {
        group.MapGet("/salaries", async (string? employeeCode, Actor me, IPayrollStore payroll) => await payroll.ListSalaries(me.TenantId, employeeCode)).Needs(Permissions.PayrollRead, Permissions.SalaryWrite);
        group.MapPost("/salaries", async (SalaryBody body, Actor me, ChangeService changes, IPayrollStore payroll, IPeopleStore people) =>
        {
            var person = await people.FindEmployeeByCode(me.TenantId, body.EmployeeCode ?? "") ?? throw Rule.NotFound("We couldn’t find that person.");
            var last = (await payroll.ListSalaries(me.TenantId, person.EmployeeCode)).LastOrDefault();
            var split = SalaryRules.Split(TaxEngine.Round(body.MonthlyPay ?? 0));
            var state = body.State ?? last?.State ?? (await people.ListLocations(me.TenantId)).FirstOrDefault(l => l.Name.Equals(person.Location, StringComparison.OrdinalIgnoreCase))?.State ?? "";
            var result = await changes.ReviseSalary(me, new SalaryAssignment(Guid.NewGuid(), me.TenantId, person.EmployeeCode,
                body.MonthlyPay is null ? body.MonthlyBasic ?? 0 : split.Basic, body.MonthlyPay is null ? body.MonthlyHra ?? 0 : split.Hra, body.MonthlyPay is null ? body.MonthlyAllowances ?? 0 : split.Allowances,
                state, body.Regime ?? last?.Regime ?? "New", body.AnnualDeductions ?? last?.AnnualDeductions ?? 0) { EffectiveFrom = body.EffectiveFrom ?? default, Reason = body.Reason ?? "" });
            return MeEndpoints.ChangeView(result);
        }).Needs(Permissions.SalaryWrite);
        group.MapPost("/structure", async (StructureRequest body, Actor me, IPayrollStore payroll) =>
        {
            new Checks().That(body.AnnualCtc > 0, "annualCtc", "Enter the yearly cost to company.").Money(body.AnnualCtc, "annualCtc", 1_000_000_000m)
                .That(body.BasicPercent is null or > 0 and <= 100, "basicPercent", "Choose between 1 and 100%.").That(body.HraPercentOfBasic is null or >= 0 and <= 100, "hraPercentOfBasic", "Choose between 0 and 100%.").ThrowIfFailed();
            return new SalaryStructure(body.AnnualCtc, body.BasicPercent ?? 50, body.HraPercentOfBasic ?? 40, Rules: await payroll.GetTaxRules(me.TenantId)).Breakup();
        }).Needs(Permissions.PayrollRead, Permissions.SalaryWrite);
    }

    /// <summary>The run people are working on: the newest one that is not finished, if any.</summary>
    public static async Task<PayrollRun?> CurrentRun(Guid tenantId, IPayrollStore payroll) =>
        (await payroll.ListPayrollRuns(tenantId)).Where(r => !r.Duplicate && r.SharedAt is null).MaxBy(r => r.Month);

    private static string MonthToRun(IEnumerable<PayrollRun> runs, DateOnly today) =>
        runs.Where(r => !r.Duplicate && PayrollStatus.IsFinal(r.Status)).MaxBy(r => r.Month) is { } last && string.CompareOrdinal(last.Month, PayMonth.Of(today)) >= 0
            ? PayMonth.Of(PayMonth.FirstDay(last.Month).AddMonths(1)) : PayMonth.Of(today);

    /// <summary>One line about the current month, for the home page and the payroll page.</summary>
    public static async Task<object> Headline(Actor me, PayrollRun? run, DateOnly today, IPayrollStore payroll, PayrollService service, PayrollFlow flow, TenantSettings settings)
    {
        var month = run?.Month ?? MonthToRun(await payroll.ListPayrollRuns(me.TenantId), today);
        var open = run?.Status == PayrollStatus.Preview ? (await service.Issues(run, await payroll.ListPayslips(me.TenantId, run.Id))).Count(i => i.Decision is null) : 0;
        return new
        {
            month, label = PayMonth.Label(month), payday = settings.PaydayFor(month), runId = run?.Id, status = run?.Status ?? "NotStarted", people = run?.EmployeeCount ?? 0, net = run?.TotalNet ?? 0, openItems = open, step = Step(run, open),
            approver = (await flow.Approvers(me)).FirstOrDefault()?.FullName, approvedBy = run?.ApprovedByName ?? "",
        };
    }

    /// <summary>1 lock attendance, 2 review, 3 second approval, 4 pay, 5 share, 6 finished.</summary>
    private static int Step(PayrollRun? run, int open) => run switch
    {
        null => 1, { Status: PayrollStatus.Preview } => 2, { Status: PayrollStatus.PendingApproval } => 3, { Status: PayrollStatus.Approved } => 4, { SharedAt: null } => 5, _ => 6,
    };

    private static async Task<object> Home(Actor me, IPayrollStore payroll, IPeopleStore people, ITenantStore tenants, PayrollService service, PayrollFlow flow)
    {
        var today = IndiaTime.Today();
        var settings = await tenants.GetSettings(me.TenantId);
        var runs = await payroll.ListPayrollRuns(me.TenantId);
        var live = runs.Where(r => !r.Duplicate).OrderBy(r => r.Month).ToList();
        var pay = (await people.ListPayDetails(me.TenantId)).ToDictionary(p => p.EmployeeCode, StringComparer.OrdinalIgnoreCase);
        var salaried = (await payroll.ListSalaries(me.TenantId)).Select(s => s.EmployeeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var active = (await people.ListEmployees(me.TenantId)).Where(e => e.Status != EmployeeStatus.Exited).ToList();
        var rules = await payroll.GetTaxRules(me.TenantId);
        return new
        {
            nextPayday = ApprovalEndpoints.NextPayday(settings, today), current = await Headline(me, await CurrentRun(me.TenantId, payroll), today, payroll, service, flow, settings),
            months = live.TakeLast(6).Select(r => new { r.Month, net = r.TotalNet }),
            ready = new
            {
                companyBankLinked = settings.DebitAccountCipher != "", rulesCurrent = PayMonth.TaxYear(today) == rules.FinancialYear, rulesVersion = rules.Version, people = active.Count,
                noSalary = active.Where(e => !salaried.Contains(e.EmployeeCode)).Select(e => new { e.Id, e.FullName }), noBankAccount = active.Where(e => pay.GetValueOrDefault(e.EmployeeCode)?.HasBankAccount != true).Select(e => new { e.Id, e.FullName }),
                noPan = active.Where(e => string.IsNullOrEmpty(pay.GetValueOrDefault(e.EmployeeCode)?.PanCipher)).Select(e => new { e.Id, e.EmployeeCode, e.FullName }),
            },
            past = runs.Where(r => PayrollStatus.IsFinal(r.Status)).Select(View),
        };
    }

    private static async Task<object> Detail(Guid id, Actor me, PayrollFlow flow, PayrollService service, IPayrollStore payroll, ITenantStore tenants, ComplianceService compliance)
    {
        var run = await flow.Find(me, id);
        var slips = await payroll.ListPayslips(me.TenantId, id);
        var previousMonth = PayMonth.Previous(run.Month);
        var before = await payroll.ListFinalPayslips(me.TenantId, previousMonth, previousMonth);
        var settings = await tenants.GetSettings(me.TenantId);
        var issues = run.Status == PayrollStatus.Preview && !run.Duplicate ? await service.Issues(run, slips) : [];
        var byCode = slips.ToDictionary(s => s.EmployeeCode, StringComparer.OrdinalIgnoreCase);
        var approvers = await flow.Approvers(me);
        var lockDay = PayMonth.FirstDay(run.Month) is var first ? new DateOnly(first.Year, first.Month, Math.Min(settings.AttendanceLockDay, DateTime.DaysInMonth(first.Year, first.Month))) : default;
        var open = issues.Count(i => i.Decision is null);
        return new
        {
            run = View(run), payday = settings.PaydayFor(run.Month), attendanceLocks = lockDay, step = Step(run, open), issues, openItems = open,
            approver = run.Status == PayrollStatus.Preview ? approvers.FirstOrDefault()?.FullName : run.ApprovedByName is "" ? approvers.FirstOrDefault()?.FullName : run.ApprovedByName,
            canApprove = run.Status == PayrollStatus.PendingApproval && me.Can(Permissions.PayrollApprove) && (run.PreparedBy != me.UserId || !settings.SecondApproverForPayroll), preparedByMe = run.PreparedBy == me.UserId,
            previous = before.Count == 0 ? null : new { month = previousMonth, label = PayMonth.Label(previousMonth), net = before.Sum(s => s.Net) }, movements = before.Count == 0 ? [] : PayrollService.Movements(slips, before),
            changes = PayrollService.Changes(slips, before).Select(c => new { slip = View(byCode[c.EmployeeCode], run), c.PreviousNet, c.Change, c.Reason }),
            held = slips.Count(s => s.Detail.OnHold), heldNet = slips.Where(s => s.Detail.OnHold).Sum(s => s.Net),
            costs = (await compliance.Filings(me.TenantId, IndiaTime.Today())).Where(f => f.RunId == run.Id).Select(f => new { f.Kind, f.Detail, f.Amount, f.Due }),
        };
    }

    // ---- Tax rules ----
    public static void MapTaxRules(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/tax");
        group.MapGet("/rules", async (Actor me, IPayrollStore payroll) => await payroll.GetTaxRules(me.TenantId)).Needs(Permissions.PayrollRead);
        group.MapGet("/rules/versions", async (Actor me, IPayrollStore payroll, PayrollFlow flow) =>
        {
            var versions = await payroll.ListTaxRules(me.TenantId);
            var waiting = (await payroll.ListChangeRequests(me.TenantId, RequestStatus.Pending)).FirstOrDefault(c => c.Kind == ChangeKind.TaxRules);
            return new
            {
                current = await payroll.GetTaxRules(me.TenantId), versions = versions.OrderByDescending(v => v.Version).Select(v => new { v.Version, v.FinancialYear, v.EffectiveFrom, v.Summary, v.PublishedByName, v.ApprovedByName, v.PublishedAt }),
                proposal = waiting is null ? null : new { waiting.Id, waiting.Title, waiting.Detail, waiting.RequestedByName, waiting.RequestedAt, rules = ChangeService.ProposedRules(waiting), canDecide = ChangeService.WhyNot(me, waiting) is null, mine = waiting.RequestedBy == me.UserId },
                approver = (await flow.Approvers(me, Permissions.TaxManage)).FirstOrDefault()?.FullName,
            };
        }).Needs(Permissions.PayrollRead);
        group.MapPut("/rules", (TaxRuleSet rules, Actor me, ChangeService changes) => changes.PublishTaxRules(me, rules)).Needs(Permissions.TaxManage);
        group.MapPost("/rules/propose", async (TaxRuleSet rules, Actor me, ChangeService changes) => MeEndpoints.ChangeView(await changes.ProposeTaxRules(me, rules))).Needs(Permissions.TaxPropose);
        group.MapPost("/rules/preview", async (TaxRuleSet rules, Actor me, IPayrollStore payroll, IPeopleStore people) =>
        {
            Checks.TaxRules(rules).ThrowIfFailed();
            var now = await payroll.GetTaxRules(me.TenantId, rules.EffectiveFrom);
            var names = (await people.ListEmployees(me.TenantId)).Where(e => e.Status != EmployeeStatus.Exited).ToDictionary(e => e.EmployeeCode, e => e.FullName, StringComparer.OrdinalIgnoreCase);
            static decimal Net(TaxRuleSet r, SalaryAssignment s, int month) => TaxEngine.MonthlyDeductions(r, s, month) is var d ? s.MonthlyGross - d.Pf - d.Esi - d.Pt - d.Tds : 0;
            var rows = (await payroll.ListSalaries(me.TenantId)).GroupBy(s => s.EmployeeCode, StringComparer.OrdinalIgnoreCase).Where(g => names.ContainsKey(g.Key))
                .Select(g => SalaryAssignment.InForce(g, rules.EffectiveFrom)).OfType<SalaryAssignment>()
                .Select(s => new { s.EmployeeCode, name = names[s.EmployeeCode], before = Net(now, s, rules.EffectiveFrom.Month), after = Net(rules, s, rules.EffectiveFrom.Month) }).Where(r => r.before != r.after).ToList();
            return new { affected = rows.Count, totalChange = rows.Sum(r => r.after - r.before), sample = rows.Take(5) };
        }).Needs(Permissions.TaxPropose);
        group.MapPost("/calculate", async (TaxCalcRequest body, Actor me, IPayrollStore payroll) =>
        {
            new Checks().Money(body.AnnualGross, "annualGross", 10_000_000_000m).Money(body.AnnualDeductions ?? 0, "annualDeductions").OneOf(body.Regime ?? "New", SalaryRules.Regimes, "regime", "Tax regime").ThrowIfFailed();
            return TaxEngine.AnnualIncomeTax(await payroll.GetTaxRules(me.TenantId), body.AnnualGross, body.Regime ?? "New", body.AnnualDeductions ?? 0);
        }).Needs(Permissions.PayrollRead);
    }
}
