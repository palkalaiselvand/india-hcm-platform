using Hcm.Application;
using Hcm.Domain;
using Hcm.Infrastructure;

namespace Hcm.Tests;

[Trait("Category", "Unit")]
public class TaxEngineUnitTests
{
    private static readonly TaxRuleSet Rules = TaxRuleSet.IndiaDefault();

    [Theory]
    [InlineData(0, 0)]
    [InlineData(475000, 0)]          // taxable 4,00,000 after std deduction, 0% slab
    [InlineData(1275000, 0)]         // taxable 12,00,000, rebate wipes tax
    [InlineData(2400000, 292500)]    // known FY2025-26 figure
    public void NewRegime_KnownValues(decimal gross, decimal expected) =>
        Assert.Equal(expected, TaxEngine.AnnualIncomeTax(Rules, gross, "New").TotalTax);

    [Fact]
    public void OldRegime_DeductionsApply_NewRegimeIgnoresThem()
    {
        var oldWith = TaxEngine.AnnualIncomeTax(Rules, 1500000, "Old", 300000);
        var oldWithout = TaxEngine.AnnualIncomeTax(Rules, 1500000, "Old", 0);
        var newWith = TaxEngine.AnnualIncomeTax(Rules, 1500000, "New", 300000);
        var newWithout = TaxEngine.AnnualIncomeTax(Rules, 1500000, "New", 0);
        Assert.True(oldWith.TotalTax < oldWithout.TotalTax);
        Assert.Equal(newWith.TotalTax, newWithout.TotalTax);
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
        var custom = Rules with { Version = 2, CessPercent = 0,
            ProfessionalTaxMonthlyByState = new Dictionary<string, decimal> { ["Karnataka"] = 250 } };
        Assert.True(TaxEngine.AnnualIncomeTax(custom, 2400000, "New").TotalTax
                  < TaxEngine.AnnualIncomeTax(Rules, 2400000, "New").TotalTax);
        var salary = new SalaryAssignment(Guid.NewGuid(), Guid.NewGuid(), "E1", 50000, 20000, 10000, "Karnataka", "New", 0);
        Assert.Equal(250, TaxEngine.MonthlyDeductions(custom, salary).Pt);
    }

    [Fact]
    public void MonthlyDeductions_PfCeiling_EsiThreshold_PtByState_UnknownStateZero()
    {
        var high = new SalaryAssignment(Guid.NewGuid(), Guid.NewGuid(), "E1", 100000, 40000, 10000, "Tamil Nadu", "New", 0);
        var d = TaxEngine.MonthlyDeductions(Rules, high);
        Assert.Equal(1800, d.Pf);       // 12% of 15,000 ceiling
        Assert.Equal(0, d.Esi);         // gross above 21,000
        Assert.Equal(208, d.Pt);
        var low = high with { MonthlyBasic = 10000, MonthlyHra = 4000, MonthlyAllowances = 2000, State = "Atlantis" };
        var d2 = TaxEngine.MonthlyDeductions(Rules, low);
        Assert.Equal(1200, d2.Pf);
        Assert.Equal(120, d2.Esi);      // 0.75% of 16,000
        Assert.Equal(0, d2.Pt);
        Assert.Equal(0, d2.Tds);
    }

    [Fact]
    public void PfOnActualBasic_RemovesCeiling()
    {
        var rules = Rules with { PfOnActualBasic = true };
        var salary = new SalaryAssignment(Guid.NewGuid(), Guid.NewGuid(), "E1", 100000, 0, 0, "Delhi", "New", 0);
        Assert.Equal(12000, TaxEngine.MonthlyDeductions(rules, salary).Pf);
    }

    [Theory]
    [InlineData(100.4, 100)]
    [InlineData(100.5, 101)]   // half-up, not banker's
    [InlineData(-100.5, -101)]
    public void Round_HalfUp(decimal input, decimal expected) =>
        Assert.Equal(expected, TaxEngine.Round(input));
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
    public void Masking_NeverRevealsMoreThanLast4(string input, string expected) =>
        Assert.Equal(expected, Masking.Mask(input));

    [Fact]
    public void Roles_PermissionsMatrix()
    {
        Assert.True(Roles.Has([Roles.TenantAdmin], Permissions.PayrollApprove));
        Assert.True(Roles.Has([Roles.HrAdmin], Permissions.LeaveApprove));
        Assert.False(Roles.Has([Roles.HrAdmin], Permissions.PayrollApprove));
        Assert.False(Roles.Has([Roles.Employee], Permissions.EmployeeRead));
        Assert.False(Roles.Has(["NoSuchRole"], Permissions.EmployeeRead));
        Assert.Equal(Roles.PermissionsFor([Roles.Manager]).Count,
                     Roles.PermissionsFor([Roles.Manager, Roles.Manager]).Count); // distinct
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

    [Fact]
    public void SalaryStructure_BreakupSumsToCtc()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new SalaryStructure(2400000).Breakup());
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var annual = doc.RootElement.GetProperty("annual");
        var sum = annual.GetProperty("basic").GetDecimal() + annual.GetProperty("hra").GetDecimal()
                + annual.GetProperty("allowances").GetDecimal() + annual.GetProperty("employerPf").GetDecimal()
                + annual.GetProperty("gratuity").GetDecimal();
        Assert.Equal(2400000, sum);
        Assert.Equal(960000, annual.GetProperty("basic").GetDecimal());
        Assert.Equal(21600, annual.GetProperty("employerPf").GetDecimal()); // capped
    }

    [Fact]
    public void SalaryStructure_UncappedPfAndCustomPercents()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            new SalaryStructure(2400000, BasicPercent: 50, HraPercentOfBasic: 40, PfCapped: false).Breakup());
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var annual = doc.RootElement.GetProperty("annual");
        Assert.Equal(1200000, annual.GetProperty("basic").GetDecimal());
        Assert.Equal(144000, annual.GetProperty("employerPf").GetDecimal());
    }

    [Fact]
    public void PricingPlans_FindCaseInsensitive_UnknownNull()
    {
        Assert.Equal(99, PricingPlans.Find("GROWTH")!.PricePerEmployeeMonthly);
        Assert.Null(PricingPlans.Find("platinum"));
        Assert.Equal(3, PricingPlans.All.Length);
    }

    [Fact]
    public void LeavePolicy_Quotas_And_OnboardingChecklist_And_CandidateStages()
    {
        Assert.Equal(12, LeavePolicy.AnnualQuota["Casual"]);
        Assert.Equal(15, LeavePolicy.AnnualQuota["Earned"]);
        Assert.Equal(8, Onboarding.DefaultChecklist.Length);
        Assert.Contains("Hired", CandidateStages.All);
        Assert.Equal(6, MarketplaceCatalogue.Apps.Length);
    }
}

[Trait("Category", "Unit")]
public class SecurityUnitTests
{
    [Fact]
    public void PasswordHasher_RoundTrip_WrongPasswordAndGarbageHashRejected()
    {
        var hasher = new Pbkdf2PasswordHasher();
        var hash = hasher.Hash("Password@123");
        Assert.True(hasher.Verify("Password@123", hash));
        Assert.False(hasher.Verify("Wrong@12345", hash));
        Assert.False(hasher.Verify("Password@123", "not-a-hash"));
        Assert.NotEqual(hash, hasher.Hash("Password@123")); // salted
    }

    [Fact]
    public void Jwt_IssueValidate_TamperedAndWrongKeyRejected()
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme", "acme", "Trial", DateTimeOffset.UtcNow);
        var user = new User(Guid.NewGuid(), tenant.Id, "Admin", "a@acme.example", "x",
            [Roles.TenantAdmin], DateTimeOffset.UtcNow);
        var tokens = new JwtTokenService("test-signing-key-0123456789abcdef");
        var token = tokens.Issue(user, tenant);
        var validated = tokens.Validate(token);
        Assert.NotNull(validated);
        Assert.Equal(tenant.Id, validated!.TenantId);
        Assert.Contains(Roles.TenantAdmin, validated.Roles);
        Assert.Null(tokens.Validate(token + "tamper"));
        Assert.Null(new JwtTokenService("other-signing-key-0123456789abc").Validate(token));
        Assert.Null(tokens.Validate("not-a-jwt"));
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
}

[Trait("Category", "Unit")]
public class ServiceUnitTests
{
    private static (InMemoryHcmStore Store, TenantOnboardingService Onboarding, AuthService Auth) Setup()
    {
        var store = new InMemoryHcmStore();
        var hasher = new Pbkdf2PasswordHasher();
        return (store, new TenantOnboardingService(store, hasher), new AuthService(store, hasher));
    }

    [Fact]
    public void Signup_CreatesTenantAdminAndAudit_DuplicateSlugThrows()
    {
        var (store, onboarding, _) = Setup();
        var (tenant, admin) = onboarding.Signup("Acme India", "Admin", "Admin@Acme.example", "Password@123");
        Assert.Equal("acme-india", tenant.Slug);
        Assert.Equal("admin@acme.example", admin.Email);
        Assert.Single(store.ListAudit(tenant.Id));
        Assert.Throws<InvalidOperationException>(
            () => onboarding.Signup("Acme India", "Other", "o@acme.example", "Password@123"));
    }

    [Fact]
    public void Login_TenantScoped_WrongPasswordUnknownTenantInactiveRejected()
    {
        var (store, onboarding, auth) = Setup();
        var (tenant, _) = onboarding.Signup("Acme", "Admin", "a@acme.example", "Password@123");
        onboarding.Signup("Beta", "Admin", "a@acme.example", "OtherPass@123");
        Assert.NotNull(auth.Login("acme", "a@acme.example", "Password@123"));
        Assert.Null(auth.Login("acme", "a@acme.example", "OtherPass@123")); // other tenant's password
        Assert.Null(auth.Login("nope", "a@acme.example", "Password@123"));
        Assert.Null(auth.Login("acme", "ghost@acme.example", "Password@123"));
        store.UpdateTenant(tenant with { IsActive = false });
        Assert.Null(auth.Login("acme", "a@acme.example", "Password@123"));
    }

    [Fact]
    public void PayrollService_FreezesPayslipsWithRuleVersion()
    {
        var store = new InMemoryHcmStore();
        var tenantId = Guid.NewGuid();
        store.SaveSalary(new SalaryAssignment(Guid.NewGuid(), tenantId, "E1", 50000, 20000, 10000, "Karnataka", "New", 0));
        store.SaveSalary(new SalaryAssignment(Guid.NewGuid(), tenantId, "E2", 10000, 4000, 2000, "Tamil Nadu", "New", 0));
        var run = new PayrollService(store).RunPreview(tenantId, "2026-12");
        Assert.Equal(2, run.EmployeeCount);
        Assert.Equal(96000, run.TotalGross);
        var slips = store.ListPayslips(tenantId, run.Id);
        Assert.Equal(2, slips.Count);
        Assert.All(slips, s => Assert.Equal(1, s.TaxRuleVersion));
        Assert.Equal(run.TotalNet, slips.Sum(s => s.Net));
        Assert.Empty(store.ListPayslips(Guid.NewGuid(), run.Id)); // tenant isolation
    }

    [Fact]
    public void ImportService_DryRunCommitDuplicatesAndBadRows()
    {
        var store = new InMemoryHcmStore();
        var tenantId = Guid.NewGuid();
        var csv = string.Join("\n",
            "employee_code,full_name,email,department,designation,joining_date,phone,location,manager_code,employment_type,grade",
            "E1,Asha,asha@x.example,Eng,Dev,2026-01-05,,Coimbatore,,FullTime,L3",
            "E1,Dup,dup@x.example,Eng,Dev,2026-01-05,,Coimbatore,,FullTime,L3",
            "E2,Bad,not-an-email,Eng,Dev,2026-01-05,,Coimbatore,,FullTime,L3",
            "E3,Self,self@x.example,Eng,Dev,05-01-2026,,Coimbatore,E3,FullTime,L3");
        var importer = new EmployeeImportService(store);
        var dry = importer.Import(tenantId, csv, dryRun: true);
        Assert.Equal(1, dry.ValidRows);
        Assert.Equal(0, dry.CreatedRows);
        Assert.Empty(store.ListEmployees(tenantId));
        var commit = importer.Import(tenantId, csv, dryRun: false);
        Assert.Equal(1, commit.CreatedRows);
        Assert.Single(store.ListEmployees(tenantId));
        Assert.Contains(commit.Rows, r => r.Errors.Count > 0);
    }

    [Fact]
    public void InMemoryStore_TenantIsolationAcrossEntities()
    {
        var store = new InMemoryHcmStore();
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var emp = new Employee(Guid.NewGuid(), a, "E1", "Asha", "a@x.example", "Eng", "Dev", new DateOnly(2026, 1, 5));
        store.AddEmployee(emp);
        Assert.NotNull(store.FindEmployee(a, emp.Id));
        Assert.Null(store.FindEmployee(b, emp.Id));
        Assert.Empty(store.ListEmployees(b));
        Assert.True(store.EmployeeCodeExists(a, "e1"));
        Assert.False(store.EmployeeCodeExists(b, "E1"));
        var goal = new Goal(Guid.NewGuid(), a, "E1", "G", "", 50, 0, "Active", new DateOnly(2027, 3, 31));
        store.SaveGoal(goal);
        Assert.Null(store.FindGoal(b, goal.Id));
        var asset = new Asset(Guid.NewGuid(), a, "LT-1", "Laptop", "Laptop", null, "Available");
        store.SaveAsset(asset);
        Assert.Null(store.FindAsset(b, asset.Id));
        store.SaveTaxRules(a, TaxRuleSet.IndiaDefault() with { Version = 9 });
        Assert.Equal(9, store.GetTaxRules(a).Version);
        Assert.Equal(1, store.GetTaxRules(b).Version); // default for other tenant
    }
}
