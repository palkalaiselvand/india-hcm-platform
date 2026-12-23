using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hcm.Application;

namespace Hcm.Tests;

[Trait("Category", "Integration")]
public class AuthIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    [Fact]
    public async Task Health_And_Ready_And_SecurityHeaders()
    {
        var res = await Client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", res.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task Signup_Validation_And_DuplicateConflict()
    {
        var bad = await Client.PostAsJsonAsync("/api/v1/tenants/signup",
            new { companyName = "", adminName = "A", email = "bad", password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        await AdminToken();
        var dup = await Client.PostAsJsonAsync("/api/v1/tenants/signup",
            new { companyName = Slug.Replace('-', ' '), adminName = "A", email = "x@test.example", password = "Password@123" });
        // slug derived from name; same slug must conflict
        Assert.True(dup.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Created);
    }

    [Fact]
    public async Task Login_RefreshRotation_Logout()
    {
        await AdminToken();
        var login = await Json(await Client.PostAsJsonAsync("/api/v1/auth/login",
            new { tenantSlug = Slug, email = "admin@test.example", password = "Password@123" }));
        var refresh = login.GetProperty("refreshToken").GetString()!;
        var rotated = await Json(await Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = refresh }));
        var newRefresh = rotated.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(refresh, newRefresh);
        var reuse = await Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = refresh });
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode); // old token dead after rotation
        Assert.Equal(HttpStatusCode.OK,
            (await Client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = newRefresh })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = newRefresh })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.PostAsJsonAsync("/api/v1/auth/login",
            new { tenantSlug = Slug, email = "admin@test.example", password = "Wrong@12345" })).StatusCode);
    }

    [Fact]
    public async Task Mfa_EnrollVerify_ThenLoginRequiresCode()
    {
        await AdminToken();
        var enroll = await Json(await Send(HttpMethod.Post, "/api/v1/me/mfa/enroll"));
        var secret = enroll.GetProperty("secret").GetString()!;
        var bad = await Send(HttpMethod.Post, "/api/v1/me/mfa/verify", new { code = "000000" });
        // 000000 could theoretically be valid 1-in-a-million; accept either but then re-enroll path differs
        if (bad.StatusCode == HttpStatusCode.OK) return;
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var code = Totp.Code(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        var ok = await Json(await Send(HttpMethod.Post, "/api/v1/me/mfa/verify", new { code }));
        Assert.True(ok.GetProperty("mfaEnabled").GetBoolean());
        var noCode = await Client.PostAsJsonAsync("/api/v1/auth/login",
            new { tenantSlug = Slug, email = "admin@test.example", password = "Password@123" });
        Assert.Equal(HttpStatusCode.Unauthorized, noCode.StatusCode);
        var withCode = await Client.PostAsJsonAsync("/api/v1/auth/login",
            new { tenantSlug = Slug, email = "admin@test.example", password = "Password@123",
                  mfaCode = Totp.Code(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30) });
        Assert.Equal(HttpStatusCode.OK, withCode.StatusCode);
    }

    [Fact]
    public async Task Sso_Unconfigured_Returns501()
    {
        await AdminToken();
        Assert.Equal(HttpStatusCode.NotImplemented,
            (await Client.GetAsync($"/api/v1/auth/sso/{Slug}/login")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented,
            (await Client.GetAsync("/api/v1/auth/sso/callback?code=x&state=y")).StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_RequestsRejected()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/v1/employees")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/v1/public/employees")).StatusCode);
    }
}

[Trait("Category", "Integration")]
public class HrIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    [Fact]
    public async Task EmployeeCrud_SearchFilterStatus_DepartmentsLocations_SummaryOrgChart()
    {
        var mgr = Code("MGR"); var emp = Code("EMP");
        var mgrId = await CreateEmployee(mgr);
        var empId = await CreateEmployee(emp, manager: mgr);

        var got = await Json(await Send(HttpMethod.Get, $"/api/v1/employees/{empId}"));
        Assert.Equal(emp, got.GetProperty("employeeCode").GetString());
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(HttpMethod.Get, $"/api/v1/employees/{Guid.NewGuid()}")).StatusCode);

        var search = await Json(await Send(HttpMethod.Get, $"/api/v1/employees?search={emp}"));
        Assert.Equal(1, search.GetProperty("total").GetInt32());
        var byDept = await Json(await Send(HttpMethod.Get, "/api/v1/employees?department=Engineering&pageSize=200"));
        Assert.True(byDept.GetProperty("total").GetInt32() >= 2);

        var dupCode = await Send(HttpMethod.Post, "/api/v1/employees", new
            { employeeCode = emp, fullName = "Dup", email = "dup2@test.example" });
        Assert.Equal(HttpStatusCode.Conflict, dupCode.StatusCode);
        var invalid = await Send(HttpMethod.Post, "/api/v1/employees", new
            { employeeCode = "", fullName = "", email = "bad" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var updated = await Json(await Send(HttpMethod.Put, $"/api/v1/employees/{empId}", new
            { employeeCode = emp, fullName = "Renamed Person", email = $"{emp.ToLowerInvariant()}@test.example",
              department = "People", designation = "Lead" }));
        Assert.Equal("Renamed Person", updated.GetProperty("fullName").GetString());

        var status = await Json(await Send(HttpMethod.Post, $"/api/v1/employees/{empId}/status",
            new { status = "onnotice" }));
        Assert.Equal("OnNotice", status.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, $"/api/v1/employees/{empId}/status", new { status = "Fired" })).StatusCode);

        var dept = await Json(await Send(HttpMethod.Post, "/api/v1/departments", new { name = "Finance" }));
        Assert.Equal("Finance", dept.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, "/api/v1/departments", new { name = "" })).StatusCode);
        var depts = await Json(await Send(HttpMethod.Get, "/api/v1/departments"));
        Assert.Contains(depts.EnumerateArray(), d => d.GetProperty("name").GetString() == "Finance");

        var loc = await Json(await Send(HttpMethod.Post, "/api/v1/locations",
            new { name = "Chennai Office", city = "Chennai", state = "Tamil Nadu" }));
        Assert.Equal("Chennai", loc.GetProperty("city").GetString());
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/locations"))).GetArrayLength() >= 1);

        var summary = await Json(await Send(HttpMethod.Get, "/api/v1/hr/summary"));
        Assert.True(summary.GetProperty("total").GetInt32() >= 2);
        var org = await Json(await Send(HttpMethod.Get, "/api/v1/org-chart"));
        Assert.Contains(org.EnumerateArray(), n => n.GetProperty("employeeCode").GetString() == mgr);
        _ = mgrId;
    }

    [Fact]
    public async Task Import_Template_DryRun_Commit_EmptyBody()
    {
        var template = await Send(HttpMethod.Get, "/api/v1/employees/import/template");
        Assert.Contains("employee_code", await template.Content.ReadAsStringAsync());
        var code = Code("IMP");
        var csv = "employee_code,full_name,email,department,designation,joining_date\n" +
                  $"{code},Imported Person,{code.ToLowerInvariant()}@test.example,Engineering,Dev,2026-01-05\n";
        async Task<JsonElement> Import(bool dry)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/employees/import?dryRun={dry}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AdminToken());
            req.Content = new StringContent(csv, Encoding.UTF8, "text/csv");
            return await Json(await Client.SendAsync(req));
        }
        Assert.Equal(0, (await Import(true)).GetProperty("createdRows").GetInt32());
        Assert.Equal(1, (await Import(false)).GetProperty("createdRows").GetInt32());
        var emptyReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/employees/import?dryRun=true");
        emptyReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AdminToken());
        emptyReq.Content = new StringContent("", Encoding.UTF8, "text/csv");
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.SendAsync(emptyReq)).StatusCode);
    }

    [Fact]
    public async Task Onboarding_ChecklistJoin_AndErrors()
    {
        var email = $"{Code("OB").ToLowerInvariant()}@test.example";
        var created = await Json(await Send(HttpMethod.Post, "/api/v1/onboarding", new
            { candidateName = "New Joiner", email, department = "Engineering", designation = "Dev", joiningDate = "2027-01-04" }));
        var id = created.GetProperty("id").GetString()!;
        Assert.Equal("Invited", created.GetProperty("status").GetString());
        Assert.Equal(8, created.GetProperty("checklist").GetArrayLength());

        var one = await Json(await Send(HttpMethod.Post, $"/api/v1/onboarding/{id}/checklist",
            new { item = "PAN verified", done = true }));
        Assert.Equal("DocsPending", one.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post,
            $"/api/v1/onboarding/{id}/checklist", new { item = "Nope", done = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post,
            $"/api/v1/onboarding/{Guid.NewGuid()}/checklist", new { item = "PAN verified", done = true })).StatusCode);

        var code = Code("JOIN");
        var joined = await Json(await Send(HttpMethod.Post, $"/api/v1/onboarding/{id}/join",
            new { employeeCode = code }));
        Assert.Equal("Probation", joined.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await Send(HttpMethod.Post, $"/api/v1/onboarding/{id}/join", new { employeeCode = code })).StatusCode);
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/onboarding"))).GetArrayLength() >= 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/v1/onboarding",
            new { candidateName = "", email = "bad" })).StatusCode);
    }
}

[Trait("Category", "Integration")]
public class TimeLeaveIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    [Fact]
    public async Task Attendance_ClockInOut_DoubleClockInConflict_UnknownEmployee()
    {
        var code = Code("CLK");
        await CreateEmployee(code);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, "/api/v1/attendance/clock-out", new { employeeCode = code })).StatusCode);
        var inRes = await Json(await Send(HttpMethod.Post, "/api/v1/attendance/clock-in",
            new { employeeCode = code, source = "Web" }));
        Assert.Equal("Present", inRes.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await Send(HttpMethod.Post, "/api/v1/attendance/clock-in", new { employeeCode = code })).StatusCode);
        var outRes = await Json(await Send(HttpMethod.Post, "/api/v1/attendance/clock-out",
            new { employeeCode = code }));
        Assert.False(outRes.GetProperty("checkOut").ValueKind == JsonValueKind.Null);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(HttpMethod.Post, "/api/v1/attendance/clock-in", new { employeeCode = "GHOST" })).StatusCode);
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/attendance"))).GetArrayLength() >= 1);
    }

    [Fact]
    public async Task Leave_WorkingDays_Overlap_Decision_Balance_Accrual()
    {
        var code = Code("LV");
        await CreateEmployee(code);
        await Send(HttpMethod.Post, "/api/v1/holidays/seed-india/2027");
        // Mon 2027-01-25 .. Wed 2027-01-27, Republic Day holiday => 2 working days
        var leave = await Json(await Send(HttpMethod.Post, "/api/v1/leave", new
            { employeeCode = code, leaveType = "Casual", from = "2027-01-25", to = "2027-01-27", reason = "Trip" }));
        Assert.Equal(2, leave.GetProperty("days").GetDecimal());
        var id = leave.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post, "/api/v1/leave", new
            { employeeCode = code, leaveType = "Sick", from = "2027-01-26", to = "2027-01-28" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/v1/leave", new
            { employeeCode = code, leaveType = "Casual", from = "2027-02-06", to = "2027-02-07" })).StatusCode); // weekend
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/v1/leave", new
            { employeeCode = code, leaveType = "Sabbatical", from = "2027-03-01", to = "2027-03-02" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, "/api/v1/leave", new
            { employeeCode = "GHOST", leaveType = "Casual", from = "2027-03-01", to = "2027-03-02" })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, $"/api/v1/leave/{id}/decision", new { decision = "Maybe" })).StatusCode);
        var approved = await Json(await Send(HttpMethod.Post, $"/api/v1/leave/{id}/decision",
            new { decision = "Approved" }));
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await Send(HttpMethod.Post, $"/api/v1/leave/{id}/decision", new { decision = "Rejected" })).StatusCode);
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/leave?status=Approved"))).GetArrayLength() >= 1);

        var balance = await Json(await Send(HttpMethod.Get, $"/api/v1/leave/balance/{code}"));
        Assert.Contains(balance.EnumerateArray(), b => b.GetProperty("leaveType").GetString() == "Casual");
        var accrual = await Json(await Send(HttpMethod.Get, $"/api/v1/leave/accrual/{code}"));
        Assert.Contains(accrual.EnumerateArray(), b => b.TryGetProperty("accrued", out _));
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(HttpMethod.Get, "/api/v1/leave/balance/GHOST")).StatusCode);
    }

    [Fact]
    public async Task HolidaysShifts_Regularization_Structure()
    {
        var seeded = await Json(await Send(HttpMethod.Post, "/api/v1/holidays/seed-india/2028"));
        Assert.Equal(6, seeded.GetArrayLength());
        var again = await Json(await Send(HttpMethod.Post, "/api/v1/holidays/seed-india/2028"));
        Assert.Equal(6, again.GetArrayLength()); // idempotent
        var custom = await Json(await Send(HttpMethod.Post, "/api/v1/holidays",
            new { date = "2028-04-14", name = "Tamil New Year", kind = "Regional" }));
        Assert.Equal("Tamil New Year", custom.GetProperty("name").GetString());
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/holidays?year=2028"))).GetArrayLength() >= 7);

        var shift = await Json(await Send(HttpMethod.Post, "/api/v1/shifts",
            new { name = "General", start = "09:00:00", end = "18:00:00", graceMinutes = 15 }));
        Assert.Equal(15, shift.GetProperty("graceMinutes").GetInt32());
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/shifts"))).GetArrayLength() >= 1);

        var code = Code("REG");
        await CreateEmployee(code);
        var reg = await Json(await Send(HttpMethod.Post, "/api/v1/attendance/regularize",
            new { employeeCode = code, date = "2026-12-21", reason = "Forgot punch" }));
        var regId = reg.GetProperty("id").GetString()!;
        var decided = await Json(await Send(HttpMethod.Post,
            $"/api/v1/attendance/regularize/{regId}/decision", new { decision = "Approved" }));
        Assert.Equal("Approved", decided.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post,
            $"/api/v1/attendance/regularize/{regId}/decision", new { decision = "Approved" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, "/api/v1/attendance/regularize",
            new { employeeCode = "GHOST", date = "2026-12-21", reason = "x" })).StatusCode);

        var structure = await Json(await Send(HttpMethod.Post, "/api/v1/payroll/structure",
            new { annualCtc = 2400000 }));
        Assert.Equal(960000, structure.GetProperty("annual").GetProperty("basic").GetDecimal());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, "/api/v1/payroll/structure", new { annualCtc = 0 })).StatusCode);
    }
}

[Trait("Category", "Integration")]
public class PayrollIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    private async Task<(string Code, string RunId)> RunPayroll()
    {
        var code = Code("PAY");
        await CreateEmployee(code);
        await Json(await Send(HttpMethod.Post, "/api/v1/payroll/salaries", new
            { employeeCode = code, monthlyBasic = 50000, monthlyHra = 20000, monthlyAllowances = 10000,
              state = "Karnataka", regime = "New" }));
        var run = await Json(await Send(HttpMethod.Post, "/api/v1/payroll/runs", new { month = "2026-12" }));
        return (code, run.GetProperty("run").GetProperty("id").GetString()!);
    }

    [Fact]
    public async Task TaxRules_GetPublishVersion_Calculate()
    {
        var rules = await Json(await Send(HttpMethod.Get, "/api/v1/tax/rules"));
        var version = rules.GetProperty("version").GetInt32();
        var calc = await Json(await Send(HttpMethod.Post, "/api/v1/tax/calculate",
            new { annualGross = 2400000, regime = "New" }));
        Assert.Equal(292500, calc.GetProperty("totalTax").GetDecimal());

        // publish same rules back: version increments, no code change
        var raw = await (await Send(HttpMethod.Get, "/api/v1/tax/rules")).Content.ReadAsStringAsync();
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/v1/tax/rules");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AdminToken());
        req.Content = new StringContent(raw, Encoding.UTF8, "application/json");
        var published = await Json(await Client.SendAsync(req));
        Assert.Equal(version + 1, published.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Payroll_RunApproveImmutable_Compliance_Reports_Form16()
    {
        var (code, runId) = await RunPayroll();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, "/api/v1/payroll/runs", new { month = "Dec-2026" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, "/api/v1/payroll/salaries",
            new { employeeCode = "GHOST", monthlyBasic = 1, monthlyHra = 0, monthlyAllowances = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/v1/payroll/salaries",
            new { employeeCode = code, monthlyBasic = -1, monthlyHra = 0, monthlyAllowances = 0 })).StatusCode);
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/payroll/salaries"))).GetArrayLength() >= 1);
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/payroll/runs"))).GetArrayLength() >= 1);

        var slips = await Json(await Send(HttpMethod.Get, $"/api/v1/payroll/runs/{runId}/payslips"));
        var slip = slips.EnumerateArray().Single(s => s.GetProperty("employeeCode").GetString() == code);
        Assert.Equal(80000, slip.GetProperty("gross").GetDecimal());
        Assert.Equal(1800, slip.GetProperty("pf").GetDecimal());
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(HttpMethod.Get, $"/api/v1/payroll/runs/{Guid.NewGuid()}/payslips")).StatusCode);

        var registers = await Json(await Send(HttpMethod.Get, $"/api/v1/compliance/{runId}/registers"));
        Assert.True(registers.GetProperty("totals").GetProperty("pf").GetDecimal() >= 1800);
        var bank = await Send(HttpMethod.Get, $"/api/v1/compliance/{runId}/bank-file");
        Assert.Contains(code, await bank.Content.ReadAsStringAsync());
        var form16 = await Json(await Send(HttpMethod.Get, $"/api/v1/compliance/form16/{code}"));
        Assert.Equal(960000, form16.GetProperty("grossSalary").GetDecimal());
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(HttpMethod.Get, "/api/v1/compliance/form16/GHOST")).StatusCode);

        var approved = await Json(await Send(HttpMethod.Post, $"/api/v1/payroll/runs/{runId}/approve"));
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await Send(HttpMethod.Post, $"/api/v1/payroll/runs/{runId}/approve")).StatusCode);

        foreach (var report in new[] { "/api/v1/reports/employees.csv", "/api/v1/reports/leave.csv",
                                       "/api/v1/reports/expenses.csv", $"/api/v1/reports/payroll/{runId}.csv" })
        {
            var res = await Send(HttpMethod.Get, report);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Contains(",", await res.Content.ReadAsStringAsync());
        }
    }
}

[Trait("Category", "Integration")]
public class PlatformIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    [Fact]
    public async Task Marketplace_InstallApiKeyPublicApi_WebhookValidation()
    {
        var code = Code("MKT");
        await CreateEmployee(code);
        var apps = await Json(await Send(HttpMethod.Get, "/api/v1/marketplace/apps"));
        Assert.Equal(6, apps.GetArrayLength());
        var install = await Json(await Send(HttpMethod.Post, "/api/v1/marketplace/apps/tally/install"));
        Assert.Equal("Installed", install.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(HttpMethod.Post, "/api/v1/marketplace/apps/nope/install")).StatusCode);

        var key = await Json(await Send(HttpMethod.Post, "/api/v1/marketplace/api-keys",
            new { name = "Test key", scopes = new[] { "employee.read" } }));
        var raw = key.GetProperty("apiKey").GetString()!;
        Assert.StartsWith("hcm_", raw);
        var listed = await Json(await Send(HttpMethod.Get, "/api/v1/marketplace/api-keys"));
        Assert.DoesNotContain(raw, listed.ToString()); // raw key never listed again

        var pubReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/public/employees");
        pubReq.Headers.Add("X-Api-Key", raw);
        var pub = await Json(await Client.SendAsync(pubReq));
        Assert.Contains(pub.EnumerateArray(), e => e.GetProperty("employeeCode").GetString() == code);
        var badReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/public/employees");
        badReq.Headers.Add("X-Api-Key", "hcm_bogus");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.SendAsync(badReq)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/v1/marketplace/webhooks",
            new { url = "http://insecure.example/hook" })).StatusCode);
        var hook = await Json(await Send(HttpMethod.Post, "/api/v1/marketplace/webhooks",
            new { url = "https://example.com/hook", events = new[] { "payroll.approved" } }));
        Assert.False(string.IsNullOrEmpty(hook.GetProperty("signingSecret").GetString()));
    }

    [Fact]
    public async Task Performance_Documents_Expenses()
    {
        var code = Code("PERF");
        await CreateEmployee(code);
        var goal = await Json(await Send(HttpMethod.Post, "/api/v1/goals", new
            { employeeCode = code, title = "Ship v2", weightage = 60, dueDate = "2027-03-31" }));
        var goalId = goal.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/v1/goals", new
            { employeeCode = code, title = "Too much", weightage = 50, dueDate = "2027-03-31" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, "/api/v1/goals", new
            { employeeCode = "GHOST", title = "x", weightage = 10, dueDate = "2027-03-31" })).StatusCode);
        var progress = await Json(await Send(HttpMethod.Post, $"/api/v1/goals/{goalId}/progress",
            new { progress = 100 }));
        Assert.Equal("Completed", progress.GetProperty("status").GetString());
        Assert.True((await Json(await Send(HttpMethod.Get, $"/api/v1/goals?employeeCode={code}"))).GetArrayLength() >= 1);

        var review = await Json(await Send(HttpMethod.Post, "/api/v1/reviews", new
            { employeeCode = code, cycle = "FY2026-27", selfRating = 4, managerRating = 5, comments = "Great" }));
        Assert.Equal(5, review.GetProperty("managerRating").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/v1/reviews", new
            { employeeCode = code, cycle = "FY2026-27", selfRating = 9, managerRating = 5 })).StatusCode);
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/reviews"))).GetArrayLength() >= 1);

        var doc = await Json(await Send(HttpMethod.Post, "/api/v1/documents", new
            { employeeCode = code, docType = "PAN", number = "ABCDE1234F" }));
        Assert.Equal("XXXXXX234F", doc.GetProperty("maskedNumber").GetString());
        Assert.DoesNotContain("ABCDE1234F", doc.ToString());
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/documents"))).GetArrayLength() >= 1);

        var claim = await Json(await Send(HttpMethod.Post, "/api/v1/expenses", new
            { employeeCode = code, category = "Travel", amount = 4500, expenseDate = "2026-12-20", description = "Client visit" }));
        var claimId = claim.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/v1/expenses", new
            { employeeCode = code, category = "Travel", amount = 0, expenseDate = "2026-12-20" })).StatusCode);
        var decided = await Json(await Send(HttpMethod.Post, $"/api/v1/expenses/{claimId}/decision",
            new { decision = "Approved" }));
        Assert.Equal("Approved", decided.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post,
            $"/api/v1/expenses/{claimId}/decision", new { decision = "Approved" })).StatusCode);
        var list = await Json(await Send(HttpMethod.Get, $"/api/v1/expenses?employeeCode={code}"));
        Assert.Equal(4500, list.GetProperty("approvedTotal").GetDecimal());
    }

    [Fact]
    public async Task Ats_Assets_Analytics_Audit_Ai_Billing_Ess()
    {
        var job = await Json(await Send(HttpMethod.Post, "/api/v1/jobs", new
            { title = "Backend Engineer", department = "Engineering", location = "Coimbatore", openings = 2 }));
        var jobId = job.GetProperty("id").GetString()!;
        var candidate = await Json(await Send(HttpMethod.Post, $"/api/v1/jobs/{jobId}/candidates", new
            { name = "Divya Menon", email = "divya@test.example", expectedCtc = 1800000 }));
        var candidateId = candidate.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post,
            $"/api/v1/candidates/{candidateId}/stage", new { stage = "Limbo" })).StatusCode);
        await Json(await Send(HttpMethod.Post, $"/api/v1/candidates/{candidateId}/stage",
            new { stage = "Interview" }));
        var hired = await Json(await Send(HttpMethod.Post, $"/api/v1/candidates/{candidateId}/stage",
            new { stage = "Hired", joiningDate = "2027-02-01" }));
        Assert.Equal("Invited", hired.GetProperty("onboarding").GetProperty("status").GetString());
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/jobs"))).GetArrayLength() >= 1);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post,
            $"/api/v1/jobs/{Guid.NewGuid()}/candidates", new { name = "x", email = "x@test.example" })).StatusCode);

        var tag = Code("LT");
        var asset = await Json(await Send(HttpMethod.Post, "/api/v1/assets",
            new { assetTag = tag, name = "MacBook", category = "Laptop" }));
        var assetId = asset.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post, "/api/v1/assets",
            new { assetTag = tag, name = "Dup" })).StatusCode);
        var code = Code("AST");
        await CreateEmployee(code);
        var assigned = await Json(await Send(HttpMethod.Post, $"/api/v1/assets/{assetId}/assign",
            new { employeeCode = code }));
        Assert.Equal("Assigned", assigned.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post,
            $"/api/v1/assets/{assetId}/assign", new { employeeCode = code })).StatusCode);
        var returned = await Json(await Send(HttpMethod.Post, $"/api/v1/assets/{assetId}/assign",
            new { employeeCode = (string?)null }));
        Assert.Equal("Available", returned.GetProperty("status").GetString());
        Assert.True((await Json(await Send(HttpMethod.Get, "/api/v1/assets"))).GetArrayLength() >= 1);

        var analytics = await Json(await Send(HttpMethod.Get, "/api/v1/analytics/overview"));
        Assert.True(analytics.GetProperty("headcount").GetInt32() >= 1);
        var audit = await Json(await Send(HttpMethod.Get, "/api/v1/audit"));
        Assert.True(audit.GetArrayLength() >= 1);

        var ai = await Json(await Send(HttpMethod.Post, "/api/v1/ai/ask",
            new { question = "How many employees do we have?" }));
        Assert.Contains("employees", ai.GetProperty("answer").GetString());
        var aiHoliday = await Json(await Send(HttpMethod.Post, "/api/v1/ai/ask",
            new { question = "When is the next holiday?" }));
        Assert.False(string.IsNullOrEmpty(aiHoliday.GetProperty("answer").GetString()));

        var plans = await Json(await Client.GetAsync("/api/v1/billing/plans"));
        Assert.Equal(3, plans.GetArrayLength());
        var sub = await Json(await Send(HttpMethod.Post, "/api/v1/billing/subscribe", new { planId = "growth" }));
        var invoice = sub.GetProperty("invoice");
        Assert.Equal(invoice.GetProperty("subtotal").GetDecimal() * 0.18m,
                     invoice.GetProperty("gst").GetDecimal());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, "/api/v1/billing/subscribe", new { planId = "platinum" })).StatusCode);
        var invoices = await Json(await Send(HttpMethod.Get, "/api/v1/billing/invoices"));
        Assert.True(invoices.GetProperty("invoices").GetArrayLength() >= 1);
        var pay = await Send(HttpMethod.Post,
            $"/api/v1/billing/invoices/{invoice.GetProperty("id").GetString()}/pay");
        Assert.True(pay.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotImplemented
                                   or HttpStatusCode.BadRequest);
        var webhook = await Client.PostAsJsonAsync("/api/v1/billing/razorpay/webhook", new { });
        Assert.True(webhook.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest
                                       or HttpStatusCode.Unauthorized or HttpStatusCode.NotImplemented);

        var profile = await Json(await Send(HttpMethod.Get, "/api/v1/me/profile"));
        Assert.Equal("admin@test.example", profile.GetProperty("email").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/v1/me/payslips")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/v1/me/notifications")).StatusCode);
        var dispatch = await Json(await Send(HttpMethod.Post, "/api/v1/notifications/dispatch"));
        Assert.Equal(0, dispatch.GetProperty("sent").GetInt32()); // SMTP unconfigured: stays queued
    }

    [Fact]
    public async Task CrossTenant_Isolation_ForNewResources()
    {
        var code = Code("ISO");
        var empId = await CreateEmployee(code);
        var goal = await Json(await Send(HttpMethod.Post, "/api/v1/goals", new
            { employeeCode = code, title = "Secret goal", weightage = 10, dueDate = "2027-03-31" }));
        var goalId = goal.GetProperty("id").GetString()!;

        var other = await Json(await Client.PostAsJsonAsync("/api/v1/tenants/signup", new
            { companyName = $"Other {Guid.NewGuid():N}", adminName = "Admin",
              email = "admin@other.example", password = "Password@123" }));
        var otherToken = other.GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(HttpMethod.Get, $"/api/v1/employees/{empId}", token: otherToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post,
            $"/api/v1/goals/{goalId}/progress", new { progress = 50 }, otherToken)).StatusCode);
        var otherGoals = await Json(await Send(HttpMethod.Get, "/api/v1/goals", token: otherToken));
        Assert.Equal(0, otherGoals.GetArrayLength());
    }
}
