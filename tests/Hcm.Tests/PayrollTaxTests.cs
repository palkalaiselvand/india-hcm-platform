using Hcm.Application;
using Hcm.Domain;
namespace Hcm.Tests;
[Trait("Category", "Unit")]
public class PayrollTaxTests
{
    private readonly TaxRuleSet _rules = TaxRuleSet.IndiaDefault();
    [Fact] public void NewRegime_12LakhGross_RebateMakesTaxZero()
    {
        // Taxable 11.25L after 75k standard deduction; rebate covers slab tax.
        var c = TaxEngine.AnnualIncomeTax(_rules, 1_200_000, "New");
        Assert.Equal(0, c.TotalTax);
    }
    [Fact] public void NewRegime_24LakhGross_KnownTax()
    {
        // Taxable 23.25L: 20k+40k+60k+80k+81,250 = 281,250; +4% cess = 292,500.
        var c = TaxEngine.AnnualIncomeTax(_rules, 2_400_000, "New");
        Assert.Equal(292_500, c.TotalTax);
    }
    [Fact] public void Pf_CappedAtCeiling_EsiOnlyBelowThreshold()
    {
        var high = new SalaryAssignment(Guid.NewGuid(), Guid.NewGuid(), "E1", 60000, 24000, 16000, "Karnataka", "New", 0);
        var (pf, esi, pt, _) = TaxEngine.MonthlyDeductions(_rules, high);
        Assert.Equal(1800, pf); Assert.Equal(0, esi); Assert.Equal(200, pt);
        var low = high with { MonthlyBasic = 10000, MonthlyHra = 4000, MonthlyAllowances = 4000 };
        var (pf2, esi2, _, _) = TaxEngine.MonthlyDeductions(_rules, low);
        Assert.Equal(1200, pf2); Assert.Equal(135, esi2);
    }
}
