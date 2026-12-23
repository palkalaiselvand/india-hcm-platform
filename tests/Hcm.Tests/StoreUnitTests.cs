using System.Text.Json;
using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Tests;

/// <summary>
/// Every store method: round trip, and nothing visible to another workspace. The same tests run on the
/// in-memory store and, when HCM_TEST_POSTGRES is set, on Postgres as the restricted role.
/// </summary>
[Trait("Category", "Unit")]
public class StoreUnitTests
{
    // Postgres keeps microseconds, so test times have no finer part.
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static async Task<(IHcmStore Store, Guid Mine, Guid Other)> Open(string kind)
    {
        var store = Stores.Open(kind);
        async Task<Guid> Add()
        {
            var id = Guid.NewGuid();
            await store.AddTenant(new Tenant(id, $"T {id:N}", $"t-{id:N}", "Trial", Now));
            return id;
        }
        return (store, await Add(), await Add());
    }
    // Records hold lists, which compare by reference, so compare what they serialise to.
    /// <summary>Compares values: 100 equals 100.00, and the order of keys in stored JSON does not matter.</summary>
    private static void Same<T>(T expected, T? actual)
    {
        var (a, b) = (JsonSerializer.SerializeToElement(expected), JsonSerializer.SerializeToElement(actual));
        if (!JsonElement.DeepEquals(a, b)) Assert.Equal(a.ToString(), b.ToString());
    }
    private static AuditEntry Audit(Guid t, string action = "test.done", string title = "") => new(Guid.NewGuid(), t, Guid.NewGuid(), action, "Thing", "1", Now, title, "detail", "Someone");

    [Theory, Stores]
    public async Task TenantSettingsAndUsers(string kind)
    {
        var (s, t, other) = await Open(kind);
        await s.Ping();
        var tenant = (await s.FindTenant(t))!;
        Same(tenant, await s.FindTenantBySlug(tenant.Slug));
        Assert.Null(await s.FindTenantBySlug("nope"));
        await s.UpdateTenant(tenant with { Plan = "Growth" });
        Assert.Equal("Growth", (await s.FindTenant(t))!.Plan);
        Assert.Contains(await s.ListActiveTenants(), x => x.Id == t);
        await Assert.ThrowsAsync<DuplicateException>(() => s.AddTenant(tenant with { Id = Guid.NewGuid() }));

        Assert.True((await s.GetSettings(t)).SecondApproverForPayroll);
        await s.SaveSettings(new TenantSettings(t) { SecondApproverForPayroll = false, Payday = 7 });
        await s.SaveSettings((await s.GetSettings(t)) with { Pan = "ABCDE1234F" });
        Assert.Equal((false, 7, "ABCDE1234F"), ((await s.GetSettings(t)).SecondApproverForPayroll, (await s.GetSettings(t)).Payday, (await s.GetSettings(t)).Pan));
        Assert.True((await s.GetSettings(other)).SecondApproverForPayroll);

        var user = new User(Guid.NewGuid(), t, "Admin", "a@acme.example", "hash", [Roles.TenantAdmin], Now, "E1", "secret", true)
            { PendingTotpSecret = "p", LastTotpStep = 5, BackupCodeHashes = ["x", "y"], Status = UserStatus.Invited, LastSeenAt = Now, FailedSignIns = 2, LockedUntil = Now };
        await s.AddUser(user);
        Same(user, await s.FindUser(t, "a@acme.example"));
        Same(user, await s.FindUserById(t, user.Id));
        Assert.Null(await s.FindUser(other, "a@acme.example"));
        Assert.Null(await s.FindUserById(other, user.Id));
        Assert.Empty(await s.ListUsers(other));
        await s.UpdateUser(user with { Status = UserStatus.Active, BackupCodeHashes = [] });
        Assert.Equal(UserStatus.Active, Assert.Single(await s.ListUsers(t)).Status);
        await Assert.ThrowsAsync<DuplicateException>(() => s.AddUser(user with { Id = Guid.NewGuid() }));
    }

    [Theory, Stores]
    public async Task SessionsAndLinks_FoundByHashBeforeTheTenantIsKnown(string kind)
    {
        var (s, t, other) = await Open(kind);
        var user = new User(Guid.NewGuid(), t, "A", "a@x.example", "h", [Roles.Employee], Now);
        await s.AddUser(user);
        string hash = SecureToken.Hash(SecureToken.New()), next = SecureToken.Hash(SecureToken.New()), link = SecureToken.Hash(SecureToken.New());
        var session = new RefreshToken(Guid.NewGuid(), t, user.Id, hash, Now.AddDays(14)) { Device = "Chrome", SignedInAt = Now, LastUsedAt = Now };
        await s.SaveRefreshToken(session);
        Same(session, await s.FindRefreshToken(hash));
        await s.SaveRefreshToken(session with { TokenHash = next });
        Assert.Null(await s.FindRefreshToken(hash));
        Assert.Single(await s.ListRefreshTokens(t, user.Id));
        Assert.Empty(await s.ListRefreshTokens(other, user.Id));
        await s.SaveRefreshToken(session with { TokenHash = next, Revoked = true });
        Assert.Null(await s.FindRefreshToken(next));

        var token = new AccountToken(Guid.NewGuid(), t, user.Id, AccountTokenPurpose.Invite, link, Now.AddDays(7));
        await s.SaveAccountToken(token);
        Same(token, await s.FindAccountToken(link));
        await s.SaveAccountToken(token with { UsedAt = Now });
        Assert.Equal(Now, (await s.FindAccountToken(link))!.UsedAt);
        Assert.Null(await s.FindAccountToken("nope"));
    }

    [Theory, Stores]
    public async Task People(string kind)
    {
        var (s, t, other) = await Open(kind);
        var emp = new Employee(Guid.NewGuid(), t, "E1", "Asha Raman", "a@x.example", "Eng", "Dev", new(2026, 1, 5), "99", "Pune", "E0", "FullTime", "Exited", "L3") { ExitDate = new(2026, 12, 11) };
        await s.AddEmployee(emp);
        Same(emp, await s.FindEmployeeByCode(t, "e1"));
        Same(emp, await s.FindEmployee(t, emp.Id));
        Assert.Null(await s.FindEmployee(other, emp.Id));
        Assert.Null(await s.FindEmployeeByCode(other, "E1"));
        Assert.True(await s.EmployeeEmailExists(t, "A@X.EXAMPLE"));
        Assert.False(await s.EmployeeEmailExists(other, "a@x.example"));
        Assert.True(await s.EmployeeCodeExists(t, "e1"));
        Assert.False(await s.EmployeeCodeExists(other, "E1"));
        await Assert.ThrowsAsync<DuplicateException>(() => s.AddEmployee(emp with { Id = Guid.NewGuid(), Email = "b@x.example" }));
        await Assert.ThrowsAsync<DuplicateException>(() => s.AddEmployee(emp with { Id = Guid.NewGuid(), EmployeeCode = "E9" }));

        Employee New(string code, string name) => emp with { Id = Guid.NewGuid(), EmployeeCode = code, FullName = name, Email = $"{code}@x.example", Status = "Active", ExitDate = null, Department = "Ops" };
        await s.AddEmployees(t, [New("E2", "Bina 100%"), New("E3", "Chitra_x")]);
        // One bad row means none of them are saved.
        await Assert.ThrowsAsync<DuplicateException>(() => s.AddEmployees(t, [New("E4", "D"), New("E2", "Again")]));
        Assert.Equal(3, (await s.ListEmployees(t)).Count);
        Assert.Equal(2, await s.CountEmployees(t)); // people who left don't count
        var page = await s.QueryEmployees(t, new(Department: "ops"), 1, 1);
        Assert.Equal((1, 2), (page.Items.Count, page.Total));
        Assert.Equal("E2", Assert.Single((await s.QueryEmployees(t, new("100%"), 1, 10)).Items).EmployeeCode); // % and _ are ordinary letters
        Assert.Equal("E3", Assert.Single((await s.QueryEmployees(t, new("a_x"), 1, 10)).Items).EmployeeCode);
        Assert.Equal(1, (await s.QueryEmployees(t, new(Status: "exited"), 1, 10)).Total);
        Assert.Equal(0, (await s.QueryEmployees(other, new(), 1, 10)).Total);
        await s.UpdateEmployee(emp with { FullName = "Asha R", ExitDate = null });
        Assert.Equal(("Asha R", null), ((await s.FindEmployee(t, emp.Id))!.FullName, (await s.FindEmployee(t, emp.Id))!.ExitDate));

        var d = await s.EnsureDepartment(t, "Engineering");
        Same(d, await s.EnsureDepartment(t, "engineering"));
        Assert.Single(await s.ListDepartments(t));
        Assert.Empty(await s.ListDepartments(other));
        var l = await s.EnsureLocation(t, "Coimbatore Office", "Coimbatore", "Tamil Nadu");
        Same(l, await s.EnsureLocation(t, "coimbatore office"));
        Assert.Single(await s.ListLocations(t));
        Assert.Empty(await s.ListLocations(other));

        var pay = new PayDetails(Guid.NewGuid(), t, "E1") { BankName = "HDFC", Ifsc = "HDFC0001234", AccountCipher = "c", AccountLast4 = "1234", AccountFingerprint = "f", PanCipher = "p", PanLast4 = "234F", UanCipher = "u", UanLast4 = "5678", EsiCipher = "e", EsiLast4 = "9999", UpdatedAt = Now };
        await s.SavePayDetails(pay);
        await s.SavePayDetails(pay with { BankName = "ICICI" });
        Same(pay with { BankName = "ICICI" }, await s.FindPayDetails(t, "e1"));
        Assert.Single(await s.ListPayDetails(t));
        Assert.Null(await s.FindPayDetails(other, "E1"));

        var ob = new OnboardingCase(Guid.NewGuid(), t, "New", "n@x.example", "Eng", "Dev", new(2027, 1, 4), "Invited", Onboarding.DefaultChecklist, []);
        await s.SaveOnboarding(ob);
        await s.SaveOnboarding(ob = ob with { Completed = ["PAN verified"], Status = "DocsPending" });
        Same(ob, await s.FindOnboarding(t, ob.Id));
        Assert.Null(await s.FindOnboarding(other, ob.Id));
        Assert.Single(await s.ListOnboarding(t));

        var doc = new EmployeeDocument(Guid.NewGuid(), t, "E1", "PAN", "XXXXXX234F", "pan.pdf", "PendingVerification") { NumberCipher = "x", ExpiresOn = new(2030, 1, 1) };
        await s.SaveDocument(doc);
        await s.SaveDocument(doc = doc with { Status = "Verified" });
        Same(doc, await s.FindDocument(t, doc.Id));
        Assert.Null(await s.FindDocument(other, doc.Id));
        Assert.Single(await s.ListDocuments(t));
        Assert.Single(await s.ListDocuments(t, "e1"));
        Assert.Empty(await s.ListDocuments(t, "E2"));
    }

    [Theory, Stores]
    public async Task Time(string kind)
    {
        var (s, t, other) = await Open(kind);
        var leave = new LeaveRequest(Guid.NewGuid(), t, "E1", "Casual", new(2027, 1, 25), new(2027, 1, 27), 2, "Trip", "Pending") { RequestedAt = Now };
        await s.SaveLeave(leave);
        await s.SaveLeave(leave = leave with { Status = "Approved", DecidedBy = Guid.NewGuid(), DecidedByName = "M", DecidedAt = Now, DecisionNote = "ok" });
        Same(leave, await s.FindLeave(t, leave.Id));
        Assert.Null(await s.FindLeave(other, leave.Id));
        Assert.Single(await s.ListLeave(t));
        Assert.Single(await s.ListLeave(t, "e1"));
        Assert.Empty(await s.ListLeave(t, "E2"));

        var day = new DateOnly(2026, 12, 22);
        var att = new AttendanceRecord(Guid.NewGuid(), t, "E1", day, Now, null, "Present", "Web");
        await s.SaveAttendance(att);
        await s.SaveAttendance(att = att with { CheckOut = Now });
        Same(att, await s.FindAttendance(t, "e1", day));
        Assert.Null(await s.FindAttendance(t, "E1", day.AddDays(-1)));
        Assert.Null(await s.FindAttendance(other, "E1", day));
        Assert.Single(await s.ListAttendance(t, day, day));
        Assert.Single(await s.ListAttendance(t, day.AddDays(-5), day.AddDays(5), "e1"));
        Assert.Empty(await s.ListAttendance(t, day.AddDays(1), day.AddDays(5)));

        var fix = new AttendanceRegularization(Guid.NewGuid(), t, "E1", day, "Forgot", "Pending") { CheckIn = new(9, 15), RequestedAt = Now };
        await s.SaveRegularization(fix);
        await s.SaveRegularization(fix = fix with { Status = "Approved", CheckOut = new(18, 0), DecidedByName = "M", DecisionNote = "n" });
        Same(fix, await s.FindRegularization(t, fix.Id));
        Assert.Null(await s.FindRegularization(other, fix.Id));
        Assert.Single(await s.ListRegularizations(t, "E1"));

        await s.SaveHoliday(new Holiday(Guid.NewGuid(), t, new(2027, 1, 26), "Republic Day"));
        Assert.Single(await s.ListHolidays(t, 2027));
        Assert.Empty(await s.ListHolidays(t, 2028));
        Assert.Single(await s.ListHolidays(t));
        Assert.Empty(await s.ListHolidays(other));
        await s.SaveShift(new Shift(Guid.NewGuid(), t, "General", new(9, 0), new(18, 0)));
        Assert.Single(await s.ListShifts(t));
        Assert.Empty(await s.ListShifts(other));
    }

    [Theory, Stores]
    public async Task TaxRulesSalariesChangesAndFilings(string kind)
    {
        var (s, t, other) = await Open(kind);
        Assert.Equal(TaxRuleSet.IndiaVersions.Count, (await s.ListTaxRules(t)).Count);
        var mine = TaxRuleSet.IndiaDefault() with { Version = 5, EffectiveFrom = new(2027, 4, 1), Summary = "Mine" };
        foreach (var v in TaxRuleSet.IndiaVersions) await s.SaveTaxRules(t, v);
        await s.SaveTaxRules(t, mine);
        Same(mine, (await s.ListTaxRules(t))[^1]);
        Assert.Equal((4, 5), ((await s.GetTaxRules(t, new(2027, 3, 31))).Version, (await s.GetTaxRules(t, new(2027, 4, 1))).Version));
        Assert.Equal(TaxRuleSet.IndiaVersions.Count, (await s.ListTaxRules(other)).Count);

        var first = new SalaryAssignment(Guid.NewGuid(), t, "E1", 50000, 20000, 10000, "Karnataka", "New", 0) { EffectiveFrom = new(2026, 1, 1), CreatedAt = Now };
        await s.AddSalary(first);
        await s.AddSalary(first with { Id = Guid.NewGuid(), MonthlyBasic = 60000, EffectiveFrom = new(2026, 12, 1), Reason = "Promotion" });
        var history = await s.ListSalaries(t, "e1");
        Assert.Equal([50000m, 60000m], history.Select(x => x.MonthlyBasic)); // a change never replaces the old line
        Same(first, history[0]);
        Assert.Empty(await s.ListSalaries(other));

        var change = new ChangeRequest(Guid.NewGuid(), t, ChangeKind.Salary, "E1", "Title", "Detail", """{"a":1}""", Guid.NewGuid(), "Asker", Now, "Pending");
        await s.AddChangeRequest(change);
        Assert.Single(await s.ListChangeRequests(t, "Pending"));
        Assert.Null(await s.FindChangeRequest(other, change.Id));
        var decided = change with { Status = "Approved", DecidedBy = Guid.NewGuid(), DecidedByName = "B", DecidedAt = Now, Note = "n" };
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => s.DecideChangeRequest(decided)));
        Assert.Single(results, r => r); // only one decision wins
        Assert.Equal("Approved", (await s.FindChangeRequest(t, change.Id))!.Status);
        Assert.Empty(await s.ListChangeRequests(t, "Pending"));

        var filing = new ComplianceFiling(Guid.NewGuid(), t, "TDS", "2026-11", 1000, "CH1", new(2026, 12, 5), "P");
        await s.SaveFiling(filing);
        await s.SaveFiling(filing with { Id = Guid.NewGuid(), Reference = "CH2" });
        Assert.Equal("CH2", Assert.Single(await s.ListFilings(t)).Reference);
        Assert.Empty(await s.ListFilings(other));
    }

    [Theory, Stores]
    public async Task PayrollRuns_OneForEachMonth_AndOnlyMoveOnce(string kind)
    {
        var (s, t, other) = await Open(kind);
        PayrollRun Run(string month) => new(Guid.NewGuid(), t, month, "Preview", 1, 80000, 76800, 4, Now) { PreparedBy = Guid.NewGuid(), PreparedByName = "P", Decisions = new Dictionary<string, string> { ["bank:E1"] = "hold" } };
        Payslip Slip(PayrollRun r, params Guid[] claims) => new(Guid.NewGuid(), t, r.Id, "E1", r.Month, 80000, 3000, 0, 200, 0, 76800, 4) { Detail = new() { EmployeeName = "Asha", Basic = 40000, ReimbursedClaims = claims, JoinedOn = new(2024, 1, 1) } };

        // Many people press the button at once: one run is saved.
        var tries = Enumerable.Range(0, 8).Select(_ => Run("2026-12")).ToList();
        var saved = await Task.WhenAll(tries.Select(r => s.SavePayrollPreview(r, [Slip(r)])));
        Assert.Single(saved, x => x);
        var run = tries[Array.IndexOf(saved, true)];
        Same(run, await s.FindPayrollRunForMonth(t, "2026-12"));
        Assert.Single(await s.ListPayrollRuns(t));

        var claim = new ExpenseClaim(Guid.NewGuid(), t, "E1", "Travel", 4500, new(2026, 12, 1), "", "Approved");
        await s.SaveExpense(claim);
        // Saving the same run again replaces its payslips.
        Assert.True(await s.SavePayrollPreview(run = run with { TotalNet = 1 }, [Slip(run, claim.Id)]));
        var slip = Assert.Single(await s.ListPayslips(t, run.Id));
        Assert.Equal((40000, "Asha", claim.Id), (slip.Detail.Basic, slip.Detail.EmployeeName, Assert.Single(slip.Detail.ReimbursedClaims)));
        Assert.Empty(await s.ListPayslips(other, run.Id));
        Assert.Null(await s.FindPayrollRun(other, run.Id));
        Assert.Empty(await s.ListPayslipsForEmployee(other, "E1"));
        Assert.Empty(await s.ListFinalPayslips(t, "2026-01", "2026-12"));

        async Task<int> Move(string from, string to, IReadOnlyList<Guid>? claims = null)
        {
            var moved = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => s.MovePayrollRun(run with { Status = to }, from,
                new(Audit(t, "payroll.moved"), [Notifier.Message(t, "a@x.example", "S", "B")], claims))));
            return moved.Count(m => m);
        }
        Assert.Equal(1, await Move("Preview", "PendingApproval", [claim.Id]));
        Assert.Equal((1, 1), ((await s.QueryAudit(t, new(), 1, 10)).Total, (await s.ListNotifications(t)).Count)); // the losing tries leave no trace
        Assert.Equal("2026-12", (await s.FindExpense(t, claim.Id))!.PaidMonth);
        Assert.False(await s.SavePayrollPreview(run, [Slip(run)])); // no longer a preview
        Assert.False(await s.DeletePayrollPreview(t, run.Id));
        Assert.Equal(1, await Move("PendingApproval", "Preview", [claim.Id]));
        Assert.Null((await s.FindExpense(t, claim.Id))!.PaidMonth); // sent back, so the claim is free again
        Assert.Equal(1, await Move("Preview", "PendingApproval", [claim.Id]));
        Assert.Equal(1, await Move("PendingApproval", "Approved"));
        Assert.Single(await s.ListFinalPayslips(t, "2026-12", "2026-12"));
        Assert.Equal(1, await Move("Approved", "Paid", [claim.Id]));
        Assert.Equal("Paid", (await s.FindExpense(t, claim.Id))!.Status);
        Assert.Single(await s.ListPayslipsForEmployee(t, "e1"));

        var draft = Run("2027-01");
        Assert.True(await s.SavePayrollPreview(draft, [Slip(draft)]));
        Assert.False(await s.DeletePayrollPreview(other, draft.Id));
        Assert.True(await s.DeletePayrollPreview(t, draft.Id));
        Assert.Empty(await s.ListPayslips(t, draft.Id));
        Assert.Null(await s.FindPayrollRunForMonth(t, "2027-01"));
    }

    [Theory, Stores]
    public async Task ExpensesAndTalent(string kind)
    {
        var (s, t, other) = await Open(kind);
        var expense = new ExpenseClaim(Guid.NewGuid(), t, "E1", "Travel", 4500.50m, new(2026, 12, 20), "Taxi", "Pending") { RequestedAt = Now };
        await s.SaveExpense(expense);
        await s.SaveExpense(expense = expense with { Status = "Rejected", DecidedBy = Guid.NewGuid(), DecidedByName = "M", DecidedAt = Now, DecisionNote = "no" });
        Same(expense, await s.FindExpense(t, expense.Id));
        Assert.Null(await s.FindExpense(other, expense.Id));
        Assert.Single(await s.ListExpenses(t, "e1"));
        Assert.Empty(await s.ListExpenses(other));

        var goal = new Goal(Guid.NewGuid(), t, "E1", "G", "", 50, 0, "Active", new(2027, 3, 31));
        await s.SaveGoal(goal);
        await s.SaveGoal(goal = goal with { Progress = 100, Status = "Completed" });
        Same(goal, await s.FindGoal(t, goal.Id));
        Assert.Null(await s.FindGoal(other, goal.Id));
        Assert.Single(await s.ListGoals(t, "e1"));
        Assert.Empty(await s.ListGoals(t, "E2"));
        await s.SaveReview(new(Guid.NewGuid(), t, "E1", "FY26", 4, 5, "", "Submitted"));
        Assert.Single(await s.ListReviews(t, "E1"));
        Assert.Empty(await s.ListReviews(other));

        var job = new JobOpening(Guid.NewGuid(), t, "Dev", "Eng", "Coimbatore", 1, "Open");
        await s.SaveJob(job);
        await s.SaveJob(job = job with { Status = "Closed" });
        Same(job, await s.FindJob(t, job.Id));
        Assert.Null(await s.FindJob(other, job.Id));
        Assert.Single(await s.ListJobs(t));
        var candidate = new Candidate(Guid.NewGuid(), t, job.Id, "Divya", "d@x.example", "Applied", 1800000);
        await s.SaveCandidate(candidate);
        await s.SaveCandidate(candidate = candidate with { Stage = "Interview" });
        Same(candidate, await s.FindCandidate(t, candidate.Id));
        Assert.Null(await s.FindCandidate(other, candidate.Id));
        Assert.Single(await s.ListCandidates(t));
        Assert.Single(await s.ListCandidates(t, job.Id));
        Assert.Empty(await s.ListCandidates(t, Guid.NewGuid()));

        var asset = new Asset(Guid.NewGuid(), t, "LT-1", "Laptop", "Laptop", null, "Available");
        await s.SaveAsset(asset);
        await s.SaveAsset(asset = asset with { AssignedTo = "E1", Status = "Assigned" });
        Same(asset, await s.FindAsset(t, asset.Id));
        Assert.Null(await s.FindAsset(other, asset.Id));
        await Assert.ThrowsAsync<DuplicateException>(() => s.SaveAsset(asset with { Id = Guid.NewGuid() }));
        Assert.Single(await s.ListAssets(t));
    }

    [Theory, Stores]
    public async Task Platform(string kind)
    {
        var (s, t, other) = await Open(kind);
        await s.SaveInstall(new(Guid.NewGuid(), t, "tally", "Requested", Now));
        Assert.Single(await s.ListInstalls(t));
        Assert.Empty(await s.ListInstalls(other));

        var key = new ApiKeyRecord(Guid.NewGuid(), t, "k", SecureToken.Hash(SecureToken.New()), "hcm_abc", ["employee.read"], Now);
        await s.SaveApiKey(key);
        Same(key, await s.FindApiKeyByHash(key.KeyHash));
        await s.SaveApiKey(key with { LastUsedAt = Now });
        Assert.Equal(Now, Assert.Single(await s.ListApiKeys(t)).LastUsedAt);
        await s.SaveApiKey(key with { Revoked = true });
        Assert.Null(await s.FindApiKeyByHash(key.KeyHash));
        Assert.Null(await s.FindApiKeyByHash("nope"));
        Assert.Empty(await s.ListApiKeys(other));

        var hook = new WebhookSubscription(Guid.NewGuid(), t, "https://x.example/h", ["payroll.approved"], "secret");
        await s.SaveWebhook(hook);
        Same(hook, Assert.Single(await s.ListWebhooks(t)));
        await s.SaveWebhook(hook with { Active = false });
        Assert.DoesNotContain(await s.ListWebhooks(t), w => w.Active);
        Assert.Empty(await s.ListWebhooks(other));

        var note = new Notification(Guid.NewGuid(), t, "a@x.example", "Hi", "Body", "email", "Queued", Now);
        await s.AddNotification(note);
        Same(note, Assert.Single(await s.ListNotifications(t, "a@x.example", "Queued")));
        Assert.Empty(await s.ListNotifications(t, "b@x.example"));
        Assert.Empty(await s.ListNotifications(other));
        await s.MarkNotificationSent(other, note.Id, "Failed");
        await s.MarkNotificationSent(t, note.Id, "Sent");
        await s.MarkNotificationsRead(t, "a@x.example");
        Assert.Equal(("Sent", true), ((await s.ListNotifications(t))[0].Status, (await s.ListNotifications(t))[0].ReadAt is not null));

        Assert.Null(await s.GetSubscription(t));
        var sub = new Subscription(Guid.NewGuid(), t, "growth", 10, "Active", new(2027, 1, 22));
        await s.SaveSubscription(sub);
        await s.SaveSubscription(sub = sub with { PlanId = "starter" });
        Same(sub, await s.GetSubscription(t));
        var invoice = new Invoice(Guid.NewGuid(), t, $"INV-{Guid.NewGuid():N}", "growth", 10, 990, 178.2m, 1168.2m, "Issued", new(2026, 12, 22));
        await s.SaveInvoice(invoice);
        await s.SaveInvoice(invoice = invoice with { Status = "Paid", PaymentOrderId = "o", PaymentId = "p", PaidAt = Now });
        var found = (await s.FindInvoice(t, invoice.Id))!;
        Assert.Equal((invoice.Total, "Paid", "o", "p", Now), (found.Total, found.Status, found.PaymentOrderId, found.PaymentId, found.PaidAt!.Value));
        Assert.Null(await s.FindInvoice(other, invoice.Id));
        Assert.Single(await s.ListInvoices(t));

        await s.AddAudit(Audit(t, "payroll.approved", "December payroll approved"));
        await s.AddAudit(Audit(t, "leave.approved", "Leave approved for Asha"));
        Assert.Equal(2, (await s.QueryAudit(t, new(), 1, 1)).Total);
        Assert.Single((await s.QueryAudit(t, new(), 2, 1)).Items);
        Assert.Equal("payroll.approved", Assert.Single((await s.QueryAudit(t, new(Area: "Payroll"), 1, 10)).Items).Action);
        Assert.Equal("leave.approved", Assert.Single((await s.QueryAudit(t, new("asha"), 1, 10)).Items).Action);
        Assert.Equal(0, (await s.QueryAudit(t, new(Since: Now.AddHours(1)), 1, 10)).Total);
        Assert.Equal(0, (await s.QueryAudit(other, new(), 1, 10)).Total);
    }
}
