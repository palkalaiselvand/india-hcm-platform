using Hcm.Application;
using Hcm.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Hcm.Infrastructure;

/// <summary>
/// Two demo workspaces, so tenant isolation and the whole payroll flow can be tried at once. Development only:
/// everyone signs in with the same published password. Names and numbers are made up.
/// </summary>
public static class DemoSeed
{
    public const string DemoPassword = "Demo@12345";

    private sealed record Person(string Code, string Name, string Title, string Department, string? Manager, DateOnly Joined, decimal Pay,
        string Location = "Bengaluru", string Status = "Active", DateOnly? Exit = null, string Bank = "own");

    public static async Task Run(IServiceProvider services)
    {
        var store = services.GetRequiredService<IHcmStore>();
        var hasher = services.GetRequiredService<IPasswordHasher>();
        await TechNova(services, store, hasher);
        await Shree(services, store, hasher);
    }

    private static async Task<Tenant?> Create(IHcmStore store, string company, string domain, string location, string state, Person[] people)
    {
        if (await store.FindTenantBySlug(Slug.From(company)) is not null) return null; // already seeded
        var tenant = new Tenant(Guid.NewGuid(), company, Slug.From(company), "Growth", DateTimeOffset.UtcNow);
        await store.AddTenant(tenant);
        foreach (var d in people.Select(p => p.Department).Distinct()) await store.EnsureDepartment(tenant.Id, d);
        foreach (var l in people.Select(p => p.Location).Append(location).Distinct()) await store.EnsureLocation(tenant.Id, l, l, state);
        await store.AddEmployees(tenant.Id, people.Select(p => new Employee(Guid.NewGuid(), tenant.Id, p.Code, p.Name, $"{p.Name.Split(' ')[0].ToLowerInvariant()}@{domain}", p.Department, p.Title, p.Joined,
            Location: p.Location, ManagerEmployeeCode: p.Manager, Status: p.Status) { ExitDate = p.Exit }).ToList());
        var year = IndiaTime.Today().Year;
        foreach (var (date, name) in IndiaHolidays.ForYear(year).Concat(IndiaHolidays.ForYear(year + 1))) await store.SaveHoliday(new Holiday(Guid.NewGuid(), tenant.Id, date, name));
        await store.SaveShift(new Shift(Guid.NewGuid(), tenant.Id, "General", new TimeOnly(9, 0), new TimeOnly(18, 0)));
        return tenant;
    }

    private static Task AddUser(IHcmStore store, Guid tenantId, string hash, string name, string email, string role, string? code) =>
        store.AddUser(new User(Guid.NewGuid(), tenantId, name, email, hash, [role], DateTimeOffset.UtcNow, code));

    private static async Task Pay(IServiceProvider services, IHcmStore store, Guid tenantId, Person[] people, string state)
    {
        var secrets = services.GetRequiredService<ISecretBox>();
        for (var i = 0; i < people.Length; i++)
        {
            var p = people[i];
            var (basic, hra, allowances) = SalaryRules.Split(p.Pay);
            await store.AddSalary(new SalaryAssignment(Guid.NewGuid(), tenantId, p.Code, basic, hra, allowances, state, "New", 0) { EffectiveFrom = p.Joined, ApprovedByName = "Demo data", CreatedAt = DateTimeOffset.UtcNow });
            if (p.Bank == "none") continue;
            var (account, pan, uan) = (p.Bank == "shared" ? "50100000004471" : $"501000{i + 1000:D8}", $"ABCPD{i + 1000:D4}F", $"1000{i + 10000000:D8}");
            await store.SavePayDetails(new PayDetails(Guid.NewGuid(), tenantId, p.Code)
            {
                BankName = "HDFC Bank", Ifsc = "HDFC0001234", AccountCipher = secrets.Protect(account), AccountLast4 = Masking.Last4(account), AccountFingerprint = secrets.Fingerprint("HDFC0001234" + account),
                PanCipher = secrets.Protect(pan), PanLast4 = Masking.Last4(pan), UanCipher = secrets.Protect(uan), UanLast4 = Masking.Last4(uan), UpdatedAt = DateTimeOffset.UtcNow,
            });
        }
        var debit = "50200000009000";
        await store.SaveSettings(new TenantSettings(tenantId) { DebitAccountCipher = secrets.Protect(debit), DebitAccountLast4 = Masking.Last4(debit), DebitIfsc = "HDFC0001234" });
    }

    private static async Task TechNova(IServiceProvider services, IHcmStore store, IPasswordHasher hasher)
    {
        var today = IndiaTime.Today();
        var month = new DateOnly(today.Year, today.Month, 1);
        Person[] people =
        [
            new("TN-000", "Rohan Kapoor", "Chief executive", "Leadership", null, new(2021, 4, 1), 350000),
            new("TN-001", "Asha Raman", "Senior engineer", "Engineering", "TN-002", new(2023, 6, 5), 140000),
            new("TN-002", "Vikram Reddy", "Engineering manager", "Engineering", "TN-000", new(2024, 4, 1), 200000),
            new("TN-003", "Meera Nair", "HR business partner", "People", "TN-000", new(2022, 8, 16), 120000),
            new("TN-010", "Priya Menon", "Payroll lead", "Finance", "TN-000", new(2022, 1, 10), 130000),
            new("TN-041", "Arjun Rao", "Backend engineer", "Engineering", "TN-002", new(2024, 9, 2), 100000),
            new("TN-065", "Lakshmi Pillai", "Accountant", "Finance", "TN-010", new(2023, 2, 1), 60000, "Mysuru"),
            new("TN-087", "Sneha Iyer", "Product designer", "Design", "TN-002", today.AddYears(-5).AddDays(5), 95000),
            new("TN-118", "Kiran Shetty", "Solutions architect", "Engineering", "TN-002", new(2023, 11, 6), 110000, Status: "Exited", Exit: month.AddDays(11)),
            new("TN-131", "Imran Sheikh", "Support lead", "Support", "TN-003", new(2024, 1, 15), 70000),
            new("TN-152", "Tarun Das", "Support agent", "Support", "TN-131", new(2025, 3, 3), 20000, Bank: "shared"),
            new("TN-153", "Ravi Das", "Support agent", "Support", "TN-131", new(2025, 3, 3), 20000, Bank: "shared"),
            new("TN-190", "Farah Khan", "Marketing manager", "Marketing", "TN-000", new(2024, 6, 17), 90000),
            new("TN-247", "Divya Menon", "QA engineer", "Engineering", "TN-002", month.AddDays(-20), 65000, Status: "Probation", Bank: "none"),
        ];
        if (await Create(store, "TechNova Solutions", "technova.example", "Bengaluru", "Karnataka", people) is not { } tenant) return;
        var id = tenant.Id; var hash = hasher.Hash(DemoPassword);
        await AddUser(store, id, hash, "Rohan Kapoor", "admin@technova.example", Roles.TenantAdmin, "TN-000");
        await AddUser(store, id, hash, "Priya Menon", "priya@technova.example", Roles.PayrollAdmin, "TN-010");
        await AddUser(store, id, hash, "Meera Nair", "meera@technova.example", Roles.HrAdmin, "TN-003");
        await AddUser(store, id, hash, "Vikram Reddy", "vikram@technova.example", Roles.Manager, "TN-002");
        await AddUser(store, id, hash, "Suresh Kumar", "suresh@auditor.example", Roles.Auditor, null);
        await AddUser(store, id, hash, "Asha Raman", "asha@technova.example", Roles.Employee, "TN-001");
        await Pay(services, store, id, people, "Karnataka");

        // Two finished months, made by the same code that runs real payroll.
        var flow = services.GetRequiredService<PayrollFlow>();
        var preparer = Actor.For((await store.FindUser(id, "priya@technova.example"))!);
        var approver = Actor.For((await store.FindUser(id, "admin@technova.example"))!);
        foreach (var past in new[] { month.AddMonths(-2), month.AddMonths(-1) })
        {
            var run = await flow.Prepare(preparer, PayMonth.Of(past));
            foreach (var issue in await services.GetRequiredService<PayrollService>().Issues(run, await store.ListPayslips(id, run.Id)))
                run = await flow.Decide(preparer, run.Id, issue.Key, issue.Options[0].Action);
            await flow.Submit(preparer, run.Id);
            await flow.Approve(approver, run.Id);
            await flow.MarkPaid(preparer, run.Id);
            await flow.Share(preparer, run.Id);
        }
        // Everything already due is filed, except the newest PF return: one person's UAN is still missing.
        var returnToFix = PayMonth.Of(month.AddMonths(-1));
        foreach (var due in (await services.GetRequiredService<ComplianceService>().Filings(id, today)).Where(f => f.Status == "Overdue" && !(f.Kind == "PF" && f.Period == returnToFix)))
            await store.SaveFiling(new ComplianceFiling(Guid.NewGuid(), id, due.Kind, due.Period, due.Amount, "Demo entry", due.Due, preparer.FullName));

        var time = services.GetRequiredService<TimeService>();
        var firstMonday = Enumerable.Range(3, 7).Select(today.AddDays).First(d => d.DayOfWeek == DayOfWeek.Monday);
        await Try(() => time.RequestLeave(id, "TN-001", "Casual", firstMonday, firstMonday.AddDays(1), "Family function in Chennai."));
        await Try(() => time.RequestLeave(id, "TN-190", "Earned", firstMonday.AddDays(14), firstMonday.AddDays(18), "Trip to Kochi."));
        var hr = Actor.For((await store.FindUser(id, "meera@technova.example"))!);
        await Try(async () =>
        {
            var from = Enumerable.Range(0, 7).Select(month.AddDays).First(d => d.DayOfWeek == DayOfWeek.Tuesday);
            var unpaid = await time.RequestLeave(id, "TN-041", LeavePolicy.Unpaid, from, from.AddDays(1), "Personal work.");
            await time.DecideLeave(hr, unpaid.Id, RequestStatus.Approved, null);
        });
        var expenses = services.GetRequiredService<ExpenseService>();
        await Try(() => expenses.Submit(id, "TN-087", "Travel", 4500, today.AddDays(-3), "Client visit, Pune"));
        await Try(async () =>
        {
            var claim = await expenses.Submit(id, "TN-065", "Training", 9900, today.AddDays(-12), "CA exam fee");
            await expenses.Decide(hr, claim.Id, RequestStatus.Approved, null);
        });
        await store.SaveOnboarding(new OnboardingCase(Guid.NewGuid(), id, "Ishita Bose", "ishita@example.com", "Engineering", "Frontend engineer", today.AddDays(12), "DocsPending", Onboarding.DefaultChecklist, ["PAN verified", "Offer letter signed"]));
        await store.SaveOnboarding(new OnboardingCase(Guid.NewGuid(), id, "Dev Malhotra", "dev@example.com", "Engineering", "Data engineer", today.AddDays(12), "Invited", Onboarding.DefaultChecklist, []));
        await store.SaveGoal(new Goal(Guid.NewGuid(), id, "TN-001", "Halve payslip page load time", "From 4 seconds to 2.", 40, 75, "Active", month.AddMonths(3).AddDays(-1)));
        await store.SaveAsset(new Asset(Guid.NewGuid(), id, "LT-0001", "MacBook Pro 14", "Laptop", "TN-001", "Assigned"));
        await store.SaveAsset(new Asset(Guid.NewGuid(), id, "LT-0002", "ThinkPad T14", "Laptop", null, "Available"));
        var job = new JobOpening(Guid.NewGuid(), id, "Backend engineer", "Engineering", "Bengaluru", 2, "Open");
        await store.SaveJob(job);
        await store.SaveCandidate(new Candidate(Guid.NewGuid(), id, job.Id, "Neha Verma", "neha@example.com", "Interview", 1800000));
        await store.SaveCandidate(new Candidate(Guid.NewGuid(), id, job.Id, "Sameer Patil", "sameer@example.com", "Applied", 1500000));
    }

    private static async Task Shree(IServiceProvider services, IHcmStore store, IPasswordHasher hasher)
    {
        Person[] people =
        [
            new("SM-001", "Ramesh Patil", "Plant supervisor", "Production", "SM-002", new(2024, 4, 1), 48000, "Pune"),
            new("SM-002", "Sneha Kulkarni", "Payroll executive", "Finance", null, new(2024, 4, 1), 55000, "Pune"),
        ];
        if (await Create(store, "Shree Manufacturing", "shree.example", "Pune", "Maharashtra", people) is not { } tenant) return;
        var hash = hasher.Hash(DemoPassword);
        await AddUser(store, tenant.Id, hash, "Anil Deshmukh", "admin@shree.example", Roles.TenantAdmin, null);
        await AddUser(store, tenant.Id, hash, "Sneha Kulkarni", "sneha@shree.example", Roles.PayrollAdmin, "SM-002");
        await AddUser(store, tenant.Id, hash, "Ramesh Patil", "ramesh@shree.example", Roles.Employee, "SM-001");
        await Pay(services, store, tenant.Id, people, "Maharashtra");
    }

    /// <summary>Some samples don't fit every date (a holiday, a new year). Skip those instead of failing startup.</summary>
    private static async Task Try(Func<Task> add) { try { await add(); } catch (RuleException) { } }
}
