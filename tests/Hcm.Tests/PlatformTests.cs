using Hcm.Application;
using Hcm.Domain;
using Xunit;

namespace Hcm.Tests;

[Trait("Category", "Unit")]
public class PlatformTests
{
    [Fact]
    public void Totp_RoundTrips()
    {
        var secret = Totp.NewSecret();
        var now = DateTimeOffset.UtcNow;
        var code = Totp.Code(secret, now.ToUnixTimeSeconds() / 30);
        Assert.True(Totp.Verify(secret, code, now));
        Assert.False(Totp.Verify(secret, "000000", now) && code != "000000");
    }

    [Fact]
    public void WorkingDays_ExcludesWeekendsAndHolidays()
    {
        var holidays = new HashSet<DateOnly> { new(2026, 12, 25) };
        // Thu 24, Fri 25 (holiday), Sat 26, Sun 27, Mon 28 -> 2 working days
        Assert.Equal(2, WorkingDays.Between(new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 28), holidays));
    }

    [Fact]
    public void Masking_NeverShowsFullNumber()
    {
        Assert.Equal("XXXXXX234F", Masking.Mask("ABCDE1234F"));
        Assert.Equal("XXXXXXXX9012", Masking.Mask("1234 5678 9012"));
    }

    [Fact]
    public void PricingPlans_Exist()
    {
        Assert.Equal(99m, PricingPlans.Find("growth")!.PricePerEmployeeMonthly);
        Assert.Null(PricingPlans.Find("nope"));
    }

    [Fact]
    public void IndiaHolidays_Seed()
    {
        Assert.Contains(IndiaHolidays.ForYear(2027), h => h.Name == "Republic Day");
    }
}
