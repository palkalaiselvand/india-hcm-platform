using Hcm.Application;
using Hcm.Domain;
using Hcm.Infrastructure;

namespace Hcm.Tests;

[Trait("Category", "Unit")]
public class TaxEngineUnitTests
{
    private static readonly TaxRuleSet Rules = TaxRuleSet.IndiaDefault();
    private static SalaryAssignment Salary(decimal basic, decimal hra, decimal allowances, string state = "Karnataka") =>
        new(Guid.NewGuid(), Guid.NewGuid(), "E1", basic, hra, allowances, state, "New", 0);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(475000, 0)]          // taxable 4,00,000 after the standard deduction, 0% slab
    [InlineData(1275000, 0)]         // taxable 12,00,000: the rebate wipes the tax
    [InlineData(1285000, 10400)]     // taxable 12,10,000: 10,000 above the limit, plus 4% cess
    [InlineData(1350000, 74100)]     // taxable 12,75,000: past the relief, 71,250 of slab tax plus cess
    [InlineData(2400000, 292500)]
    public void NewRegime_KnownValues(decimal gross, decimal expected) =>
        Assert.Equal(expected, TaxEngine.AnnualIncomeTax(Rules, gross, "New").TotalTax);

    [Fact]
    public void NewRegime_EarningOneRupeeMoreNeverCostsMoreThanThatRupeeAndCess()
    {
        for (var gross = 1_275_000m; gross < 1_400_000; gross += 500)
        {
            var step = TaxEngine.AnnualIncomeTax(Rules, gross + 500, "New").TotalTax - TaxEngine.AnnualIncomeTax(Rules, gross, "New").TotalTax;
            Assert.InRange(step, 0, 521);
        }
    }

    [Fact]
    public void Surcharge_AppliesAbove50Lakh_WithRelief()
    {
        Assert.Equal(0, TaxEngine.AnnualIncomeTax(Rules, 5_075_000, "New").Surcharge);
        var justAbove = TaxEngine.AnnualIncomeTax(Rules, 5_085_000, "New");
        // 10,000 over the step adds 3,000 of tax, so at most 7,000 of surcharge.
        Assert.Equal(7000, justAbove.Surcharge);
        var well = TaxEngine.AnnualIncomeTax(Rules, 8_075_000, "New");
        Assert.Equal(TaxEngine.Round(well.TaxBeforeRebate * 0.10m), well.Surcharge);
        Assert.Equal(0, TaxEngine.AnnualIncomeTax(TaxRuleSet.IndiaVersions[0], 8_075_000, "New").Surcharge); // version 1 stays as released
    }

    [Fact]
    public void OldRegime_DeductionsApply_NewRegimeIgnoresThem()
    {
        Assert.True(TaxEngine.AnnualIncomeTax(Rules, 1500000, "Old", 300000).TotalTax < TaxEngine.AnnualIncomeTax(Rules, 1500000, "Old").TotalTax);
        Assert.Equal(TaxEngine.AnnualIncomeTax(Rules, 1500000, "New", 300000).TotalTax, TaxEngine.AnnualIncomeTax(Rules, 1500000, "New").TotalTax);
    }

    [Fact]
    public void OldRegime_RebateUpTo5LakhTaxable()
    {
        var calc = TaxEngine.AnnualIncomeTax(Rules, 550000, "Old"); // taxable 5,00,000
        Assert.Equal(0, calc.TotalTax);
        Assert.True(calc.Rebate > 0);
    }

    [Fact]
    public void Cess_IsFourPercentOfTaxAfterRebate()
    {
        var calc = TaxEngine.AnnualIncomeTax(Rules, 2400000, "New");
        Assert.Equal(TaxEngine.Round((calc.TaxBeforeRebate - calc.Rebate) * 0.04m), calc.Cess);
    }

    [Fact]
    public void CustomRules_ChangeResultWithoutCodeChange()
    {
        var custom = Rules with { CessPercent = 0, ProfessionalTaxSlabs = new Dictionary<string, IReadOnlyList<ProfessionalTaxSlab>> { ["Karnataka"] = [new(50000, 250)] } };
        Assert.True(TaxEngine.AnnualIncomeTax(custom, 2400000, "New").TotalTax < TaxEngine.AnnualIncomeTax(Rules, 2400000, "New").TotalTax);
        Assert.Equal(250, TaxEngine.MonthlyDeductions(custom, Salary(50000, 20000, 10000)).Pt);
    }

    [Fact]
    public void MonthlyDeductions_PfCeiling_EsiThreshold_UnknownStateZero()
    {
        var d = TaxEngine.MonthlyDeductions(Rules, Salary(100000, 40000, 10000, "Tamil Nadu"));
        Assert.Equal(3000, d.Pf);       // 12% of the 25,000 ceiling from 17 September 2026
        Assert.Equal(0, d.Esi);         // gross above 21,000
        Assert.Equal(208, d.Pt);
        var d2 = TaxEngine.MonthlyDeductions(Rules, Salary(10000, 4000, 4000, "Atlantis"));
        Assert.Equal(1200, d2.Pf);
        Assert.Equal(135, d2.Esi);      // 0.75% of 18,000
        Assert.Equal(0, d2.Pt);
        Assert.Equal(0, d2.Tds);
    }

    [Theory]
    [InlineData(17133, 129)]            // 128.4975
    [InlineData(16000, 120)]
    public void Esi_RoundsUpToTheNextRupee(decimal gross, decimal expected) => Assert.Equal(expected, TaxEngine.Esi(Rules, gross, 0.75m));

    [Theory]
    [InlineData("Karnataka", 15000, 6, 0)]
    [InlineData("Karnataka", 24999, 6, 0)]
    [InlineData("Karnataka", 25000, 6, 200)]
    [InlineData("Karnataka", 25000, 2, 300)]
    [InlineData("Maharashtra", 7500, 6, 0)]
    [InlineData("Maharashtra", 9000, 6, 175)]
    [InlineData("Maharashtra", 30000, 2, 300)]
    [InlineData("Delhi", 90000, 6, 0)]
    public void ProfessionalTax_FollowsStateSlabs(string state, decimal gross, int month, decimal expected) =>
        Assert.Equal(expected, TaxEngine.ProfessionalTax(Rules, state, gross, month));

    [Fact]
    public void Rules_ChangeWithTheDate()
    {
        TaxRuleSet On(int y, int m, int d) => TaxRuleSet.InForce(TaxRuleSet.IndiaVersions, new(y, m, d));
        Assert.Equal(15000, On(2026, 9, 16).PfWageCeiling);
        Assert.Equal(25000, On(2026, 9, 17).PfWageCeiling);
        Assert.Equal(("Form 16", "Form 24Q"), (On(2026, 3, 31).SalaryTdsCertificate, On(2026, 3, 31).SalaryTdsReturn));
        Assert.Equal(("Form 130", "Form 138"), (On(2026, 4, 1).SalaryTdsCertificate, On(2026, 4, 1).SalaryTdsReturn));
        Assert.Equal(1, TaxRuleSet.InForce(TaxRuleSet.IndiaVersions, new(2020, 1, 1)).Version); // before the first one, use the first one
    }

    [Fact]
    public void PfOnActualBasic_RemovesCeiling() =>
        Assert.Equal(12000, TaxEngine.MonthlyDeductions(Rules with { PfOnActualBasic = true }, Salary(100000, 0, 0, "Delhi")).Pf);

    [Theory]
    [InlineData(100.4, 100)]
    [InlineData(100.5, 101)]   // half-up, not banker's
    [InlineData(-100.5, -101)]
    public void Round_HalfUp(decimal input, decimal expected) => Assert.Equal(expected, TaxEngine.Round(input));

    [Fact]
    public void TaxRules_WithGapsOrMissingParts_AreRefused()
    {
        Assert.False(Checks.TaxRules(Rules).Failed);
        Assert.True(Checks.TaxRules(Rules with { NewRegimeSlabs = [new(0, 400000, 0), new(500000, null, 5)] }).Failed);
        Assert.True(Checks.TaxRules(Rules with { NewRegimeSlabs = [] }).Failed);
        Assert.True(Checks.TaxRules(Rules with { CessPercent = -1 }).Failed);
        Assert.True(Checks.TaxRules(Rules with { NewSurcharge = null! }).Failed);
        Assert.True(Checks.TaxRules(Rules with { ProfessionalTaxSlabs = new Dictionary<string, IReadOnlyList<ProfessionalTaxSlab>> { ["Karnataka"] = null! } }).Failed);
    }
}

[Trait("Category", "Unit")]
public class DomainUnitTests
{
    [Theory]
    [InlineData("TechNova Solutions", "technova-solutions")]
    [InlineData("  A  B!! C  ", "a-b-c")]
    [InlineData("!!!", "tenant")]
    [InlineData("", "tenant")]
    public void Slug_From(string name, string expected) => Assert.Equal(expected, Slug.From(name));

    [Theory]
    [InlineData("ABCDE1234F", "XXXXXX234F")]
    [InlineData("1234 5678 9012", "XXXXXXXX9012")]
    [InlineData("12", "XXXX")]
    public void Masking_NeverRevealsMoreThanLast4(string input, string expected) => Assert.Equal(expected, Masking.Mask(input));

    [Fact]
    public void Roles_PermissionsMatrix()
    {
        Assert.True(Roles.Has([Roles.TenantAdmin], Permissions.PayrollApprove));
        Assert.True(Roles.Has([Roles.HrAdmin], Permissions.LeaveApprove));
        Assert.False(Roles.Has([Roles.HrAdmin], Permissions.PayrollApprove));
        Assert.True(Roles.Has([Roles.PayrollAdmin], Permissions.PayrollPrepare));
        Assert.False(Roles.Has([Roles.PayrollAdmin], Permissions.PayrollApprove)); // preparing and approving stay apart
        Assert.Empty(Roles.PermissionsFor([Roles.Employee]));
        Assert.False(Roles.Has(["NoSuchRole"], Permissions.EmployeeRead));
        Assert.Equal(Roles.PermissionsFor([Roles.Manager]).Count, Roles.PermissionsFor([Roles.Manager, Roles.Manager]).Count); // distinct
    }

    [Fact]
    public void EmployeeStatus_ValidateAndNormalize()
    {
        Assert.True(EmployeeStatus.IsValid("active"));
        Assert.False(EmployeeStatus.IsValid("Fired"));
        Assert.Equal("OnNotice", EmployeeStatus.Normalize("onnotice"));
    }

    [Fact]
    public void WorkingDays_WeekendsHolidaysAndEmptyRange()
    {
        var holidays = new HashSet<DateOnly> { new(2026, 12, 25) }; // Friday
        Assert.Equal(2, WorkingDays.Between(new(2026, 12, 24), new(2026, 12, 28), holidays));
        Assert.Equal(3, WorkingDays.Between(new(2026, 12, 24), new(2026, 12, 28), holidays, WeekendDays.SundayOnly));
        Assert.Equal(0, WorkingDays.Between(new(2026, 12, 26), new(2026, 12, 27), holidays)); // Sat-Sun
        Assert.Equal(5, WorkingDays.Between(new(2027, 1, 4), new(2027, 1, 8), new HashSet<DateOnly>()));
    }

    [Fact]
    public void IndiaHolidays_SixNationalDays()
    {
        var days = IndiaHolidays.ForYear(2027);
        Assert.Equal(6, days.Length);
        Assert.Contains(days, d => d.Date == new DateOnly(2027, 1, 26) && d.Name == "Republic Day");
        Assert.Contains(days, d => d.Date == new DateOnly(2027, 8, 15));
    }

    private static System.Text.Json.JsonElement Annual(SalaryStructure s) =>
        System.Text.Json.JsonSerializer.SerializeToElement(s.Breakup()).GetProperty("annual");

    [Fact]
    public void SalaryStructure_BreakupSumsToCtc_WithBasicAtHalf()
    {
        var annual = Annual(new(2400000));
        Assert.Equal(2400000, new[] { "basic", "hra", "allowances", "employerPf", "gratuity" }.Sum(p => annual.GetProperty(p).GetDecimal()));
        Assert.Equal(1200000, annual.GetProperty("basic").GetDecimal());   // the labour codes ask for at least half
        Assert.Equal(480000, annual.GetProperty("hra").GetDecimal());
        Assert.Equal(36000, annual.GetProperty("employerPf").GetDecimal()); // capped at 3,000 a month
        Assert.Equal(144000, Annual(new(2400000, PfCapped: false)).GetProperty("employerPf").GetDecimal());
    }

    [Fact]
    public void SalarySplit_AddsUp()
    {
        foreach (var pay in new[] { 1m, 33333m, 65000m, 140001m })
        {
            var (basic, hra, allowances) = SalaryRules.Split(pay);
            Assert.Equal(pay, basic + hra + allowances);
            Assert.True(basic * 2 >= pay && allowances >= 0);
        }
    }

    [Theory]
    [InlineData(0, "₹0")]
    [InlineData(999, "₹999")]
    [InlineData(100000, "₹1,00,000")]
    [InlineData(22068600, "₹2,20,68,600")]
    [InlineData(-1500, "−₹1,500")]
    public void Rupees_UseIndianGrouping(decimal amount, string expected) => Assert.Equal(expected, IndianNumber.Rupees(amount));

    [Fact]
    public void Catalogues()
    {
        Assert.Equal(99, PricingPlans.Find("GROWTH")!.PricePerEmployeeMonthly);
        Assert.Null(PricingPlans.Find("platinum"));
        Assert.Equal(12, LeavePolicy.AnnualQuota["Casual"]);
        Assert.Equal(8, Onboarding.DefaultChecklist.Length);
        Assert.Contains("Hired", CandidateStages.All);
        Assert.Equal(6, MarketplaceCatalogue.Apps.Length);
    }

    [Fact]
    public void Payday_LastDayOrADayInTheNextMonth()
    {
        Assert.Equal(new DateOnly(2027, 2, 28), new TenantSettings(Guid.Empty).PaydayFor("2027-02"));
        Assert.Equal(new DateOnly(2027, 1, 7), (new TenantSettings(Guid.Empty) { Payday = 7 }).PaydayFor("2026-12"));
    }

    [Fact]
    public void Csv_StopsFormulasAndQuotes()
    {
        var csv = Csv.Write(["name"], [["=HYPERLINK(\"http://x\")"], ["-5"], ["a \"b\", c"]]);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", csv);
        Assert.Contains("\"-5\"", csv);
        Assert.Contains("\"a \"\"b\"\", c\"", csv);
    }
}

[Trait("Category", "Unit")]
public class SecurityUnitTests
{
    private const string Key = "test-signing-key-0123456789abcdef-0123";

    [Fact]
    public void PasswordHasher_RoundTrip_WrongPasswordAndGarbageHashRejected()
    {
        var hasher = new Pbkdf2PasswordHasher();
        var hash = hasher.Hash("Password@123");
        Assert.True(hasher.Verify("Password@123", hash));
        Assert.False(hasher.Verify("Wrong@12345", hash));
        Assert.False(hasher.Verify("Password@123", "not-a-hash"));
        Assert.False(hasher.Verify("", ""));
        Assert.NotEqual(hash, hasher.Hash("Password@123")); // salted
    }

    [Fact]
    public void Jwt_IssueValidate_TamperedExpiredAndWrongKeyRejected()
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme", "acme", "Trial", DateTimeOffset.UtcNow);
        var user = new User(Guid.NewGuid(), tenant.Id, "Admin", "a@acme.example", "x", [Roles.TenantAdmin], DateTimeOffset.UtcNow);
        var tokens = new JwtTokenService(Key);
        var token = tokens.Issue(user, tenant);
        var validated = tokens.Validate(token);
        Assert.Equal(tenant.Id, validated!.TenantId);
        Assert.Contains(Roles.TenantAdmin, validated.Roles);
        Assert.Null(tokens.Validate(token + "tamper"));
        Assert.Null(new JwtTokenService("other-signing-key-0123456789abcdef-012").Validate(token));
        Assert.Null(tokens.Validate("not-a-jwt"));
        Assert.Null(tokens.Validate("a.b.c"));
        Assert.Null(tokens.Validate(new JwtTokenService(Key, TimeSpan.FromMinutes(-5)).Issue(user, tenant)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("dev-only-signing-key-change-me-in-production")]
    public void Keys_MissingShortOrPublished_AreRefused(string? key)
    {
        Assert.Contains("Auth:SigningKey", Assert.Throws<InvalidOperationException>(() => SecretKeys.Require(key, "Auth:SigningKey")).Message);
        Assert.ThrowsAny<InvalidOperationException>(() => new JwtTokenService(key ?? ""));
    }

    [Fact]
    public void SecretBox_RoundTrip_FreshNonce_TamperAndWrongKeyRejected()
    {
        var box = new AesSecretBox(Key);
        var cipher = box.Protect("ABCDE1234F");
        Assert.Equal("ABCDE1234F", box.Unprotect(cipher));
        Assert.DoesNotContain("ABCDE", cipher);
        Assert.NotEqual(cipher, box.Protect("ABCDE1234F"));
        Assert.Equal(box.Fingerprint("x"), box.Fingerprint("x"));
        Assert.NotEqual(box.Fingerprint("x"), box.Fingerprint("y"));
        Assert.ThrowsAny<Exception>(() => new AesSecretBox("another-key-0123456789abcdef-0123456").Unprotect(cipher));
    }

    [Fact]
    public void Totp_VerifyWindow_AndRejectsBadCodes()
    {
        var secret = Totp.NewSecret();
        var now = DateTimeOffset.UtcNow;
        var code = Totp.Code(secret, now.ToUnixTimeSeconds() / 30);
        Assert.True(Totp.Verify(secret, code, now));
        Assert.True(Totp.Verify(secret, code, now.AddSeconds(30)));   // drift window
        Assert.False(Totp.Verify(secret, code, now.AddMinutes(5)));
        Assert.False(Totp.Verify(secret, "12345", now));
        Assert.False(Totp.Verify(secret, "abcdef", now));
        Assert.NotEqual(secret, Totp.NewSecret());
    }

    [Fact]
    public void Razorpay_AcceptsOnlySignedCapturedPayments()
    {
        const string secret = "whsec_test";
        var (tenant, invoice) = (Guid.NewGuid(), Guid.NewGuid());
        var body = $$$"""{"event":"payment.captured","payload":{"payment":{"entity":{"id":"pay_1","order_id":"order_1","amount":116820,"currency":"INR","notes":{"invoice":"{{{tenant}}}:{{{invoice}}}" } } } } }""";
        static string Sign(string text, string key) => Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        var gateway = new RazorpayGateway(new("key", "secret", secret), new HttpClient());
        var payment = gateway.ReadWebhook(body, Sign(body, secret));
        Assert.Equal((tenant, invoice, "order_1", "pay_1", 1168.20m, "INR"), (payment!.TenantId, payment.InvoiceId, payment.OrderId, payment.PaymentId, payment.Amount, payment.Currency));
        Assert.Throws<UnauthorizedAccessException>(() => gateway.ReadWebhook(body, null));
        Assert.Throws<UnauthorizedAccessException>(() => gateway.ReadWebhook(body, Sign(body, "wrong")));
        Assert.Throws<UnauthorizedAccessException>(() => gateway.ReadWebhook(body.Replace("116820", "1"), Sign(body, secret)));
        // Without a secret nothing can be checked, so nothing is accepted, even when signed with an empty key.
        Assert.Throws<UnauthorizedAccessException>(() => new RazorpayGateway(new("key", "secret", ""), new HttpClient()).ReadWebhook(body, Sign(body, "")));
        var other = body.Replace("payment.captured", "payment.failed");
        Assert.Null(gateway.ReadWebhook(other, Sign(other, secret)));
        Assert.False(new RazorpayGateway(new("key", "secret", null), new HttpClient()).IsConfigured);
    }
}

[Trait("Category", "Unit")]
public class ServiceUnitTests
{
    private readonly World _w = new();
    private Task<(Tenant Tenant, User Admin)> Signup(string company, string email = "a@acme.example", string password = "Password@123") =>
        new TenantOnboardingService(_w.Store, _w.Store, _w.Store, _w.Hasher).Signup(company, "Admin", email, password);

    [Fact]
    public async Task Signup_CreatesTenantAdminAndAudit_DuplicateNameRefused()
    {
        var (tenant, admin) = await Signup("Acme India", "Admin@Acme.example");
        Assert.Equal("acme-india", tenant.Slug);
        Assert.Equal("admin@acme.example", admin.Email);
        Assert.Equal(1, (await _w.Store.QueryAudit(tenant.Id, new(), 1, 10)).Total);
        Assert.Equal(RuleKind.Conflict, (await Assert.ThrowsAsync<RuleException>(() => Signup("Acme India", "o@acme.example"))).Kind);
    }

    [Fact]
    public async Task Login_TenantScoped_WrongPasswordUnknownTenantInactiveRejected()
    {
        var (tenant, _) = await Signup("Alpha");
        await Signup("Beta", password: "OtherPass@123");
        async Task<SignInOutcome> Try(string slug, string email, string password) => (await _w.Auth.SignIn(slug, email, password)).Outcome;
        Assert.Equal(SignInOutcome.Success, await Try("alpha", "a@acme.example", "Password@123"));
        Assert.Equal(SignInOutcome.Rejected, await Try("alpha", "a@acme.example", "OtherPass@123")); // other tenant's password
        Assert.Equal(SignInOutcome.Rejected, await Try("nope", "a@acme.example", "Password@123"));
        Assert.Equal(SignInOutcome.Rejected, await Try("alpha", "ghost@acme.example", "Password@123"));
        await _w.Store.UpdateTenant(tenant with { IsActive = false });
        Assert.Equal(SignInOutcome.Rejected, await Try("alpha", "a@acme.example", "Password@123"));
    }

    [Fact]
    public async Task Login_LocksAfterTenWrongTries()
    {
        await Signup("Alpha");
        for (var i = 1; i < AuthService.MaxFailures; i++) Assert.Equal(SignInOutcome.Rejected, (await _w.Auth.SignIn("alpha", "a@acme.example", "wrong")).Outcome);
        Assert.Equal(SignInOutcome.Locked, (await _w.Auth.SignIn("alpha", "a@acme.example", "wrong")).Outcome);
        Assert.Equal(SignInOutcome.Locked, (await _w.Auth.SignIn("alpha", "a@acme.example", "Password@123")).Outcome);
    }

    [Fact]
    public async Task ImportService_DryRunCommitDuplicatesAndBadRows()
    {
        var csv = string.Join("\n",
            "employee_code,full_name,email,department,designation,joining_date,phone,location,manager_code,employment_type,grade",
            "E1,Asha,asha@x.example,Eng,Dev,2026-01-05,,Coimbatore,,FullTime,L3",
            "E1,Dup,dup@x.example,Eng,Dev,2026-01-05,,Coimbatore,,FullTime,L3",
            "E2,Bad,not-an-email,Eng,Dev,2026-01-05,,Coimbatore,,FullTime,L3",
            "E3,Self,self@x.example,Eng,Dev,05-01-2026,,Coimbatore,E3,FullTime,L3");
        var importer = new EmployeeImportService(_w.Store);
        var dry = await importer.Import(_w.Id, csv, dryRun: true);
        Assert.Equal((1, 0), (dry.ValidRows, dry.CreatedRows));
        Assert.Empty(await _w.Store.ListEmployees(_w.Id));
        var commit = await importer.Import(_w.Id, csv, dryRun: false);
        Assert.Equal(1, commit.CreatedRows);
        Assert.Single(await _w.Store.ListEmployees(_w.Id));
        Assert.Contains(commit.Rows, r => r.Errors.Count > 0);
    }
}
