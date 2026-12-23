using Hcm.Domain;

namespace Hcm.Application;

public sealed record TaxCalculation(decimal TaxableIncome, decimal TaxBeforeRebate,
    decimal Rebate, decimal Cess, decimal TotalTax)
{
    /// <summary>Taken off tax just above the rebate limit.</summary>
    public decimal MarginalRelief { get; init; }
    public decimal Surcharge { get; init; }
}

/// <summary>
/// Data-driven India tax engine. Slabs, deductions, rebate, surcharge, cess, PF, ESI and professional
/// tax all come from TaxRuleSet, so a Budget change is a new rule version and not new code.
/// Money is decimal; tax rounds half-up to the rupee and ESI rounds up when the rules say so.
/// </summary>
public static class TaxEngine
{
    public static decimal Round(decimal value) =>
        Math.Round(value, 0, MidpointRounding.AwayFromZero);

    public static bool IsNewRegime(string regime) => !regime.Equals("Old", StringComparison.OrdinalIgnoreCase);

    public static TaxCalculation AnnualIncomeTax(TaxRuleSet rules, decimal annualGross,
        string regime, decimal annualDeductions = 0)
    {
        var isNew = IsNewRegime(regime);
        var slabs = isNew ? rules.NewRegimeSlabs : rules.OldRegimeSlabs;
        var standardDeduction = isNew ? rules.NewStandardDeduction : rules.OldStandardDeduction;
        // Chapter VI-A deductions (80C and others) apply in the old regime only.
        var taxable = Math.Max(0, annualGross - standardDeduction - (isNew ? 0 : annualDeductions));

        var tax = SlabTax(slabs, taxable);
        var rebateLimit = isNew ? rules.NewRebateLimit : rules.OldRebateLimit;
        var rebateMax = isNew ? rules.NewRebateMax : rules.OldRebateMax;
        var rebate = taxable <= rebateLimit ? Math.Min(tax, rebateMax) : 0;
        var relief = isNew && rules.NewRebateMarginalRelief && taxable > rebateLimit
            ? Math.Max(0, tax - (taxable - rebateLimit)) : 0;
        var afterRelief = tax - rebate - relief;
        var surcharge = Surcharge(slabs, isNew ? rules.NewSurcharge : rules.OldSurcharge, taxable, afterRelief);
        var cess = (afterRelief + surcharge) * rules.CessPercent / 100m;
        return new TaxCalculation(taxable, Round(tax), Round(rebate), Round(cess), Round(afterRelief + surcharge + cess))
            { MarginalRelief = Round(relief), Surcharge = Round(surcharge) };
    }

    private static decimal SlabTax(IReadOnlyList<TaxSlab> slabs, decimal taxable)
    {
        decimal tax = 0;
        foreach (var slab in slabs)
        {
            if (taxable <= slab.From) break;
            tax += (Math.Min(taxable, slab.To ?? taxable) - slab.From) * slab.RatePercent / 100m;
        }
        return tax;
    }

    /// <summary>
    /// Surcharge with marginal relief: crossing a step never costs more than the income above that step.
    /// </summary>
    private static decimal Surcharge(IReadOnlyList<TaxSlab> slabs, IReadOnlyList<SurchargeSlab> steps, decimal taxable, decimal tax)
    {
        var index = -1;
        for (var i = 0; i < steps.Count && taxable > steps[i].Above; i++) index = i;
        if (index < 0) return 0;
        var step = steps[index];
        var surcharge = tax * step.RatePercent / 100m;
        var rateBelow = index == 0 ? 0 : steps[index - 1].RatePercent;
        var mostPayable = SlabTax(slabs, step.Above) * (1 + rateBelow / 100m) + (taxable - step.Above);
        return Math.Max(0, Math.Min(surcharge, mostPayable - tax));
    }

    public static decimal ProfessionalTax(TaxRuleSet rules, string state, decimal monthGross, int month)
    {
        if (rules.ProfessionalTaxSlabs is null)
            return rules.ProfessionalTaxMonthlyByState.GetValueOrDefault(state);
        var slab = rules.ProfessionalTaxSlabs.TryGetValue(state, out var slabs)
            ? slabs.LastOrDefault(s => monthGross >= s.FromGross) : null;
        if (slab is null) return 0;
        return month == 2 ? slab.February ?? slab.Monthly : slab.Monthly;
    }

    public static decimal PfWage(TaxRuleSet rules, decimal basic) =>
        rules.PfOnActualBasic ? basic : Math.Min(basic, rules.PfWageCeiling);

    public static decimal Esi(TaxRuleSet rules, decimal gross, decimal ratePercent)
    {
        var amount = gross * ratePercent / 100m;
        return rules.EsiRoundUp ? Math.Ceiling(amount) : Round(amount);
    }

    /// <summary>Deductions for a full month at one salary, used for previews. Payroll uses PayrollService.</summary>
    public static (decimal Pf, decimal Esi, decimal Pt, decimal Tds) MonthlyDeductions(
        TaxRuleSet rules, SalaryAssignment salary, int month = 4)
    {
        var gross = salary.MonthlyGross;
        var pf = Round(PfWage(rules, salary.MonthlyBasic) * rules.PfRatePercent / 100m);
        var esi = gross <= rules.EsiWageThreshold ? Esi(rules, gross, rules.EsiEmployeeRatePercent) : 0;
        var tax = AnnualIncomeTax(rules, gross * 12, salary.Regime, salary.AnnualDeductions).TotalTax;
        return (pf, esi, ProfessionalTax(rules, salary.State, gross, month), Round(tax / 12m));
    }
}
