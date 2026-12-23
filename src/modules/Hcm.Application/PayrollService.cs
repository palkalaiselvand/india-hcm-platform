using Hcm.Domain;

namespace Hcm.Application;

/// <summary>Something on a payroll run that needs a decision before it can go for approval.</summary>
public sealed record PayrollIssue(string Key, string Kind, IReadOnlyList<string> EmployeeCodes, string Title,
    string Detail, IReadOnlyList<PayrollIssueOption> Options, string? Decision);
public sealed record PayrollIssueOption(string Action, string Label, string Outcome);

public sealed record PayrollMovement(string Label, decimal Amount, int People);
public sealed record PayslipChange(string EmployeeCode, decimal? PreviousNet, decimal Change, string Reason);

/// <summary>
/// Works out a month's pay from salary history, joining and leaving dates, unpaid leave and
/// attendance. Everything a payslip needs later is frozen into it, and a run with all its payslips
/// is saved in one transaction.
/// </summary>
public sealed class PayrollService(IPayrollStore payroll, IPeopleStore people, ITimeStore time, ITenantStore tenants)
{
    /// <summary>
    /// Creates the month's preview, or recalculates it. There is one run for each month: once it has
    /// been sent for approval this throws instead of making a second one.
    /// </summary>
    public async Task<PayrollRun> Prepare(Guid tenantId, string month, Guid preparedBy, string preparedByName,
        IReadOnlyDictionary<string, string>? decisions = null)
    {
        var existing = await payroll.FindPayrollRunForMonth(tenantId, month);
        if (existing is not null && existing.Status != PayrollStatus.Preview)
            throw Rule.Conflict($"{PayMonth.Label(month)} payroll is already {Describe(existing.Status)}. Each month is paid once.");

        var input = await Load(tenantId, month);
        var run = new PayrollRun(existing?.Id ?? Guid.NewGuid(), tenantId, month, PayrollStatus.Preview, 0, 0, 0,
            input.Rules.Version, existing?.CreatedAt ?? DateTimeOffset.UtcNow)
        {
            PreparedBy = preparedBy, PreparedByName = preparedByName,
            SentBackNote = existing?.SentBackNote ?? "",
            Decisions = decisions ?? existing?.Decisions ?? new Dictionary<string, string>(),
        };
        var slips = Calculate(input, run);
        if (slips.Count == 0)
            throw Rule.Conflict($"Nobody can be paid for {PayMonth.Label(month)} yet. Set at least one salary that starts by then.");
        run = run with
        {
            EmployeeCount = slips.Count, TotalGross = slips.Sum(s => s.Gross), TotalNet = slips.Sum(s => s.Net),
        };
        if (!await payroll.SavePayrollPreview(run, slips))
            throw Rule.Conflict($"Someone else just changed {PayMonth.Label(month)} payroll. Open it again to see the latest.");
        return run;
    }

    public static string Describe(string status) => status switch
    {
        PayrollStatus.PendingApproval => "waiting for approval",
        PayrollStatus.Approved => "approved",
        PayrollStatus.Paid => "paid",
        _ => "being prepared",
    };

    private sealed record Inputs(string Month, TaxRuleSet Rules, TenantSettings Settings, IReadOnlyList<Employee> Employees,
        ILookup<string, SalaryAssignment> Salaries, ILookup<string, LeaveRequest> Leave,
        ILookup<string, AttendanceRecord> Attendance, IReadOnlySet<DateOnly> Holidays,
        IReadOnlyDictionary<string, PayDetails> PayDetails, ILookup<string, ExpenseClaim> Claims,
        ILookup<string, Payslip> EarlierSlips);

    private async Task<Inputs> Load(Guid tenantId, string month)
    {
        var (first, last) = (PayMonth.FirstDay(month), PayMonth.LastDay(month));
        var ignoreCase = StringComparer.OrdinalIgnoreCase;
        // ESI looks back over its own six-month period, which can start before nothing else needs it.
        var earliest = new[] { PayMonth.TaxYearStart(first), PayMonth.EsiPeriodStart(first) }.Min();
        return new Inputs(month,
            await payroll.GetTaxRules(tenantId, last), await tenants.GetSettings(tenantId),
            await people.ListEmployees(tenantId),
            (await payroll.ListSalaries(tenantId)).ToLookup(s => s.EmployeeCode, ignoreCase),
            (await time.ListLeave(tenantId)).Where(l => l.Status == RequestStatus.Approved).ToLookup(l => l.EmployeeCode, ignoreCase),
            (await time.ListAttendance(tenantId, first, last)).ToLookup(a => a.EmployeeCode, ignoreCase),
            (await time.ListHolidays(tenantId)).Select(h => h.Date).ToHashSet(),
            (await people.ListPayDetails(tenantId)).ToDictionary(p => p.EmployeeCode, ignoreCase),
            (await payroll.ListExpenses(tenantId)).Where(c => c.Status == RequestStatus.Approved && c.PaidMonth is null && c.ExpenseDate <= last)
                .ToLookup(c => c.EmployeeCode, ignoreCase),
            (await payroll.ListFinalPayslips(tenantId, PayMonth.Of(earliest), PayMonth.Previous(month)))
                .ToLookup(p => p.EmployeeCode, ignoreCase));
    }

    private static List<Payslip> Calculate(Inputs x, PayrollRun run)
    {
        var first = PayMonth.FirstDay(x.Month);
        var last = PayMonth.LastDay(x.Month);
        var today = IndiaTime.Today();
        var slips = new List<Payslip>();
        foreach (var e in x.Employees)
        {
            // Without a last working day there is no safe amount to pay, so the person is left out and flagged.
            if (e.Status == EmployeeStatus.Exited && e.ExitDate is null) continue;
            var from = e.JoiningDate > first ? e.JoiningDate : first;
            var to = e.ExitDate is { } exit && exit < last ? exit : last;
            var history = x.Salaries[e.EmployeeCode].ToList();
            if (from > to || SalaryAssignment.InForce(history, to) is not { } salary) continue;

            var unpaid = UnpaidDates(x, e, from, to, today);
            var slip = Slip(x, run, e, history, salary, from, to, unpaid);
            slips.Add(slip);
        }
        return HoldSharedAccounts(x, run, slips);
    }

    private static HashSet<DateOnly> UnpaidDates(Inputs x, Employee e, DateOnly from, DateOnly to, DateOnly today)
    {
        var leave = x.Leave[e.EmployeeCode].ToList();
        var unpaid = leave.Where(l => l.LeaveType == LeavePolicy.Unpaid)
            .SelectMany(l => WorkingDays.In(Max(l.From, from), Min(l.To, to), x.Holidays, x.Settings.Weekend)).ToHashSet();
        var onPaidLeave = leave.Where(l => l.LeaveType != LeavePolicy.Unpaid)
            .SelectMany(l => WorkingDays.In(Max(l.From, from), Min(l.To, to), x.Holidays, x.Settings.Weekend)).ToHashSet();
        var records = x.Attendance[e.EmployeeCode].ToDictionary(a => a.Date);
        unpaid.UnionWith(records.Values.Where(a => a.Status == "Absent" && a.Date >= from && a.Date <= to && !onPaidLeave.Contains(a.Date)).Select(a => a.Date));
        if (x.Settings.UnrecordedDaysAreUnpaid)
            unpaid.UnionWith(WorkingDays.In(from, Min(to, today.AddDays(-1)), x.Holidays, x.Settings.Weekend)
                .Where(d => !records.ContainsKey(d) && !onPaidLeave.Contains(d)));
        return unpaid;
    }

    private static Payslip Slip(Inputs x, PayrollRun run, Employee e, List<SalaryAssignment> history,
        SalaryAssignment salary, DateOnly from, DateOnly to, HashSet<DateOnly> unpaid)
    {
        var rules = x.Rules;
        var month = PayMonth.FirstDay(x.Month);
        var daysInMonth = DateTime.DaysInMonth(month.Year, month.Month);

        // Day by day, so a raise that starts mid-month pays the old salary before it and the new one after.
        decimal basicDays = 0, hraDays = 0, grossDays = 0; var paidDays = 0;
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            if (unpaid.Contains(d) || SalaryAssignment.InForce(history, d) is not { } s) continue;
            basicDays += s.MonthlyBasic; hraDays += s.MonthlyHra; grossDays += s.MonthlyGross; paidDays++;
        }
        var gross = TaxEngine.Round(grossDays / daysInMonth);
        var basic = TaxEngine.Round(basicDays / daysInMonth);
        var hra = TaxEngine.Round(hraDays / daysInMonth);

        var pfWage = TaxEngine.PfWage(rules, basic);
        var pf = TaxEngine.Round(pfWage * rules.PfRatePercent / 100m);
        var employerPf = TaxEngine.Round(pfWage * rules.PfEmployerRatePercent / 100m);
        var employerEps = Math.Min(employerPf, TaxEngine.Round(Math.Min(basic, rules.PfWageCeiling) * rules.EpsRatePercent / 100m));

        var earlier = x.EarlierSlips[e.EmployeeCode].ToList();
        // Once covered, a person stays covered until the end of the six-month contribution period.
        var esiPeriod = PayMonth.Of(PayMonth.EsiPeriodStart(month));
        var esiCovered = salary.MonthlyGross <= rules.EsiWageThreshold
            || earlier.Any(p => string.CompareOrdinal(p.Month, esiPeriod) >= 0 && p.Esi > 0);
        var esi = esiCovered ? TaxEngine.Esi(rules, gross, rules.EsiEmployeeRatePercent) : 0;
        var employerEsi = esiCovered ? TaxEngine.Esi(rules, gross, rules.EsiEmployerRatePercent) : 0;

        var professionalTax = TaxEngine.ProfessionalTax(rules, salary.State, gross, month.Month);
        var (tds, projectedGross, projectedTax) = Tds(rules, e, history, salary, month, gross, earlier);
        tds = Math.Max(0, Math.Min(tds, gross - pf - esi - professionalTax));

        var claims = x.Claims[e.EmployeeCode].ToList();
        var reimbursed = claims.Sum(c => c.Amount);
        var pay = x.PayDetails.GetValueOrDefault(e.EmployeeCode);
        var hasLeft = e.ExitDate is { } exit && exit <= PayMonth.LastDay(x.Month);
        var hold = pay is not { HasBankAccount: true } ? "No bank account"
            : hasLeft && run.Decisions.GetValueOrDefault($"left:{e.EmployeeCode}") == "hold" ? "Held for the final settlement" : "";

        return new Payslip(Guid.NewGuid(), run.TenantId, run.Id, e.EmployeeCode, x.Month, gross, pf, esi,
            professionalTax, tds, gross - pf - esi - professionalTax - tds + reimbursed, rules.Version)
        {
            Detail = new PayslipDetail
            {
                EmployeeName = e.FullName, Designation = e.Designation, Department = e.Department,
                DaysInMonth = daysInMonth, PaidDays = paidDays, UnpaidDays = unpaid.Count,
                FullMonthGross = salary.MonthlyGross, Basic = basic, Hra = hra, Allowances = gross - basic - hra,
                PfWage = pfWage, EmployerPf = employerPf, EmployerEps = employerEps, EmployerEsi = employerEsi,
                Reimbursements = reimbursed, ReimbursedClaims = claims.Select(c => c.Id).ToList(),
                State = salary.State, Regime = salary.Regime, AnnualDeductions = salary.AnnualDeductions,
                ProjectedAnnualGross = projectedGross, ProjectedAnnualTax = projectedTax,
                BankName = pay?.BankName ?? "", Ifsc = pay?.Ifsc ?? "", AccountCipher = pay?.AccountCipher ?? "",
                AccountLast4 = pay?.AccountLast4 ?? "", AccountFingerprint = pay?.AccountFingerprint ?? "",
                PanCipher = pay?.PanCipher ?? "", PanLast4 = pay?.PanLast4 ?? "",
                UanCipher = pay?.UanCipher ?? "", UanLast4 = pay?.UanLast4 ?? "",
                JoinedOn = e.JoiningDate, LeftOn = e.ExitDate, OnHold = hold != "", HoldReason = hold,
            },
        };
    }

    /// <summary>
    /// Spreads the year's tax over the months left. Months already paid here count as paid and taxed.
    /// Earlier months with no payslip here (before the workspace moved to this product) are assumed to have
    /// been paid at the salary of the time with their even share of tax taken.
    /// </summary>
    private static (decimal Tds, decimal ProjectedGross, decimal ProjectedTax) Tds(TaxRuleSet rules, Employee e,
        List<SalaryAssignment> history, SalaryAssignment salary, DateOnly month, decimal grossNow, List<Payslip> earlier)
    {
        var yearStart = PayMonth.TaxYearStart(month);
        var firstMonth = Max(yearStart, new DateOnly(e.JoiningDate.Year, e.JoiningDate.Month, 1));
        var lastMonth = yearStart.AddMonths(11);
        if (e.ExitDate is { } exit && exit < yearStart.AddYears(1)) lastMonth = new DateOnly(exit.Year, exit.Month, 1);

        decimal projected = 0, taken = 0; int months = 0, assumed = 0, left = 0;
        for (var m = firstMonth; m <= lastMonth; m = m.AddMonths(1))
        {
            months++;
            if (m == month) { projected += grossNow; left++; continue; }
            if (m < month && earlier.FirstOrDefault(p => p.Month == PayMonth.Of(m)) is { } paid)
            {
                projected += paid.Gross; taken += paid.Tds; continue;
            }
            if (m < month) assumed++; else left++;
            projected += ExpectedGross(e, history, salary, m);
        }
        var tax = TaxEngine.AnnualIncomeTax(rules, projected, salary.Regime, salary.AnnualDeductions).TotalTax;
        var due = tax - taken - tax * assumed / Math.Max(1, months);
        return (TaxEngine.Round(Math.Max(0, due / Math.Max(1, left))), projected, tax);
    }

    private static decimal ExpectedGross(Employee e, List<SalaryAssignment> history, SalaryAssignment fallback, DateOnly month)
    {
        var last = month.AddMonths(1).AddDays(-1);
        var days = Min(e.ExitDate ?? last, last).DayNumber - Max(e.JoiningDate, month).DayNumber + 1;
        var salary = SalaryAssignment.InForce(history, last) ?? fallback;
        return TaxEngine.Round(salary.MonthlyGross * Math.Max(0, days) / last.Day);
    }

    private static List<Payslip> HoldSharedAccounts(Inputs x, PayrollRun run, List<Payslip> slips)
    {
        var held = SharedAccounts(slips).Where(g => run.Decisions.GetValueOrDefault(g.Key) == "hold")
            .SelectMany(g => g.Slips).Select(s => s.Id).ToHashSet();
        return slips.Select(s => held.Contains(s.Id) && !s.Detail.OnHold
            ? s with { Detail = s.Detail with { OnHold = true, HoldReason = "Shared bank account" } } : s).ToList();
    }

    private static IEnumerable<(string Key, List<Payslip> Slips)> SharedAccounts(IEnumerable<Payslip> slips) =>
        slips.Where(s => s.Detail.AccountFingerprint != "").GroupBy(s => s.Detail.AccountFingerprint)
            .Where(g => g.Count() > 1)
            // The people are part of the key, so approving two of them does not wave through a third.
            .Select(g => ($"shared:{string.Join("+", g.Select(s => s.EmployeeCode).Order())}", g.ToList()));

    /// <summary>Items that need a decision, with the decision already made if there is one.</summary>
    public async Task<IReadOnlyList<PayrollIssue>> Issues(PayrollRun run, IReadOnlyList<Payslip> slips)
    {
        var settings = await tenants.GetSettings(run.TenantId);
        var employees = await people.ListEmployees(run.TenantId);
        var last = PayMonth.LastDay(run.Month);
        var first = PayMonth.FirstDay(run.Month);
        var paid = slips.ToDictionary(s => s.EmployeeCode, StringComparer.OrdinalIgnoreCase);
        var issues = new List<PayrollIssue>();
        void Add(string key, string kind, IEnumerable<string> codes, string title, string detail, params PayrollIssueOption[] options) =>
            issues.Add(new(key, kind, codes.ToList(), title, detail, options, run.Decisions.GetValueOrDefault(key)));

        foreach (var s in slips.Where(s => s.Detail.LeftOn is { } left && left <= last))
            if (s.Detail.AccountCipher != "")
                Add($"left:{s.EmployeeCode}", "left", [s.EmployeeCode], $"{s.Detail.EmployeeName} left on {s.Detail.LeftOn:d MMMM}",
                    $"Pay {s.Detail.PaidDays:0.#} days now, or hold it for the final settlement.",
                    new PayrollIssueOption("pay", $"Pay {s.Detail.PaidDays:0.#} days", $"We’ll pay {s.Detail.PaidDays:0.#} days."),
                    new PayrollIssueOption("hold", "Hold pay", "On hold for final settlement."));
        foreach (var s in slips.Where(s => s.Detail.AccountCipher == ""))
            Add($"bank:{s.EmployeeCode}", "bank", [s.EmployeeCode], $"{s.Detail.EmployeeName} has no bank account",
                $"We can’t transfer {Rupees(s.Net)} until it’s added.",
                new PayrollIssueOption("hold", $"Ask {FirstName(s.Detail.EmployeeName)} for it", $"Asked. {FirstName(s.Detail.EmployeeName)}’s pay is on hold."));
        if (settings.FlagSharedBankAccounts)
            foreach (var (key, shared) in SharedAccounts(slips))
                Add(key, "shared", shared.Select(s => s.EmployeeCode), $"{shared.Count} people share a bank account",
                    $"{string.Join(" and ", shared.Select(s => s.Detail.EmployeeName))} use the one ending {shared[0].Detail.AccountLast4}.",
                    new PayrollIssueOption("ok", "It’s correct", "Marked as correct."),
                    new PayrollIssueOption("hold", shared.Count == 2 ? "Hold both" : "Hold all", "These payments are on hold."));
        foreach (var e in employees.Where(e => !paid.ContainsKey(e.EmployeeCode) && e.JoiningDate <= last))
        {
            if (e.Status == EmployeeStatus.Exited && e.ExitDate is null)
                Add($"exit:{e.EmployeeCode}", "exit", [e.EmployeeCode], $"{e.FullName} left, but has no last working day",
                    "They won’t be paid. Add the date on their profile if they worked this month.",
                    new PayrollIssueOption("skip", "Leave them out", "Not in this payroll."));
            else if (e.ExitDate is null || e.ExitDate >= first)
                Add($"salary:{e.EmployeeCode}", "salary", [e.EmployeeCode], $"{e.FullName} has no salary",
                    "They won’t be paid until you set one on their profile.",
                    new PayrollIssueOption("skip", "Leave them out", "Not in this payroll."));
        }
        return issues;
    }

    /// <summary>What moved net pay since the month before, by cause. The parts add up to the difference.</summary>
    public static IReadOnlyList<PayrollMovement> Movements(IReadOnlyList<Payslip> now, IReadOnlyList<Payslip> before)
    {
        var old = before.ToDictionary(p => p.EmployeeCode, StringComparer.OrdinalIgnoreCase);
        var current = now.ToDictionary(p => p.EmployeeCode, StringComparer.OrdinalIgnoreCase);
        decimal joined = 0, raised = 0, left = 0, unpaid = 0, completed = 0, deductions = 0, claims = 0;
        int joiners = 0, raises = 0, leavers = 0, firstFullMonths = 0; decimal unpaidDays = 0;
        foreach (var p in now)
        {
            if (!old.TryGetValue(p.EmployeeCode, out var q)) { joined += p.Net; joiners++; continue; }
            if (p.Detail.LeftOn is { } on && on <= PayMonth.LastDay(p.Month)) { left += p.Net - q.Net; leavers++; continue; }
            var raise = p.Detail.FullMonthGross - q.Detail.FullMonthGross;
            if (raise != 0) { raised += raise; raises++; }
            unpaid += p.Gross - p.Detail.FullMonthGross;
            // Last month's shortfall comes back: as a first full month for someone who had just joined, or as fewer unpaid days.
            var shortfall = q.Detail.FullMonthGross - q.Gross;
            if (JoinedDuring(q)) { completed += shortfall; firstFullMonths++; } else unpaid += shortfall;
            unpaidDays += p.Detail.UnpaidDays;
            claims += p.Detail.Reimbursements - q.Detail.Reimbursements;
            deductions -= Deductions(p) - Deductions(q);
        }
        foreach (var q in before.Where(q => !current.ContainsKey(q.EmployeeCode))) { left -= q.Net; leavers++; }
        return new[]
        {
            new PayrollMovement($"{joiners} {(joiners == 1 ? "person" : "people")} joined", joined, joiners),
            new PayrollMovement($"{raises} salary {(raises == 1 ? "revision" : "revisions")}", raised, raises),
            new PayrollMovement($"{leavers} {(leavers == 1 ? "person" : "people")} left", left, leavers),
            new PayrollMovement($"{firstFullMonths} first full {(firstFullMonths == 1 ? "month" : "months")}", completed, firstFullMonths),
            new PayrollMovement(unpaid > 0 ? "Fewer unpaid days" : $"{unpaidDays:0.#} unpaid {(unpaidDays == 1 ? "day" : "days")}", unpaid, 0),
            new PayrollMovement("Expense claims", claims, 0),
            new PayrollMovement(deductions < 0 ? "Higher deductions" : "Lower deductions", deductions, 0),
        }.Where(m => m.Amount != 0).ToList();
    }

    /// <summary>Everyone whose net pay differs from the month before, with the main reason.</summary>
    public static IReadOnlyList<PayslipChange> Changes(IReadOnlyList<Payslip> now, IReadOnlyList<Payslip> before)
    {
        var old = before.ToDictionary(p => p.EmployeeCode, StringComparer.OrdinalIgnoreCase);
        return now.Select(p =>
        {
            var q = old.GetValueOrDefault(p.EmployeeCode);
            var reason = q is null
                    ? p.Detail.JoinedOn is { } j && PayMonth.Of(j) == p.Month ? $"Joined {j:d MMMM}" : "First pay here"
                : p.Detail.LeftOn is { } l && l <= PayMonth.LastDay(p.Month) ? $"Left {l:d MMMM}"
                : p.Detail.FullMonthGross != q.Detail.FullMonthGross ? "Salary revised"
                : p.Detail.UnpaidDays > 0 ? $"{p.Detail.UnpaidDays:0.#} {(p.Detail.UnpaidDays == 1 ? "day" : "days")} unpaid"
                : JoinedDuring(q) ? "First full month"
                : p.Detail.UnpaidDays != q.Detail.UnpaidDays ? "Back to a full month"
                : p.Detail.Reimbursements != q.Detail.Reimbursements ? "Expense claims"
                : "Deductions changed";
            return new PayslipChange(p.EmployeeCode, q?.Net, p.Net - (q?.Net ?? 0), reason);
        }).Where(c => c.PreviousNet is null || c.Change != 0).ToList();
    }

    /// <summary>
    /// The latest month whose figures are fixed or waiting for approval. Pay inputs dated in it or earlier
    /// can no longer change, or the approver would sign off something different from what is paid.
    /// </summary>
    public async Task<PayrollRun?> LockedRunCovering(Guid tenantId, DateOnly from, DateOnly to)
    {
        var runs = await payroll.ListPayrollRuns(tenantId);
        return runs.Where(r => r.Status != PayrollStatus.Preview
            && PayMonth.FirstDay(r.Month) <= to && PayMonth.LastDay(r.Month) >= from).MaxBy(r => r.Month);
    }

    private static bool JoinedDuring(Payslip p) => p.Detail.JoinedOn is { } on && on > PayMonth.FirstDay(p.Month) && on <= PayMonth.LastDay(p.Month);
    public static decimal Deductions(Payslip p) => p.Pf + p.Esi + p.ProfessionalTax + p.Tds;
    public static string Rupees(decimal amount) => IndianNumber.Rupees(amount);
    private static string FirstName(string name) => name.Split(' ')[0];
    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}

public static class IndianNumber
{
    /// <summary>₹2,20,68,600: the last three digits, then groups of two.</summary>
    public static string Rupees(decimal amount)
    {
        var digits = Math.Abs(TaxEngine.Round(amount)).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        var head = digits.Length > 3 ? digits[..^3] : "";
        var groups = new List<string>();
        for (; head.Length > 2; head = head[..^2]) groups.Insert(0, head[^2..]);
        if (head != "") groups.Insert(0, head);
        groups.Add(digits.Length > 3 ? digits[^3..] : digits);
        return $"{(amount < 0 ? "−" : "")}₹{string.Join(",", groups)}";
    }
}
