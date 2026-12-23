using Hcm.Domain;

namespace Hcm.Application;

public sealed record FilingItem(string Kind, string Period, string Title, string Detail, DateOnly Due, decimal Amount,
    int People, string Status, Guid? RunId, DateOnly? FiledOn = null, string Reference = "", string FiledBy = "")
{
    /// <summary>Who still has to share a PAN or UAN before this can be filed.</summary>
    public IReadOnlyList<PersonRef> Missing { get; init; } = [];
}
public sealed record PersonRef(string EmployeeCode, string Name);

/// <summary>
/// Registers, bank file, returns and due dates, all built from the figures frozen in payslips.
/// Nothing here reads a current salary, employee or tax rule. The exceptions are details that were
/// missing at the time: the bank account for pay that was held, and a PAN or UAN added later.
/// </summary>
public sealed class ComplianceService(IPayrollStore payroll, IPeopleStore people, ITenantStore tenants, ISecretBox secrets)
{
    public static class Kinds
    {
        public const string Tds = "TDS", Pf = "PF", Esi = "ESI", ProfessionalTax = "PT", Return = "TDS-RETURN";
        public static readonly string[] All = [Tds, Pf, Esi, ProfessionalTax, Return];
    }

    // The day of the next month professional tax is due. Other states use the 20th until someone checks theirs.
    private static readonly Dictionary<string, int> ProfessionalTaxDay = new()
        { ["Karnataka"] = 20, ["Maharashtra"] = 31, ["Telangana"] = 10, ["Andhra Pradesh"] = 10, ["West Bengal"] = 21, ["Gujarat"] = 15 };

    public async Task<IReadOnlyList<FilingItem>> Filings(Guid tenantId, DateOnly today)
    {
        var filed = (await payroll.ListFilings(tenantId)).ToLookup(f => (f.Kind, f.Period));
        var items = new List<FilingItem>();
        var details = await PayDetailsByCode(tenantId);
        var earliest = PayMonth.Of(PayMonth.TaxYearStart(today).AddMonths(-3));
        var runs = (await payroll.ListPayrollRuns(tenantId))
            .Where(r => !r.Duplicate && string.CompareOrdinal(r.Month, earliest) >= 0).OrderBy(r => r.Month).ToList();
        var quarters = new SortedDictionary<string, (DateOnly Due, List<Payslip> Slips, bool Complete, string Form)>(StringComparer.Ordinal);

        foreach (var run in runs)
        {
            var slips = AddMissingNumbers(await payroll.ListPayslips(tenantId, run.Id), details);
            var final = PayrollStatus.IsFinal(run.Status);
            var next = PayMonth.FirstDay(run.Month).AddMonths(1);
            var label = PayMonth.Label(run.Month);
            FilingItem Item(string kind, string period, string title, string detail, DateOnly due, decimal amount, int count, IEnumerable<Payslip>? missing = null)
            {
                var done = filed[(kind, period)].FirstOrDefault();
                var status = done is not null ? "Filed" : !final ? "AfterPayroll" : due < today ? "Overdue" : "Ready";
                return new(kind, period, title, detail, due, amount, count, status, run.Id, done?.FiledOn, done?.Reference ?? "", done?.FiledByName ?? "") { Missing = People(missing ?? []) };
            }

            var taxed = slips.Where(s => s.Tds > 0).ToList();
            // March's tax has until 30 April; every other month has until the 7th.
            var tdsDue = next.Month == 4 ? new DateOnly(next.Year, 4, 30) : next.AddDays(6);
            if (taxed.Count > 0)
                items.Add(Item(Kinds.Tds, run.Month, $"Pay TDS for {label}", "", tdsDue, taxed.Sum(s => s.Tds), taxed.Count,
                    taxed.Where(s => s.Detail.PanCipher == "")));
            var pf = slips.Where(s => s.Pf > 0).ToList();
            if (pf.Count > 0)
                items.Add(Item(Kinds.Pf, run.Month, $"File the PF return for {label}", "", next.AddDays(14),
                    pf.Sum(s => s.Pf + s.Detail.EmployerPf), pf.Count, pf.Where(s => s.Detail.UanCipher == "")));
            var esi = slips.Where(s => s.Esi > 0).ToList();
            if (esi.Count > 0)
                items.Add(Item(Kinds.Esi, run.Month, $"Pay ESI for {label}", "", next.AddDays(14),
                    esi.Sum(s => s.Esi + s.Detail.EmployerEsi), esi.Count));
            foreach (var state in slips.Where(s => s.ProfessionalTax > 0).GroupBy(s => s.Detail.State))
            {
                var day = Math.Min(ProfessionalTaxDay.GetValueOrDefault(state.Key, 20), DateTime.DaysInMonth(next.Year, next.Month));
                items.Add(Item(Kinds.ProfessionalTax, $"{run.Month}:{state.Key}", $"Pay professional tax for {label}", state.Key,
                    new DateOnly(next.Year, next.Month, day), state.Sum(s => s.ProfessionalTax), state.Count()));
            }

            var quarter = Quarter(PayMonth.FirstDay(run.Month));
            if (!quarters.TryGetValue(quarter.Key, out var q))
                q = (quarter.Due, [], true, (await payroll.GetTaxRules(tenantId, PayMonth.LastDay(run.Month))).SalaryTdsReturn);
            q.Slips.AddRange(slips.Where(s => s.Tds > 0));
            quarters[quarter.Key] = q with { Complete = q.Complete && final };
        }

        foreach (var (key, q) in quarters.Where(q => q.Value.Slips.Count > 0))
        {
            var done = filed[(Kinds.Return, key)].FirstOrDefault();
            var ended = today > q.Due.AddMonths(-1);
            items.Add(new(Kinds.Return, key, $"File {q.Form} for {QuarterLabel(key)}", "Quarterly salary TDS return", q.Due,
                q.Slips.Sum(s => s.Tds), q.Slips.Select(s => s.EmployeeCode).Distinct().Count(),
                done is not null ? "Filed" : !q.Complete || !ended ? "AfterPayroll" : q.Due < today ? "Overdue" : "Ready",
                null, done?.FiledOn, done?.Reference ?? "", done?.FiledByName ?? "") { Missing = People(q.Slips.Where(s => s.Detail.PanCipher == "")) });
        }
        return items.OrderBy(i => i.Due).ThenBy(i => i.Title).ToList();
    }

    private static List<PersonRef> People(IEnumerable<Payslip> slips) => slips.DistinctBy(s => s.EmployeeCode).Select(s => new PersonRef(s.EmployeeCode, s.Detail.EmployeeName)).ToList();
    private async Task<Dictionary<string, PayDetails>> PayDetailsByCode(Guid tenantId) =>
        (await people.ListPayDetails(tenantId)).ToDictionary(p => p.EmployeeCode, StringComparer.OrdinalIgnoreCase);

    /// <summary>A PAN or UAN is who someone is, not a figure, so one added after payroll was approved still counts.</summary>
    private static List<Payslip> AddMissingNumbers(IEnumerable<Payslip> slips, Dictionary<string, PayDetails> details) => slips.Select(s =>
        (s.Detail.PanCipher == "" || s.Detail.UanCipher == "") && details.TryGetValue(s.EmployeeCode, out var now) ? s with
        {
            Detail = s.Detail with
            {
                PanCipher = s.Detail.PanCipher == "" ? now.PanCipher : s.Detail.PanCipher, PanLast4 = s.Detail.PanCipher == "" ? now.PanLast4 : s.Detail.PanLast4,
                UanCipher = s.Detail.UanCipher == "" ? now.UanCipher : s.Detail.UanCipher, UanLast4 = s.Detail.UanCipher == "" ? now.UanLast4 : s.Detail.UanLast4,
            },
        } : s).ToList();

    private static (string Key, DateOnly Due) Quarter(DateOnly month) => month.Month switch
    {
        >= 4 and <= 6 => ($"{month.Year}-Q1", new(month.Year, 7, 31)),
        >= 7 and <= 9 => ($"{month.Year}-Q2", new(month.Year, 10, 31)),
        >= 10 => ($"{month.Year}-Q3", new(month.Year + 1, 1, 31)),
        _ => ($"{month.Year - 1}-Q4", new(month.Year, 5, 31)),
    };
    private static string QuarterLabel(string key) => key[^2..] switch
    {
        "Q1" => "April to June", "Q2" => "July to September", "Q3" => "October to December", _ => "January to March",
    };

    public static object Registers(PayrollRun run, IReadOnlyList<Payslip> slips) => new
    {
        month = run.Month, status = run.Status, taxRuleVersion = run.TaxRuleVersion,
        pfRegister = slips.Where(x => x.Pf > 0).Select(x => new { x.EmployeeCode, name = x.Detail.EmployeeName, uan = x.Detail.UanLast4,
            pfWage = x.Detail.PfWage, employeePf = x.Pf, employerPf = x.Detail.EmployerPf, employerEps = x.Detail.EmployerEps }),
        esiRegister = slips.Where(x => x.Esi > 0).Select(x => new { x.EmployeeCode, name = x.Detail.EmployeeName,
            wages = x.Gross, employeeEsi = x.Esi, employerEsi = x.Detail.EmployerEsi }),
        ptRegister = slips.Where(x => x.ProfessionalTax > 0).Select(x => new { x.EmployeeCode, name = x.Detail.EmployeeName,
            state = x.Detail.State, amount = x.ProfessionalTax }),
        tdsRegister = slips.Select(x => new { x.EmployeeCode, name = x.Detail.EmployeeName, gross = x.Gross, tds = x.Tds,
            regime = x.Detail.Regime, projectedAnnualTax = x.Detail.ProjectedAnnualTax }),
        totals = new
        {
            pf = slips.Sum(x => x.Pf), employerPf = slips.Sum(x => x.Detail.EmployerPf),
            esi = slips.Sum(x => x.Esi), employerEsi = slips.Sum(x => x.Detail.EmployerEsi),
            pt = slips.Sum(x => x.ProfessionalTax), tds = slips.Sum(x => x.Tds), net = slips.Sum(x => x.Net),
        },
    };

    /// <summary>
    /// Salary transfer file: one line for each person who is being paid, with their full account number.
    /// With heldPay, it lists only the people whose pay was held, using the bank details they have now.
    /// Throws when the run is not approved or a line could not be paid.
    /// </summary>
    public async Task<string> BankFile(PayrollRun run, IReadOnlyList<Payslip> slips, bool heldPay = false)
    {
        if (!PayrollStatus.IsFinal(run.Status))
            throw Rule.Conflict("The bank file is ready once a second person approves this payroll.");
        var payable = slips.Where(s => s.Detail.OnHold == heldPay && s.Net > 0).ToList();
        if (heldPay)
        {
            var now = await PayDetailsByCode(run.TenantId);
            payable = payable.Select(s => now.TryGetValue(s.EmployeeCode, out var p)
                ? s with { Detail = s.Detail with { AccountCipher = p.AccountCipher, Ifsc = p.Ifsc } } : s).ToList();
        }
        if (payable.Count == 0) throw Rule.Conflict(heldPay ? "Nobody’s pay is on hold in this payroll." : "There is nobody to pay in this payroll.");
        var missing = payable.Where(s => s.Detail.AccountCipher == "" || !Checks.IsIfsc(s.Detail.Ifsc)).ToList();
        if (missing.Count > 0)
            throw Rule.Conflict($"{missing.Count} {(missing.Count == 1 ? "person has" : "people have")} no bank account: {string.Join(", ", missing.Take(5).Select(s => s.EmployeeCode))}. Nothing was exported.");
        var settings = await tenants.GetSettings(run.TenantId);
        var debit = settings.DebitAccountCipher == "" ? "" : secrets.Unprotect(settings.DebitAccountCipher);
        var payday = (heldPay ? IndiaTime.Today() : settings.PaydayFor(run.Month)).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
        return Csv.Write(["payment_mode", "debit_account", "beneficiary_name", "beneficiary_account", "ifsc", "amount", "payment_date", "reference", "employee_code"],
            payable.Select(s => new[]
            {
                s.Net >= 200000 ? "RTGS" : "NEFT", debit, s.Detail.EmployeeName, secrets.Unprotect(s.Detail.AccountCipher), s.Detail.Ifsc,
                s.Net.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), payday, $"SAL{run.Month.Replace("-", "")}{s.EmployeeCode}", s.EmployeeCode,
            }));
    }

    /// <summary>Text the EPFO portal accepts for its monthly electronic return (ECR).</summary>
    public async Task<string> PfReturn(PayrollRun run, IReadOnlyList<Payslip> slips)
    {
        if (!PayrollStatus.IsFinal(run.Status))
            throw Rule.Conflict("The PF return is ready once a second person approves this payroll.");
        var covered = AddMissingNumbers(slips, await PayDetailsByCode(run.TenantId)).Where(s => s.Pf > 0).ToList();
        var missing = covered.Where(s => s.Detail.UanCipher == "").ToList();
        if (missing.Count > 0)
            throw Rule.Conflict($"{missing.Count} {(missing.Count == 1 ? "person has" : "people have")} no UAN: {string.Join(", ", missing.Take(5).Select(s => s.EmployeeCode))}.");
        return string.Join("\r\n", covered.Select(s => string.Join("#~#", new[]
        {
            secrets.Unprotect(s.Detail.UanCipher), s.Detail.EmployeeName.ToUpperInvariant().Replace("#", ""),
            $"{s.Gross:0}", $"{s.Detail.PfWage:0}", $"{s.Detail.PfWage:0}", $"{s.Detail.PfWage:0}",
            $"{s.Pf:0}", $"{s.Detail.EmployerEps:0}", $"{s.Detail.EmployerPf - s.Detail.EmployerEps:0}", $"{s.Detail.UnpaidDays:0}", "0",
        })));
    }

    /// <summary>The figures for the yearly salary TDS certificate (Form 130, or Form 16 before 2026-27), or null when nothing was paid.</summary>
    public async Task<object?> AnnualCertificate(Guid tenantId, string employeeCode, DateOnly inTaxYear)
    {
        var start = PayMonth.TaxYearStart(inTaxYear);
        var end = start.AddMonths(11);
        var slips = AddMissingNumbers((await payroll.ListFinalPayslips(tenantId, PayMonth.Of(start), PayMonth.Of(end)))
            .Where(s => s.EmployeeCode.Equals(employeeCode, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Month), await PayDetailsByCode(tenantId));
        if (slips.Count == 0) return null;
        var last = slips[^1];
        // The version frozen into the last payslip, not whatever is published today.
        var versions = await payroll.ListTaxRules(tenantId);
        var rules = versions.FirstOrDefault(v => v.Version == last.TaxRuleVersion) ?? TaxRuleSet.InForce(versions, PayMonth.LastDay(last.Month));
        var form = TaxRuleSet.InForce(versions, end).SalaryTdsCertificate;
        var settings = await tenants.GetSettings(tenantId);
        var gross = slips.Sum(s => s.Gross);
        var tax = TaxEngine.AnnualIncomeTax(rules, gross, last.Detail.Regime, last.Detail.AnnualDeductions);
        var deducted = slips.Sum(s => s.Tds);
        var missing = new List<string>();
        if (settings.Pan == "") missing.Add("Company PAN");
        if (settings.Tan == "") missing.Add("Company TAN");
        if (last.Detail.PanCipher == "") missing.Add("Employee PAN");
        if (slips.Count < 12 && last.Month != PayMonth.Of(end)) missing.Add($"Payroll after {PayMonth.Label(last.Month)}");
        return new
        {
            form, employeeCode = last.EmployeeCode, employeeName = last.Detail.EmployeeName, panEnding = last.Detail.PanLast4,
            taxYear = PayMonth.TaxYear(start), regime = last.Detail.Regime, months = slips.Count,
            grossSalary = gross, professionalTax = slips.Sum(s => s.ProfessionalTax), providentFund = slips.Sum(s => s.Pf),
            taxableIncome = tax.TaxableIncome, taxPayable = tax.TotalTax, tdsDeducted = deducted, balance = tax.TotalTax - deducted,
            quarters = slips.GroupBy(s => Quarter(PayMonth.FirstDay(s.Month)).Key)
                .Select(g => new { quarter = QuarterLabel(g.Key), paid = g.Sum(s => s.Gross), tds = g.Sum(s => s.Tds) }),
            missing, note = $"A preview from approved payslips. The certificate itself comes from the income tax portal after the last {rules.SalaryTdsReturn} is filed.",
        };
    }
}

public static class Csv
{
    public static string Write(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows) =>
        string.Join("\r\n", rows.Prepend(header).Select(r => string.Join(",", r.Select(Cell)))) + "\r\n";

    /// <summary>Quotes a value, and stops spreadsheets from running a name that starts like a formula.</summary>
    private static string Cell(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0]) && !decimal.TryParse(value, out _)) value = "'" + value;
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
