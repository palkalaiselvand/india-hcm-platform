using Hcm.Domain;

namespace Hcm.Application;

public sealed record TaxCalculation(decimal TaxableIncome, decimal TaxBeforeRebate,
    decimal Rebate, decimal Cess, decimal TotalTax);

/// <summary>
/// Data-driven India tax engine. Slabs, deductions, rebate, cess, PF/ESI/PT
/// all come from TaxRuleSet — a Budget change is a new rule version, not code.
/// Money is decimal; rounding is to the nearest rupee (half-up).
/// </summary>
public static class TaxEngine
{
    public static decimal Round(decimal value) =>
        Math.Round(value, 0, MidpointRounding.AwayFromZero);

    public static TaxCalculation AnnualIncomeTax(TaxRuleSet rules, decimal annualGross,
        string regime, decimal annualDeductions = 0)
    {
        var isNew = !regime.Equals("Old", StringComparison.OrdinalIgnoreCase);
        var slabs = isNew ? rules.NewRegimeSlabs : rules.OldRegimeSlabs;
        var standardDeduction = isNew ? rules.NewStandardDeduction : rules.OldStandardDeduction;
        // Chapter VI-A deductions (80C etc.) apply in old regime; new regime ignores them.
        var taxable = Math.Max(0, annualGross - standardDeduction - (isNew ? 0 : annualDeductions));

        decimal tax = 0;
        foreach (var slab in slabs)
        {
            if (taxable <= slab.From) break;
            var upper = slab.To ?? taxable;
            tax += (Math.Min(taxable, upper) - slab.From) * slab.RatePercent / 100m;
        }
        var rebateLimit = isNew ? rules.NewRebateLimit : rules.OldRebateLimit;
        var rebateMax = isNew ? rules.NewRebateMax : rules.OldRebateMax;
        var rebate = taxable <= rebateLimit ? Math.Min(tax, rebateMax) : 0;
        var cess = (tax - rebate) * rules.CessPercent / 100m;
        return new TaxCalculation(taxable, Round(tax), Round(rebate), Round(cess),
            Round(tax - rebate + cess));
    }

    public static (decimal Pf, decimal Esi, decimal Pt, decimal Tds) MonthlyDeductions(
        TaxRuleSet rules, SalaryAssignment salary)
    {
        var pfWage = rules.PfOnActualBasic ? salary.MonthlyBasic
            : Math.Min(salary.MonthlyBasic, rules.PfWageCeiling);
        var pf = Round(pfWage * rules.PfRatePercent / 100m);
        var esi = salary.MonthlyGross <= rules.EsiWageThreshold
            ? Round(salary.MonthlyGross * rules.EsiEmployeeRatePercent / 100m) : 0;
        var pt = rules.ProfessionalTaxMonthlyByState.TryGetValue(salary.State, out var amount)
            ? amount : 0;
        var annualTax = AnnualIncomeTax(rules, salary.MonthlyGross * 12, salary.Regime,
            salary.AnnualDeductions).TotalTax;
        var tds = Round(annualTax / 12m);
        return (pf, esi, pt, tds);
    }
}

public sealed class PayrollService(IHcmStore store)
{
    /// <summary>Creates a Preview run with frozen payslip snapshots + rule version.</summary>
    public PayrollRun RunPreview(Guid tenantId, string month)
    {
        var rules = store.GetTaxRules(tenantId);
        var salaries = store.ListSalaries(tenantId);
        var run = new PayrollRun(Guid.NewGuid(), tenantId, month, "Preview", salaries.Count,
            0, 0, rules.Version, DateTimeOffset.UtcNow);
        store.SavePayrollRun(run); // parent row first (FK from payslips)
        decimal totalGross = 0, totalNet = 0;
        foreach (var salary in salaries)
        {
            var (pf, esi, pt, tds) = TaxEngine.MonthlyDeductions(rules, salary);
            var net = salary.MonthlyGross - pf - esi - pt - tds;
            store.SavePayslip(new Payslip(Guid.NewGuid(), tenantId, run.Id, salary.EmployeeCode,
                month, salary.MonthlyGross, pf, esi, pt, tds, net, rules.Version));
            totalGross += salary.MonthlyGross; totalNet += net;
        }
        run = run with { TotalGross = totalGross, TotalNet = totalNet };
        store.SavePayrollRun(run);
        return run;
    }
}
