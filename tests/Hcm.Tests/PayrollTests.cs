using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Tests;

/// <summary>Who is paid, how much and why. The named cases come from the design boards and the review.</summary>
[Trait("Category", "Unit")]
public class PayrollTests
{
    private readonly World _w = new();
    private static async Task<RuleException> Refused(Func<Task> action, RuleKind kind) { var e = await Assert.ThrowsAsync<RuleException>(action); Assert.Equal(kind, e.Kind); return e; }

    [Fact]
    public async Task FullMonth_UsesTheRulesInForceThatMonth()
    {
        await _w.Person("E1", 80000);
        var (august, a) = await _w.Run("2026-08");
        Assert.Equal((80000, 1800, 0, 200), (a["E1"].Gross, a["E1"].Pf, a["E1"].Esi, a["E1"].ProfessionalTax)); // old PF ceiling
        Assert.Equal(3, august.TaxRuleVersion);
        var (december, d) = await _w.Run("2026-12");
        Assert.Equal((3000, 4), (d["E1"].Pf, december.TaxRuleVersion));
        Assert.Equal(december.TotalNet, d.Values.Sum(s => s.Net));
        Assert.Equal(2083, d["E1"].Detail.EmployerEps); // 8.33% of 25,000, rounded
        Assert.Equal(3000, d["E1"].Detail.EmployerPf);
    }

    [Fact]
    public async Task Joiner_IsPaidFromTheirFirstDay()
    {
        await _w.Person("E1", 65000, joined: new(2026, 12, 14));
        var slip = (await _w.Run("2026-12")).Slips["E1"];
        Assert.Equal((18, 37742, 2265), (slip.Detail.PaidDays, slip.Gross, slip.Pf)); // 18 of 31 days
        Assert.DoesNotContain("E2", (await _w.Run("2026-12")).Slips.Keys);
    }

    [Fact]
    public async Task Leaver_IsPaidUpToTheLastDay_AndNotAfter()
    {
        await _w.Person("E1", 110000, left: new(2026, 12, 12));
        await _w.Person("E2", 50000);
        Assert.Equal(12, (await _w.Run("2026-12")).Slips["E1"].Detail.PaidDays);
        Assert.Equal(TaxEngine.Round(110000m * 12 / 31), (await _w.Run("2026-12")).Slips["E1"].Gross);
        Assert.Equal(["E2"], (await _w.Run("2027-01")).Slips.Keys);
    }

    [Fact]
    public async Task Leaver_WithoutALastDay_IsNotPaid_AndIsFlagged()
    {
        var e = await _w.Person("E1"); await _w.Person("E2");
        await _w.Store.UpdateEmployee(e with { Status = "Exited" });
        var (run, slips) = await _w.Run("2026-12");
        Assert.DoesNotContain("E1", slips.Keys);
        Assert.Contains(await _w.Payroll.Issues(run, slips.Values.ToList()), i => i.Key == "exit:E1");
    }

    [Fact]
    public async Task UnpaidLeave_IsDeducted_PaidLeaveIsNot()
    {
        await _w.Person("E1", 100000);
        LeaveRequest Leave(string type, DateOnly from, DateOnly to, string status = "Approved") => new(Guid.NewGuid(), _w.Id, "E1", type, from, to, 1, "", status);
        await _w.Store.SaveLeave(Leave("Unpaid", new(2026, 12, 7), new(2026, 12, 10)));           // Monday to Thursday
        await _w.Store.SaveLeave(Leave("Casual", new(2026, 12, 14), new(2026, 12, 15)));
        await _w.Store.SaveLeave(Leave("Unpaid", new(2026, 12, 21), new(2026, 12, 22), "Pending")); // not decided yet
        var slip = (await _w.Run("2026-12")).Slips["E1"];
        Assert.Equal((27, 4, 87097), (slip.Detail.PaidDays, slip.Detail.UnpaidDays, slip.Gross)); // 27 of 31 days
    }

    [Fact]
    public async Task UnpaidLeave_AcrossTwoMonths_CountsInEachForItsOwnDays()
    {
        await _w.Person("E1", 31000);
        await _w.Store.SaveLeave(new(Guid.NewGuid(), _w.Id, "E1", "Unpaid", new(2026, 11, 30), new(2026, 12, 1), 2, "", "Approved"));
        Assert.Equal(1, (await _w.Run("2026-11")).Slips["E1"].Detail.UnpaidDays);
        Assert.Equal(30000, (await _w.Run("2026-12")).Slips["E1"].Gross);
    }

    [Fact]
    public async Task MissingAttendance_IsUnpaidOnlyWhenTheWorkspaceSaysSo()
    {
        await _w.Person("E1", 31000);
        await _w.Store.SaveAttendance(new(Guid.NewGuid(), _w.Id, "E1", new(2026, 10, 5), null, null, "Absent", "Hr"));
        Assert.Equal(1, (await _w.Run("2026-10")).Slips["E1"].Detail.UnpaidDays);
        await _w.Store.SaveSettings(new TenantSettings(_w.Id) { UnrecordedDaysAreUnpaid = true });
        Assert.Equal(22, (await _w.Run("2026-10")).Slips["E1"].Detail.UnpaidDays); // every working day of October 2026
    }

    [Fact]
    public async Task Raise_FromMidMonth_PaysEachPartAtItsOwnSalary()
    {
        await _w.Person("E1", 62000);
        await _w.Salary("E1", 93000, new(2026, 12, 11));
        var slip = (await _w.Run("2026-12")).Slips["E1"];
        Assert.Equal(20000 + 63000, slip.Gross); // 10 days at 2,000 and 21 days at 3,000
        Assert.Equal(62000, (await _w.Run("2026-11")).Slips["E1"].Gross); // the past keeps its salary
    }

    [Fact]
    public async Task Esi_ContinuesToTheEndOfThePeriodAfterARaise()
    {
        await _w.Person("E1", 20000);
        await _w.Paid("2026-10");
        await _w.Salary("E1", 24000, new(2026, 11, 1));
        Assert.Equal((180, 780), ((await _w.Run("2026-11")).Slips["E1"].Esi, (await _w.Run("2026-11")).Slips["E1"].Detail.EmployerEsi));
        await _w.Paid("2026-11");
        Assert.Equal(0, (await _w.Run("2027-04")).Slips["E1"].Esi); // a new contribution period
    }

    [Fact]
    public async Task Tds_SpreadsTheYearsTax_AndCatchesUpAfterARaise()
    {
        await _w.Person("E1", 200000, joined: new(2026, 4, 1));
        decimal taken = 0;
        foreach (var m in Enumerable.Range(4, 9).Select(m => $"2026-{m:D2}").Append("2027-01").Append("2027-02"))
        {
            if (m == "2027-01") await _w.Salary("E1", 300000, new(2027, 1, 1));
            await _w.Paid(m);
        }
        var last = (await _w.Run("2027-03")).Slips["E1"];
        taken = (await _w.Store.ListFinalPayslips(_w.Id, "2026-04", "2027-02")).Sum(s => s.Tds) + last.Tds;
        var tax = TaxEngine.AnnualIncomeTax(TaxRuleSet.IndiaDefault(), 9 * 200000 + 3 * 300000, "New").TotalTax;
        Assert.InRange(taken - tax, -1, 1);
    }

    [Fact]
    public async Task Tds_WhenStartingMidYear_DoesNotTakeTheWholeYearInOneMonth()
    {
        await _w.Person("E1", 200000, joined: new(2020, 1, 1));
        var tax = TaxEngine.AnnualIncomeTax(TaxRuleSet.IndiaDefault(), 2400000, "New").TotalTax;
        Assert.InRange((await _w.Run("2026-12")).Slips["E1"].Tds - tax / 12, -1, 1);
    }

    [Fact]
    public async Task SamePreview_IsRecalculated_AndAPaidMonthIsNeverRunAgain()
    {
        await _w.Person("E1", 50000);
        var first = (await _w.Run("2026-12")).Run;
        await _w.Salary("E1", 60000, new(2026, 12, 1));
        var again = (await _w.Run("2026-12")).Run;
        Assert.Equal((first.Id, 60000), (again.Id, again.TotalGross));
        Assert.Single(await _w.Store.ListPayrollRuns(_w.Id));
        await _w.Paid("2026-12");
        Assert.Contains("paid", (await Refused(() => _w.Run("2026-12"), RuleKind.Conflict)).Message);
    }

    [Fact]
    public async Task Issues_BankLeaverSharedAndMissingSalary_WithDecisions()
    {
        await _w.Person("E1", bank: false); await _w.Person("E2", left: new(2026, 12, 12)); await _w.Person("E3", pay: 0);
        await _w.Person("E4"); await _w.Person("E5");
        await _w.Bank("E4", "50100000004471"); await _w.Bank("E5", "50100000004471");
        var (run, slips) = await _w.Run("2026-12");
        var issues = await _w.Payroll.Issues(run, slips.Values.ToList());
        Assert.Equal(["bank:E1", "left:E2", "salary:E3", "shared:E4+E5"], issues.Select(i => i.Key).Order());
        Assert.True(slips["E1"].Detail.OnHold);

        (run, slips) = await _w.Run("2026-12", new Dictionary<string, string> { ["shared:E4+E5"] = "hold", ["left:E2"] = "hold", ["salary:E3"] = "skip" });
        Assert.All(new[] { "E1", "E2", "E4", "E5" }, c => Assert.True(slips[c].Detail.OnHold));
        Assert.Equal("bank:E1", Assert.Single(await _w.Payroll.Issues(run, slips.Values.ToList()), i => i.Decision is null).Key);
        // A third person on the same account is a new question, not one already answered.
        await _w.Person("E6"); await _w.Bank("E6", "50100000004471");
        (run, slips) = await _w.Run("2026-12");
        Assert.Contains(await _w.Payroll.Issues(run, slips.Values.ToList()), i => i.Key == "shared:E4+E5+E6" && i.Decision is null);
    }

    [Fact]
    public async Task ApprovedClaims_ArePaidOnce()
    {
        await _w.Person("E1", 50000);
        var claim = new ExpenseClaim(Guid.NewGuid(), _w.Id, "E1", "Travel", 4500, new(2026, 11, 20), "", "Approved");
        await _w.Store.SaveExpense(claim);
        await _w.Store.SaveExpense(claim with { Id = Guid.NewGuid(), Status = "Pending" });
        var slip = (await _w.Run("2026-11")).Slips["E1"];
        Assert.Equal((4500, 50000), (slip.Detail.Reimbursements, slip.Gross)); // paid back, not taxed
        Assert.Equal(slip.Gross - PayrollService.Deductions(slip) + 4500, slip.Net);
        await _w.Paid("2026-11");
        Assert.Equal(0, (await _w.Run("2026-12")).Slips["E1"].Detail.Reimbursements);
    }

    [Fact]
    public async Task Movements_AddUpToTheDifferenceInNetPay()
    {
        await _w.Person("E1", 50000); await _w.Person("E2", 90000); await _w.Person("E3", 40000, left: new(2026, 12, 10)); await _w.Person("E4", 70000);
        await _w.Paid("2026-11");
        await _w.Salary("E1", 65000, new(2026, 12, 1));
        await _w.Person("E5", 45000, joined: new(2026, 12, 15));
        await _w.Store.SaveLeave(new(Guid.NewGuid(), _w.Id, "E2", "Unpaid", new(2026, 12, 7), new(2026, 12, 8), 2, "", "Approved"));
        var before = await _w.Store.ListFinalPayslips(_w.Id, "2026-11", "2026-11");
        var now = (await _w.Run("2026-12")).Slips.Values.ToList();
        var movements = PayrollService.Movements(now, before);
        Assert.Equal(now.Sum(s => s.Net) - before.Sum(s => s.Net), movements.Sum(m => m.Amount));
        Assert.Contains(movements, m => m.Label == "1 person joined");
        Assert.Contains(movements, m => m.Label == "1 salary revision" && m.Amount == 15000);
        Assert.Contains(movements, m => m.Label == "2 unpaid days");
        var reasons = PayrollService.Changes(now, before).ToDictionary(c => c.EmployeeCode, c => c.Reason);
        Assert.Equal(("Salary revised", "2 days unpaid", "Left 10 December", "Joined 15 December"), (reasons["E1"], reasons["E2"], reasons["E3"], reasons["E5"]));
        Assert.DoesNotContain("E4", reasons.Keys);
    }

    [Fact]
    public async Task FirstFullMonth_IsNotCalledUnpaidDays()
    {
        await _w.Person("E1", 60000, joined: new(2026, 11, 16)); await _w.Person("E2", 62000);
        await _w.Paid("2026-11");
        await _w.Store.SaveLeave(new(Guid.NewGuid(), _w.Id, "E2", "Unpaid", new(2026, 12, 7), new(2026, 12, 7), 1, "", "Approved"));
        var before = await _w.Store.ListFinalPayslips(_w.Id, "2026-11", "2026-11");
        var now = (await _w.Run("2026-12")).Slips.Values.ToList();
        var movements = PayrollService.Movements(now, before).ToDictionary(m => m.Label, m => m.Amount);
        Assert.Equal((30000, -2000), (movements["1 first full month"], movements["1 unpaid day"]));
        Assert.Equal(now.Sum(s => s.Net) - before.Sum(s => s.Net), movements.Values.Sum());
        Assert.Equal("First full month", PayrollService.Changes(now, before).Single(c => c.EmployeeCode == "E1").Reason);
    }

    [Fact]
    public async Task BankFile_ListsEveryPayablePerson_WithFullNumbers_AndRefusesBadOnes()
    {
        await _w.Person("E1", 50000); await _w.Bank("E1", "50100012345678"); await _w.Person("E2", 400000); await _w.Person("E3", bank: false);
        var (preview, p) = await _w.Run("2026-12");
        await Refused(() => _w.Compliance.BankFile(preview, p.Values.ToList()), RuleKind.Conflict);
        var run = await _w.Paid("2026-12");
        var slips = await _w.Store.ListPayslips(_w.Id, run.Id);
        var lines = (await _w.Compliance.BankFile(run, slips)).Trim().Split("\r\n");
        Assert.Equal(3, lines.Length); // header, E1 and E2. E3 is on hold.
        Assert.Contains("\"50100012345678\",\"HDFC0001234\"", lines[1]);
        Assert.Contains($"\"{slips.First(s => s.EmployeeCode == "E1").Net:0.00}\"", lines[1]);
        Assert.StartsWith("\"RTGS\"", lines[2]);
        // The held person can be paid later, once they add an account.
        await Refused(() => _w.Compliance.BankFile(run, slips, heldPay: true), RuleKind.Conflict);
        await _w.Bank("E3", "50100099998888");
        var held = (await _w.Compliance.BankFile(run, slips, heldPay: true)).Trim().Split("\r\n");
        Assert.Contains("50100099998888", Assert.Single(held.Skip(1)));
        var broken = slips.Select(s => s with { Detail = s.Detail with { Ifsc = "nonsense" } }).ToList();
        await Refused(() => _w.Compliance.BankFile(run, broken), RuleKind.Conflict);
    }

    [Fact]
    public async Task PfReturn_HasOneLineAPerson_InTheGovernmentLayout()
    {
        await _w.Person("E1", 80000);
        var run = await _w.Paid("2026-12");
        var slips = await _w.Store.ListPayslips(_w.Id, run.Id);
        Assert.Equal("100012345678#~#PERSON E1#~#80000#~#25000#~#25000#~#25000#~#3000#~#2083#~#917#~#0#~#0", await _w.Compliance.PfReturn(run, slips));
    }

    [Fact]
    public async Task UanAddedAfterApproval_UnblocksThePfReturn()
    {
        await _w.Person("E1", 80000, bank: false);
        var run = await _w.Paid("2026-12");
        var slips = await _w.Store.ListPayslips(_w.Id, run.Id);
        await Refused(() => _w.Compliance.PfReturn(run, slips), RuleKind.Conflict);
        async Task<IReadOnlyList<PersonRef>> Missing(string kind) => (await _w.Compliance.Filings(_w.Id, new(2026, 12, 24))).Single(f => f.Kind == kind && f.Period.StartsWith("2026")).Missing;
        Assert.Equal("E1", Assert.Single(await Missing("PF")).EmployeeCode);
        await _w.Bank("E1", "50100099998888");
        Assert.StartsWith("100012345678#~#PERSON E1", await _w.Compliance.PfReturn(run, slips));
        Assert.Empty(await Missing("PF"));
    }

    [Fact]
    public async Task Certificate_ComesFromFrozenPayslips_NotTodaysSalaryOrRules()
    {
        await _w.Person("E1", 200000, joined: new(2026, 10, 1));
        await _w.Paid("2026-10"); await _w.Paid("2026-11");
        string Read() => System.Text.Json.JsonSerializer.Serialize(_w.Compliance.AnnualCertificate(_w.Id, "e1", new(2026, 12, 1)).Result);
        var before = Read();
        Assert.Contains("\"form\":\"Form 130\"", before);
        Assert.Contains("\"grossSalary\":400000", before);
        await _w.Salary("E1", 900000, new(2026, 12, 1));
        await _w.Store.SaveTaxRules(_w.Id, TaxRuleSet.IndiaDefault() with { Version = 9, CessPercent = 50, EffectiveFrom = new(2026, 12, 1) });
        Assert.Equal(before, Read());
        Assert.Null(await _w.Compliance.AnnualCertificate(_w.Id, "GHOST", new(2026, 12, 1)));
        Assert.Null(await _w.Compliance.AnnualCertificate(_w.Id, "E1", new(2025, 12, 1)));
    }

    [Fact]
    public async Task Filings_HaveDueDatesAmountsAndNumbersMissing()
    {
        await _w.Person("E1", 200000); await _w.Person("E2", 20000, state: "Maharashtra");
        await _w.Paid("2026-11"); await _w.Run("2026-12");
        var items = await _w.Compliance.Filings(_w.Id, new(2026, 12, 8));
        FilingItem One(string kind, string period) => Assert.Single(items, i => i.Kind == kind && i.Period == period);
        Assert.Equal((new DateOnly(2026, 12, 7), "Overdue"), (One("TDS", "2026-11").Due, One("TDS", "2026-11").Status));
        Assert.Equal((new DateOnly(2026, 12, 15), "Ready", 2), (One("PF", "2026-11").Due, One("PF", "2026-11").Status, One("PF", "2026-11").People));
        Assert.Equal(6000 + 2400, One("PF", "2026-11").Amount);
        Assert.Equal(150 + 650, One("ESI", "2026-11").Amount);
        Assert.Equal(new DateOnly(2026, 12, 31), One("PT", "2026-11:Maharashtra").Due);
        Assert.Equal("AfterPayroll", One("TDS", "2026-12").Status);
        Assert.Equal(("File Form 138 for October to December", new DateOnly(2027, 1, 31)), (One("TDS-RETURN", "2026-Q3").Title, One("TDS-RETURN", "2026-Q3").Due));
        await _w.Store.SaveFiling(new(Guid.NewGuid(), _w.Id, "TDS", "2026-11", 1, "CH1", new(2026, 12, 6), "P"));
        items = await _w.Compliance.Filings(_w.Id, new(2026, 12, 8));
        Assert.Equal(("Filed", "CH1"), (One("TDS", "2026-11").Status, One("TDS", "2026-11").Reference));
    }

    [Fact]
    public async Task Flow_SecondPersonApproves_AndNobodyApprovesTheirOwn()
    {
        var month = PayMonth.Of(IndiaTime.Today());
        await _w.Person("E1", 50000, joined: new(2024, 1, 1));
        var owner = await _w.User(Roles.TenantAdmin);
        var run = await _w.Flow.Prepare(owner, month);
        Assert.Contains("Nobody else", (await Refused(() => _w.Flow.Submit(owner, run.Id), RuleKind.Conflict)).Message);
        var second = await _w.User(Roles.TenantAdmin);
        await Refused(() => _w.Flow.Approve(second, run.Id), RuleKind.Conflict); // not sent yet
        await _w.Flow.Submit(owner, run.Id);
        await Refused(() => _w.Flow.Approve(owner, run.Id), RuleKind.Forbidden);
        await _w.Flow.SendBack(second, run.Id, "Check the numbers");
        await _w.Flow.Submit(owner, run.Id);
        Assert.Equal(second.FullName, (await _w.Flow.Approve(second, run.Id)).ApprovedByName);
        await Refused(() => _w.Flow.Prepare(owner, month), RuleKind.Conflict);
        await Refused(() => _w.Flow.Discard(owner, run.Id), RuleKind.Conflict);
        await _w.Flow.MarkPaid(owner, run.Id);
        await _w.Flow.Share(owner, run.Id);
        await Refused(() => _w.Flow.Share(owner, run.Id), RuleKind.Conflict);
    }

    [Fact]
    public async Task Flow_StopsWhenFiguresChangedSinceThePreview()
    {
        await _w.Person("E1", 50000);
        var preparer = await _w.User(Roles.PayrollAdmin); await _w.User(Roles.TenantAdmin);
        var run = await _w.Flow.Prepare(preparer, PayMonth.Of(IndiaTime.Today()));
        await _w.Salary("E1", 90000, PayMonth.FirstDay(run.Month));
        Assert.Contains("changed", (await Refused(() => _w.Flow.Submit(preparer, run.Id), RuleKind.Conflict)).Message);
        Assert.Equal("PendingApproval", (await _w.Flow.Submit(preparer, run.Id)).Status); // after looking again
    }

    [Fact]
    public async Task SalaryAndBankChanges_NeedASecondPerson_AndNeverTouchALockedMonth()
    {
        var hr = await _w.User(Roles.HrAdmin, "HR1"); var owner = await _w.User(Roles.TenantAdmin);
        await _w.Person("HR1"); var e = await _w.Person("E1", 50000);
        var (basic, hra, rest) = SalaryRules.Split(60000);
        SalaryAssignment Draft(string code, DateOnly from) => new(Guid.NewGuid(), _w.Id, code, basic, hra, rest, "Karnataka", "New", 0) { EffectiveFrom = from, Reason = "Promotion" };
        await Refused(() => _w.Changes.ReviseSalary(hr, Draft("HR1", new(2027, 1, 1))), RuleKind.Forbidden);
        var asked = await _w.Changes.ReviseSalary(hr, Draft("E1", new(2027, 1, 1)));
        Assert.False(asked.Applied);
        Assert.Single(await _w.Store.ListSalaries(_w.Id, "E1"));
        await Refused(() => _w.Changes.Decide(hr, asked.Request!.Id, "Approved", null), RuleKind.Forbidden);
        await _w.Changes.Decide(owner, asked.Request!.Id, "Approved", null);
        Assert.Equal(2, (await _w.Store.ListSalaries(_w.Id, "E1")).Count);
        await Refused(() => _w.Changes.Decide(owner, asked.Request.Id, "Approved", null), RuleKind.Conflict);

        var bank = await _w.Changes.ChangePayDetails(hr, "E1", new("ICICI", "icic0001234", "9988 7766 5544", null, null, null));
        Assert.False(bank.Applied);
        Assert.DoesNotContain("998877665544", bank.Request!.Payload);                     // only encrypted
        Assert.DoesNotContain("998877665544", bank.Request.Detail);
        await _w.Changes.Decide(owner, bank.Request.Id, "Approved", null);
        Assert.Equal("998877665544", _w.Secrets.Unprotect((await _w.Store.FindPayDetails(_w.Id, "E1"))!.AccountCipher));
        await Refused(() => _w.Changes.ChangePayDetails(hr, "E1", new(null, "BAD", "123", null, null, null)), RuleKind.Invalid);

        await _w.Paid("2026-12");
        Assert.Contains("1 January 2027", (await Refused(() => _w.Changes.ReviseSalary(hr, Draft("E1", new(2026, 12, 1))), RuleKind.Conflict)).Message);
    }

    [Fact]
    public async Task TaxRules_ProposedByPayroll_PublishedByTheOwner_AsANewVersion()
    {
        var payroll = await _w.User(Roles.PayrollAdmin); var owner = await _w.User(Roles.TenantAdmin);
        var draft = TaxRuleSet.IndiaDefault() with { Summary = "Cess 5%", CessPercent = 5, EffectiveFrom = new(2027, 4, 1), FinancialYear = "2027-28" };
        var asked = await _w.Changes.ProposeTaxRules(payroll, draft);
        await Refused(() => _w.Changes.Decide(payroll, asked.Request!.Id, "Approved", null), RuleKind.Forbidden);
        await _w.Changes.Decide(owner, asked.Request!.Id, "Approved", null);
        var versions = await _w.Store.ListTaxRules(_w.Id);
        Assert.Equal((5, 5, payroll.FullName, owner.FullName), (versions[^1].Version, versions[^1].CessPercent, versions[^1].PublishedByName, versions[^1].ApprovedByName));
        Assert.Equal(4, (await _w.Store.GetTaxRules(_w.Id, new(2027, 3, 31))).Version);
        await Refused(() => _w.Changes.PublishTaxRules(owner, draft with { EffectiveFrom = new(2026, 1, 1) }), RuleKind.Invalid);
    }
}
