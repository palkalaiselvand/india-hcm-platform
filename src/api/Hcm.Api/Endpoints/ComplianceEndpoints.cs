using System.Globalization;
using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record FilingRequest(string? Kind, string? Period, string? Reference, DateOnly? FiledOn);

/// <summary>Filings, registers and files for the bank and government, all from frozen payslips.</summary>
public static class ComplianceEndpoints
{
    private static string N(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string D(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    public static void MapCompliance(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/compliance");
        group.MapGet("/filings", async (Actor me, ComplianceService compliance) => await compliance.Filings(me.TenantId, IndiaTime.Today())).Needs(Permissions.PayrollRead);
        group.MapPost("/filings", async (FilingRequest body, Actor me, ComplianceService compliance, IPayrollStore payroll, IAuditStore audit) =>
        {
            var today = IndiaTime.Today();
            var item = (await compliance.Filings(me.TenantId, today)).FirstOrDefault(f => f.Kind == body.Kind && f.Period == body.Period) ?? throw Rule.NotFound("We couldn’t find that filing.");
            new Checks().Required(body.Reference, "reference", "Enter the challan or acknowledgement number.", 80).That(body.FiledOn is null || body.FiledOn <= today, "filedOn", "This date is in the future.").ThrowIfFailed();
            if (item.Status == "AfterPayroll") throw Rule.Conflict("Approve this payroll first. The amount can still change.");
            await payroll.SaveFiling(new ComplianceFiling(Guid.NewGuid(), me.TenantId, item.Kind, item.Period, item.Amount, body.Reference!.Trim(), body.FiledOn ?? today, me.FullName));
            await audit.AddAudit(me.Audit("compliance.filed", "ComplianceFiling", $"{item.Kind}:{item.Period}", $"{item.Title}: done", $"{PayrollService.Rupees(item.Amount)}, reference {body.Reference.Trim()}"));
            return new { filed = true };
        }).Needs(Permissions.PayrollPrepare, Permissions.PayrollApprove);

        group.MapGet("/{runId:guid}/registers", async (Guid runId, Actor me, PayrollFlow flow, IPayrollStore payroll) => ComplianceService.Registers(await flow.Find(me, runId), await payroll.ListPayslips(me.TenantId, runId))).Needs(Permissions.PayrollRead);
        group.MapGet("/{runId:guid}/registers/{name}.csv", async (Guid runId, string name, Actor me, PayrollFlow flow, IPayrollStore payroll) =>
        {
            var run = await flow.Find(me, runId);
            var slips = await payroll.ListPayslips(me.TenantId, runId);
            return name switch
            {
                "pf" => File("pf", ["code", "name", "uan_ending", "pf_wage", "employee_pf", "employer_pension", "employer_pf"], slips.Where(s => s.Pf > 0).Select(s => new[] { s.EmployeeCode, s.Detail.EmployeeName, s.Detail.UanLast4, N(s.Detail.PfWage), N(s.Pf), N(s.Detail.EmployerEps), N(s.Detail.EmployerPf - s.Detail.EmployerEps) })),
                "esi" => File("esi", ["code", "name", "wages", "employee_esi", "employer_esi"], slips.Where(s => s.Esi > 0).Select(s => new[] { s.EmployeeCode, s.Detail.EmployeeName, N(s.Gross), N(s.Esi), N(s.Detail.EmployerEsi) })),
                "pt" => File("professional-tax", ["code", "name", "state", "gross", "professional_tax"], slips.Where(s => s.ProfessionalTax > 0).Select(s => new[] { s.EmployeeCode, s.Detail.EmployeeName, s.Detail.State, N(s.Gross), N(s.ProfessionalTax) })),
                "tds" => File("tds", ["code", "name", "pan_ending", "regime", "gross", "tds"], slips.Select(s => new[] { s.EmployeeCode, s.Detail.EmployeeName, s.Detail.PanLast4, s.Detail.Regime, N(s.Gross), N(s.Tds) })),
                _ => throw Rule.NotFound(),
            };
            IResult File(string label, string[] header, IEnumerable<string[]> rows) => Reply.CsvFile(Csv.Write(header, rows), $"{label}-{run.Month}.csv");
        }).Needs(Permissions.PayrollRead);

        // These two hold full account and UAN numbers, so reading payroll is not enough and each download is recorded.
        group.MapGet("/{runId:guid}/bank-file", async (Guid runId, bool? held, Actor me, PayrollFlow flow, IPayrollStore payroll, ComplianceService compliance, IAuditStore audit) =>
        {
            var run = await flow.Find(me, runId);
            if (run.Duplicate) throw Rule.Conflict($"This is an extra run for {PayMonth.Label(run.Month)}. Only the first one is paid.");
            var csv = await compliance.BankFile(run, await payroll.ListPayslips(me.TenantId, runId), held ?? false);
            await audit.AddAudit(me.Audit("payroll.bankfile", "PayrollRun", runId.ToString(), $"{PayMonth.Label(run.Month)} bank file downloaded", held == true ? "Pay that was on hold" : ""));
            return Reply.CsvFile(csv, $"salaries-{run.Month}{(held == true ? "-held" : "")}.csv");
        }).Needs(Permissions.PayrollPrepare, Permissions.PayrollApprove);
        group.MapGet("/{runId:guid}/pf-return", async (Guid runId, Actor me, PayrollFlow flow, IPayrollStore payroll, ComplianceService compliance, IAuditStore audit) =>
        {
            var run = await flow.Find(me, runId);
            var text = await compliance.PfReturn(run, await payroll.ListPayslips(me.TenantId, runId));
            await audit.AddAudit(me.Audit("compliance.pfreturn", "PayrollRun", runId.ToString(), $"{PayMonth.Label(run.Month)} PF return file downloaded"));
            return Results.File(System.Text.Encoding.UTF8.GetBytes(text), "text/plain", $"pf-return-{run.Month}.txt");
        }).Needs(Permissions.PayrollPrepare, Permissions.PayrollApprove);

        // Form 130 replaced Form 16 from tax year 2026-27. The answer names the form for the year asked about.
        foreach (var route in new[] { "/form130/{employeeCode}", "/form16/{employeeCode}" })
            group.MapGet(route, async (string employeeCode, int? taxYear, Actor me, ComplianceService compliance) =>
                await compliance.AnnualCertificate(me.TenantId, employeeCode, taxYear is >= 2000 and <= 2100 ? new DateOnly(taxYear.Value, 4, 1) : IndiaTime.Today())
                ?? throw Rule.NotFound("There are no approved payslips for this person in that tax year.")).Needs(Permissions.PayrollRead);

        MapReports(api.MapGroup("/reports"));
    }

    private static void MapReports(RouteGroupBuilder group)
    {
        group.MapGet("/employees.csv", async (Actor me, IPeopleStore people) => Reply.CsvFile(Csv.Write(["code", "name", "email", "department", "designation", "location", "status", "joining_date", "last_working_day"],
            (await people.ListEmployees(me.TenantId)).Select(e => new[] { e.EmployeeCode, e.FullName, e.Email, e.Department, e.Designation, e.Location, e.Status, D(e.JoiningDate), D(e.ExitDate) })), "people.csv")).Needs(Permissions.EmployeeRead);
        group.MapGet("/leave.csv", async (Actor me, ITimeStore time, IPeopleStore people) =>
        {
            var visible = await TimeEndpoints.Visible(me, people);
            return Reply.CsvFile(Csv.Write(["code", "name", "type", "from", "to", "working_days", "status"], (await time.ListLeave(me.TenantId)).Where(l => visible.ContainsKey(l.EmployeeCode))
                .Select(l => new[] { l.EmployeeCode, visible[l.EmployeeCode].FullName, l.LeaveType, D(l.From), D(l.To), N(l.Days), l.Status })), "leave.csv");
        }).Needs(Permissions.EmployeeRead);
        group.MapGet("/expenses.csv", async (Actor me, IPayrollStore payroll, IPeopleStore people) =>
        {
            var visible = await TimeEndpoints.Visible(me, people);
            return Reply.CsvFile(Csv.Write(["code", "name", "category", "description", "amount", "date", "status", "paid_with"], (await payroll.ListExpenses(me.TenantId)).Where(e => visible.ContainsKey(e.EmployeeCode))
                .Select(e => new[] { e.EmployeeCode, visible[e.EmployeeCode].FullName, e.Category, e.Description, N(e.Amount), D(e.ExpenseDate), e.Status, e.PaidMonth ?? "" })), "expenses.csv");
        }).Needs(Permissions.EmployeeRead);
        group.MapGet("/payroll/{runId:guid}.csv", async (Guid runId, Actor me, PayrollFlow flow, IPayrollStore payroll) =>
        {
            var run = await flow.Find(me, runId);
            return Reply.CsvFile(Csv.Write(["code", "name", "month", "days_paid", "basic", "hra", "allowances", "gross", "pf", "esi", "professional_tax", "tds", "claims", "net", "on_hold"],
                (await payroll.ListPayslips(me.TenantId, runId)).Select(s => new[] { s.EmployeeCode, s.Detail.EmployeeName, s.Month, N(s.Detail.PaidDays), N(s.Detail.Basic), N(s.Detail.Hra), N(s.Detail.Allowances), N(s.Gross), N(s.Pf), N(s.Esi),
                    N(s.ProfessionalTax), N(s.Tds), N(s.Detail.Reimbursements), N(s.Net), s.Detail.OnHold ? "yes" : "no" })), $"salary-register-{run.Month}.csv");
        }).Needs(Permissions.PayrollRead);
        group.MapGet("/journal/{runId:guid}.csv", async (Guid runId, Actor me, PayrollFlow flow, IPayrollStore payroll) =>
        {
            var run = await flow.Find(me, runId);
            var s = await payroll.ListPayslips(me.TenantId, runId);
            var (pf, esi, claims) = (s.Sum(x => x.Detail.EmployerPf), s.Sum(x => x.Detail.EmployerEsi), s.Sum(x => x.Detail.Reimbursements));
            string[] Line(string account, decimal debit, decimal credit) => [D(PayMonth.LastDay(run.Month)), account, debit == 0 ? "" : N(debit), credit == 0 ? "" : N(credit), $"Salaries for {PayMonth.Label(run.Month)}"];
            return Reply.CsvFile(Csv.Write(["date", "account", "debit", "credit", "note"], [
                Line("Salaries", s.Sum(x => x.Gross), 0), Line("Employer PF contribution", pf, 0), Line("Employer ESI contribution", esi, 0), Line("Employee expense claims", claims, 0),
                Line("Salaries payable", 0, s.Sum(x => x.Net)), Line("PF payable", 0, pf + s.Sum(x => x.Pf)), Line("ESI payable", 0, esi + s.Sum(x => x.Esi)),
                Line("Professional tax payable", 0, s.Sum(x => x.ProfessionalTax)), Line("TDS payable", 0, s.Sum(x => x.Tds))]), $"payroll-journal-{run.Month}.csv");
        }).Needs(Permissions.PayrollRead);
        group.MapGet("/audit.csv", async (string? search, string? area, DateTimeOffset? since, Actor me, IAuditStore audit) =>
        {
            var rows = new List<AuditEntry>();
            for (var page = 1; ; page++)
            {
                var result = await audit.QueryAudit(me.TenantId, new(search, area, since), page, 1000);
                rows.AddRange(result.Items);
                if (result.Items.Count == 0 || rows.Count >= Math.Min(result.Total, 50_000)) break;
            }
            return Reply.CsvFile(Csv.Write(["time", "person", "area", "what", "detail"], rows.Select(a => new[] { a.At.ToOffset(IndiaTime.Offset).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), a.ActorName, a.Area, a.Title == "" ? a.Action : a.Title, a.Detail })), "audit-log.csv");
        }).Needs(Permissions.AuditRead);
    }
}
