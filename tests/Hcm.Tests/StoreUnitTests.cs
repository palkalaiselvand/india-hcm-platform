using Hcm.Domain;
using Hcm.Infrastructure;

namespace Hcm.Tests;

/// <summary>Every IHcmStore method, round-trip + tenant isolation.</summary>
[Trait("Category", "Unit")]
public class StoreUnitTests
{
    private readonly InMemoryHcmStore _s = new();
    private readonly Guid _t = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    [Fact]
    public void TenantUser_RoundTrip()
    {
        var tenant = new Tenant(_t, "Acme", "acme", "Trial", DateTimeOffset.UtcNow);
        _s.AddTenant(tenant);
        Assert.Equal(tenant, _s.FindTenant(_t));
        Assert.Equal(tenant, _s.FindTenantBySlug("acme"));
        Assert.Null(_s.FindTenant(_other));
        Assert.Null(_s.FindTenantBySlug("nope"));
        _s.UpdateTenant(tenant with { Plan = "Growth" });
        Assert.Equal("Growth", _s.FindTenant(_t)!.Plan);

        var user = new User(Guid.NewGuid(), _t, "Admin", "a@acme.example", "hash",
            [Roles.TenantAdmin], DateTimeOffset.UtcNow);
        _s.AddUser(user);
        Assert.Equal(user, _s.FindUser(_t, "a@acme.example"));
        Assert.Null(_s.FindUser(_other, "a@acme.example"));
        Assert.Equal(user, _s.FindUserById(_t, user.Id));
        Assert.Null(_s.FindUserById(_other, user.Id));
        _s.UpdateUser(user with { MfaEnabled = true });
        Assert.True(_s.FindUser(_t, "a@acme.example")!.MfaEnabled);
    }

    [Fact]
    public void EmployeeDeptLocation_RoundTrip_EnsureIdempotent()
    {
        var emp = new Employee(Guid.NewGuid(), _t, "E1", "Asha", "a@x.example", "Eng", "Dev", new DateOnly(2026, 1, 5));
        _s.AddEmployee(emp);
        Assert.Equal(emp, _s.FindEmployeeByCode(_t, "e1"));
        Assert.True(_s.EmployeeEmailExists(_t, "A@X.EXAMPLE"));
        Assert.False(_s.EmployeeEmailExists(_other, "a@x.example"));
        _s.UpdateEmployee(emp with { FullName = "Asha R" });
        Assert.Equal("Asha R", _s.FindEmployee(_t, emp.Id)!.FullName);
        Assert.Single(_s.ListEmployees(_t));

        var d1 = _s.EnsureDepartment(_t, "Engineering");
        Assert.Equal(d1, _s.EnsureDepartment(_t, "engineering"));
        Assert.Single(_s.ListDepartments(_t));
        Assert.Empty(_s.ListDepartments(_other));

        var l1 = _s.EnsureLocation(_t, "Coimbatore Office", "Coimbatore", "Tamil Nadu");
        Assert.Equal(l1, _s.EnsureLocation(_t, "coimbatore office"));
        Assert.Single(_s.ListLocations(_t));
    }

    [Fact]
    public void OnboardingLeaveAttendance_RoundTrip()
    {
        var ob = new OnboardingCase(Guid.NewGuid(), _t, "New", "n@x.example", "Eng", "Dev",
            new DateOnly(2027, 1, 4), "Invited", Onboarding.DefaultChecklist, []);
        _s.SaveOnboarding(ob);
        Assert.Equal(ob, _s.FindOnboarding(_t, ob.Id));
        Assert.Null(_s.FindOnboarding(_other, ob.Id));
        Assert.Single(_s.ListOnboarding(_t));

        var leave = new LeaveRequest(Guid.NewGuid(), _t, "E1", "Casual",
            new DateOnly(2027, 1, 25), new DateOnly(2027, 1, 27), 2, "Trip", "Pending");
        _s.SaveLeave(leave);
        Assert.Equal(leave, _s.FindLeave(_t, leave.Id));
        Assert.Null(_s.FindLeave(_other, leave.Id));
        Assert.Single(_s.ListLeave(_t));

        var att = new AttendanceRecord(Guid.NewGuid(), _t, "E1", new DateOnly(2026, 12, 22),
            DateTimeOffset.UtcNow, null, "Present", "Web");
        _s.SaveAttendance(att);
        Assert.Equal(att, _s.FindAttendance(_t, "E1", new DateOnly(2026, 12, 22)));
        Assert.Null(_s.FindAttendance(_t, "E1", new DateOnly(2026, 12, 21)));
        Assert.Single(_s.ListAttendance(_t, null));
        Assert.Single(_s.ListAttendance(_t, new DateOnly(2026, 12, 22)));
        Assert.Empty(_s.ListAttendance(_t, new DateOnly(2026, 12, 21)));
    }

    [Fact]
    public void PayrollMarketplace_RoundTrip()
    {
        var salary = new SalaryAssignment(Guid.NewGuid(), _t, "E1", 50000, 20000, 10000, "Karnataka", "New", 0);
        _s.SaveSalary(salary);
        _s.SaveSalary(salary with { Id = Guid.NewGuid(), MonthlyBasic = 60000 }); // upsert by employee
        Assert.Single(_s.ListSalaries(_t));
        Assert.Equal(60000, _s.ListSalaries(_t)[0].MonthlyBasic);

        var run = new PayrollRun(Guid.NewGuid(), _t, "2026-12", "Preview", 1, 80000, 78000, 1, DateTimeOffset.UtcNow);
        _s.SavePayrollRun(run);
        Assert.Equal(run, _s.FindPayrollRun(_t, run.Id));
        Assert.Null(_s.FindPayrollRun(_other, run.Id));
        Assert.Single(_s.ListPayrollRuns(_t));

        var slip = new Payslip(Guid.NewGuid(), _t, run.Id, "E1", "2026-12", 80000, 1800, 0, 200, 0, 78000, 1);
        _s.SavePayslip(slip);
        Assert.Single(_s.ListPayslips(_t, run.Id));
        Assert.Single(_s.ListPayslipsForEmployee(_t, "E1"));
        Assert.Empty(_s.ListPayslipsForEmployee(_other, "E1"));

        var install = new TenantAppInstall(Guid.NewGuid(), _t, "tally", "Installed", DateTimeOffset.UtcNow);
        _s.SaveInstall(install);
        Assert.Single(_s.ListInstalls(_t));
        Assert.Empty(_s.ListInstalls(_other));

        var key = new ApiKeyRecord(Guid.NewGuid(), _t, "k", "HASH", "hcm_abc", ["employee.read"], DateTimeOffset.UtcNow);
        _s.SaveApiKey(key);
        Assert.Equal(key, _s.FindApiKeyByHash("HASH"));
        Assert.Null(_s.FindApiKeyByHash("nope"));
        Assert.Single(_s.ListApiKeys(_t));

        var hook = new WebhookSubscription(Guid.NewGuid(), _t, "https://x.example/h", ["payroll.approved"], "secret");
        _s.SaveWebhook(hook);
        Assert.Single(_s.ListWebhooks(_t));
    }

    [Fact]
    public void NotificationsRefreshHolidaysShifts_RoundTrip()
    {
        var n = new Notification(Guid.NewGuid(), _t, "a@x.example", "Hi", "Body", "email", "Queued", DateTimeOffset.UtcNow);
        _s.AddNotification(n);
        Assert.Single(_s.ListNotifications(_t));
        Assert.Single(_s.ListNotifications(_t, "a@x.example"));
        Assert.Empty(_s.ListNotifications(_t, "b@x.example"));
        _s.MarkNotificationSent(_t, n.Id, "Sent");
        Assert.Equal("Sent", _s.ListNotifications(_t)[0].Status);

        var rt = new RefreshToken(Guid.NewGuid(), _t, Guid.NewGuid(), "THASH", DateTimeOffset.UtcNow.AddDays(14));
        _s.SaveRefreshToken(rt);
        Assert.Equal(rt, _s.FindRefreshToken("THASH"));
        _s.SaveRefreshToken(rt with { Revoked = true });
        Assert.Null(_s.FindRefreshToken("THASH"));

        var holiday = new Holiday(Guid.NewGuid(), _t, new DateOnly(2027, 1, 26), "Republic Day");
        _s.SaveHoliday(holiday);
        Assert.Single(_s.ListHolidays(_t, 2027));
        Assert.Empty(_s.ListHolidays(_t, 2028));
        Assert.Single(_s.ListHolidays(_t));

        var shift = new Shift(Guid.NewGuid(), _t, "General", new TimeOnly(9, 0), new TimeOnly(18, 0));
        _s.SaveShift(shift);
        Assert.Single(_s.ListShifts(_t));

        var reg = new AttendanceRegularization(Guid.NewGuid(), _t, "E1", new DateOnly(2026, 12, 21), "Forgot", "Pending");
        _s.SaveRegularization(reg);
        Assert.Equal(reg, _s.FindRegularization(_t, reg.Id));
        Assert.Null(_s.FindRegularization(_other, reg.Id));
        Assert.Single(_s.ListRegularizations(_t));
    }

    [Fact]
    public void PerformanceDocsExpensesAtsAssetsBillingAudit_RoundTrip()
    {
        var goal = new Goal(Guid.NewGuid(), _t, "E1", "G", "", 50, 0, "Active", new DateOnly(2027, 3, 31));
        _s.SaveGoal(goal);
        Assert.Single(_s.ListGoals(_t));
        Assert.Single(_s.ListGoals(_t, "E1"));
        Assert.Empty(_s.ListGoals(_t, "E2"));

        var review = new PerformanceReview(Guid.NewGuid(), _t, "E1", "FY26", 4, 5, "", "Submitted");
        _s.SaveReview(review);
        Assert.Single(_s.ListReviews(_t));
        Assert.Single(_s.ListReviews(_t, "E1"));

        var doc = new EmployeeDocument(Guid.NewGuid(), _t, "E1", "PAN", "XXXXXX234F", "", "PendingVerification");
        _s.SaveDocument(doc);
        Assert.Single(_s.ListDocuments(_t));
        Assert.Single(_s.ListDocuments(_t, "E1"));

        var expense = new ExpenseClaim(Guid.NewGuid(), _t, "E1", "Travel", 4500, new DateOnly(2026, 12, 20), "", "Pending");
        _s.SaveExpense(expense);
        Assert.Equal(expense, _s.FindExpense(_t, expense.Id));
        Assert.Null(_s.FindExpense(_other, expense.Id));
        Assert.Single(_s.ListExpenses(_t));
        Assert.Single(_s.ListExpenses(_t, "E1"));

        var job = new JobOpening(Guid.NewGuid(), _t, "Dev", "Eng", "Coimbatore", 1, "Open");
        _s.SaveJob(job);
        Assert.Equal(job, _s.FindJob(_t, job.Id));
        Assert.Null(_s.FindJob(_other, job.Id));
        Assert.Single(_s.ListJobs(_t));

        var candidate = new Candidate(Guid.NewGuid(), _t, job.Id, "Divya", "d@x.example", "Applied", 1800000);
        _s.SaveCandidate(candidate);
        Assert.Equal(candidate, _s.FindCandidate(_t, candidate.Id));
        Assert.Null(_s.FindCandidate(_other, candidate.Id));
        Assert.Single(_s.ListCandidates(_t));
        Assert.Single(_s.ListCandidates(_t, job.Id));
        Assert.Empty(_s.ListCandidates(_t, Guid.NewGuid()));

        var asset = new Asset(Guid.NewGuid(), _t, "LT-1", "Laptop", "Laptop", null, "Available");
        _s.SaveAsset(asset);
        Assert.Single(_s.ListAssets(_t));

        Assert.Null(_s.GetSubscription(_t));
        var sub = new Subscription(Guid.NewGuid(), _t, "growth", 10, "Active", new DateOnly(2027, 1, 22));
        _s.SaveSubscription(sub);
        Assert.Equal(sub, _s.GetSubscription(_t));

        var invoice = new Invoice(Guid.NewGuid(), _t, "INV-202612-0001", "growth", 10, 990, 178.2m, 1168.2m, "Issued", new DateOnly(2026, 12, 22));
        _s.SaveInvoice(invoice);
        Assert.Equal(invoice, _s.FindInvoice(_t, invoice.Id));
        Assert.Null(_s.FindInvoice(_other, invoice.Id));
        Assert.Single(_s.ListInvoices(_t));

        var audit = new AuditEntry(Guid.NewGuid(), _t, Guid.NewGuid(), "test", "Thing", "1", DateTimeOffset.UtcNow);
        _s.AddAudit(audit);
        Assert.Single(_s.ListAudit(_t));
        Assert.Empty(_s.ListAudit(_other));
    }
}
