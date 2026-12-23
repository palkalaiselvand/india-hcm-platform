using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hcm.Domain;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Hcm.Tests;

[Trait("Category", "Integration")]
public class HrIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    [Fact]
    public async Task EmployeeCrud_SearchFilterStatus_DepartmentsLocations_SummaryOrgChart()
    {
        await CreateEmployee("MG-001");
        var empId = await CreateEmployee("MG-002", manager: "MG-001");
        var got = await Get($"/api/v1/employees/{empId}");
        Assert.Equal(("MG-002", "Emp MG-001"), (got.GetProperty("employeeCode").GetString(), got.GetProperty("managerName").GetString()));
        await Fails(HttpStatusCode.NotFound, HttpMethod.Get, $"/api/v1/employees/{Guid.NewGuid()}");
        Assert.Equal(1, (await Get("/api/v1/employees?search=MG-002")).GetProperty("total").GetInt32());
        Assert.Equal(2, (await Get("/api/v1/employees?department=Engineering&pageSize=1")).GetProperty("total").GetInt32());

        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/employees", new { employeeCode = "mg-002", fullName = "Dup", email = "dup2@test.example" });
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/employees", new { employeeCode = "", fullName = "", email = "bad" });
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/employees", new { employeeCode = "X", fullName = "X", email = "x@test.example", managerEmployeeCode = "GHOST" });
        var head = (await Get("/api/v1/employees?search=MG-001")).GetProperty("items")[0].GetProperty("id").GetString();
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Put, $"/api/v1/employees/{head}", new { fullName = "Boss", managerEmployeeCode = "MG-002" }); // a circle

        Assert.Equal("Renamed Person", (await Put($"/api/v1/employees/{empId}", new { fullName = "Renamed Person", department = "People" })).GetProperty("fullName").GetString());
        Assert.Equal("Coimbatore", (await Get($"/api/v1/employees/{empId}")).GetProperty("location").GetString()); // fields that were not sent stay

        Assert.Equal("OnNotice", (await Post($"/api/v1/employees/{empId}/status", new { status = "onnotice" })).GetProperty("status").GetString());
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/employees/{empId}/status", new { status = "Fired" });
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/employees/{empId}/status", new { status = "Exited" }); // payroll needs the last day
        await Post($"/api/v1/employees/{empId}/status", new { status = "Exited", exitDate = Today });

        await Post("/api/v1/departments", new { name = "Finance" });
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/departments", new { name = "" });
        Assert.Contains((await Get("/api/v1/departments")).EnumerateArray(), d => d.GetProperty("name").GetString() == "Finance");
        Assert.Equal("Chennai", (await Post("/api/v1/locations", new { name = "Chennai Office", city = "Chennai", state = "Tamil Nadu" })).GetProperty("city").GetString());
        Assert.Equal(2, (await Get("/api/v1/locations")).GetArrayLength());

        var summary = await Get("/api/v1/hr/summary");
        Assert.Equal((2, 1, "MG-003"), (summary.GetProperty("total").GetInt32(), summary.GetProperty("active").GetInt32(), summary.GetProperty("nextCode").GetString()));
        Assert.Equal("MG-001", Assert.Single((await Get("/api/v1/org-chart")).EnumerateArray()).GetProperty("employeeCode").GetString());
    }

    [Fact]
    public async Task Import_Template_DryRun_Commit_EmptyBody()
    {
        Assert.Contains("employee_code", await (await Send(HttpMethod.Get, "/api/v1/employees/import/template")).Content.ReadAsStringAsync());
        const string csv = "employee_code,full_name,email,department,designation,joining_date,phone,location,manager_code,employment_type,grade\n" +
            "E-100,Manager One,mgr@hr.example,Engineering,Manager,2023-01-10,,Bengaluru,,FullTime,L5\n" +
            "E-101,\"Dev, Junior\",dev@hr.example,Engineering,Engineer,2024-04-01,,Bengaluru,E-100,FullTime,L2\n" +
            "E-101,Duplicate Code,dup@hr.example,Engineering,Engineer,2024-04-01,,Bengaluru,,FullTime,L2\n" +
            "E-102,Bad Email,not-an-email,People,Executive,2024-04-01,,Chennai,,FullTime,L1\n" +
            "E-103,Ghost Manager,ghost@hr.example,People,Executive,2024-04-01,,Chennai,E-999,FullTime,L1\n";
        async Task<HttpResponseMessage> Import(bool dry, string body)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/employees/import?dryRun={dry}") { Content = new StringContent(body, Encoding.UTF8, "text/csv") };
            req.Headers.Authorization = new("Bearer", await AdminToken());
            return await Client.SendAsync(req);
        }
        var dry = await Json(await Import(true, csv));
        Assert.Equal((5, 2, 0), (dry.GetProperty("totalRows").GetInt32(), dry.GetProperty("validRows").GetInt32(), dry.GetProperty("createdRows").GetInt32()));
        Assert.Equal(0, (await Get("/api/v1/employees")).GetProperty("total").GetInt32());
        Assert.Equal(2, (await Json(await Import(false, csv))).GetProperty("createdRows").GetInt32());
        Assert.Contains((await Get("/api/v1/departments")).EnumerateArray(), d => d.GetProperty("name").GetString() == "Engineering" && d.GetProperty("headcount").GetInt32() == 2);
        Assert.Equal(1, (await Get("/api/v1/employees?search=junior")).GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await Import(true, "")).StatusCode);
    }

    [Fact]
    public async Task Onboarding_ChecklistJoin_AndErrors()
    {
        var created = await Post("/api/v1/onboarding", new { candidateName = "New Joiner", email = "nj@test.example", department = "Engineering", designation = "Dev", joiningDate = "2027-01-04" });
        var id = created.GetProperty("id").GetString()!;
        Assert.Equal(("Invited", 8), (created.GetProperty("status").GetString(), created.GetProperty("checklist").GetArrayLength()));
        Assert.Equal("DocsPending", (await Post($"/api/v1/onboarding/{id}/checklist", new { item = "PAN verified", done = true })).GetProperty("status").GetString());
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/onboarding/{id}/checklist", new { item = "Nope", done = true });
        Assert.Equal("Probation", (await Post($"/api/v1/onboarding/{id}/join", new { employeeCode = "J-1" })).GetProperty("status").GetString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/onboarding/{id}/join", new { employeeCode = "J-1" });
        Assert.Equal(1, (await Get("/api/v1/onboarding")).GetArrayLength());
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/onboarding", new { candidateName = "", email = "bad" });
    }

    [Fact]
    public async Task PersonalNumbers_AreMasked_AndShowingOneIsRecorded()
    {
        var id = await CreatePaidEmployee("E-1");
        var pay = await Get($"/api/v1/employees/{id}/pay");
        Assert.Equal("234F", pay.GetProperty("payDetails").GetProperty("panEnding").GetString());
        Assert.DoesNotContain("ABCDE1234F", pay.ToString());
        Assert.DoesNotContain("ipher", pay.ToString()); // no encrypted values either
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/employees/{id}/pay-details/reveal", new { field = "pan" }); // a reason is needed
        Assert.Equal("ABCDE1234F", (await Post($"/api/v1/employees/{id}/pay-details/reveal", new { field = "pan", reason = "Form 130 query" })).GetProperty("value").GetString());
        Assert.Contains((await Get("/api/v1/audit?area=Payroll")).GetProperty("items").EnumerateArray().Concat((await Get("/api/v1/audit?search=shown")).GetProperty("items").EnumerateArray()),
            a => a.GetProperty("title").GetString() == "PAN shown for Emp E-1");
        Assert.DoesNotContain("ABCDE1234F", (await Get("/api/v1/audit")).ToString());

        var doc = await Post("/api/v1/documents", new { employeeCode = "E-1", docType = "Aadhaar", number = "1234 5678 9012" });
        Assert.Equal(("XXXXXXXX9012", false), (doc.GetProperty("maskedNumber").GetString(), doc.GetProperty("canReveal").GetBoolean()));
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/documents", new { employeeCode = "E-1", docType = "PAN", number = "nonsense" });
        var pan = await Post("/api/v1/documents", new { employeeCode = "E-1", docType = "PAN", number = "ABCDE1234F" });
        Assert.Equal("Verified", (await Post($"/api/v1/documents/{pan.GetProperty("id").GetString()}/decision", new { decision = "Verified" })).GetProperty("status").GetString());
        Assert.Equal(2, (await Get("/api/v1/documents")).GetArrayLength());
        await CreateEmployee("E-2");
        Assert.Equal(["PAN", "Bank proof"], (await Get("/api/v1/documents/missing")).EnumerateArray().Select(d => d.GetProperty("docType").GetString()));
        await Post("/api/v1/documents/remind", new { employeeCode = "E-2", about = "PAN" });
    }
}

[Trait("Category", "Integration")]
public class TimeLeaveIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    [Fact]
    public async Task Attendance_ClockInOut_DoubleClockInConflict_UnknownEmployee()
    {
        await CreateEmployee("C-1");
        var me = new { employeeCode = "C-1", source = "Web" };
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/attendance/clock-out", me);
        Assert.Equal("Present", (await Post("/api/v1/attendance/clock-in", me)).GetProperty("status").GetString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/attendance/clock-in", me);
        Assert.NotEqual(JsonValueKind.Null, (await Post("/api/v1/attendance/clock-out", me)).GetProperty("checkOut").ValueKind);
        await Fails(HttpStatusCode.NotFound, HttpMethod.Post, "/api/v1/attendance/clock-in", new { employeeCode = "GHOST" });
        Assert.Equal(1, (await Get("/api/v1/attendance")).GetArrayLength());
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Get, "/api/v1/attendance?from=2026-01-01&to=2026-12-31");
    }

    [Fact]
    public async Task Leave_WorkingDays_Overlap_Decision_Balance_Accrual()
    {
        await CreateEmployee("L-1");
        await Post("/api/v1/holidays/seed-india/2027");
        object Leave(string type, string from, string to, string code = "L-1") => new { employeeCode = code, leaveType = type, from, to, reason = "Trip" };
        var leave = await Post("/api/v1/leave", Leave("Casual", "2027-01-25", "2027-01-27")); // Republic Day is in the middle
        Assert.Equal(2, leave.GetProperty("days").GetDecimal());
        var id = leave.GetProperty("id").GetString()!;
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/leave", Leave("Sick", "2027-01-26", "2027-01-28"));
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/leave", Leave("Casual", "2027-02-06", "2027-02-07")); // a weekend
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/leave", Leave("Sabbatical", "2027-03-01", "2027-03-02"));
        Assert.Contains("left", await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/leave", Leave("Casual", "2027-03-01", "2027-03-31")));
        await Fails(HttpStatusCode.NotFound, HttpMethod.Post, "/api/v1/leave", Leave("Casual", "2027-03-01", "2027-03-02", "GHOST"));
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/leave/{id}/decision", new { decision = "Maybe" });
        Assert.Equal("Approved", (await Post($"/api/v1/leave/{id}/decision", new { decision = "Approved" })).GetProperty("status").GetString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/leave/{id}/decision", new { decision = "Rejected" });
        Assert.Equal(1, (await Get("/api/v1/leave?status=Approved")).GetArrayLength());
        Assert.Contains((await Get("/api/v1/leave/balance/L-1?year=2027")).EnumerateArray(), b => b.GetProperty("leaveType").GetString() == "Casual" && b.GetProperty("balance").GetDecimal() == 10);
        Assert.Contains((await Get("/api/v1/leave/accrual/L-1")).EnumerateArray(), b => b.TryGetProperty("accrued", out _));
        await Fails(HttpStatusCode.NotFound, HttpMethod.Get, "/api/v1/leave/balance/GHOST");
    }

    [Fact]
    public async Task HolidaysShifts_Regularization_Structure()
    {
        Assert.Equal(6, (await Post("/api/v1/holidays/seed-india/2028")).GetArrayLength());
        Assert.Equal(6, (await Post("/api/v1/holidays/seed-india/2028")).GetArrayLength()); // safe to repeat
        await Post("/api/v1/holidays", new { date = "2028-04-14", name = "Tamil New Year", kind = "Optional" });
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/holidays", new { date = "2028-04-14", name = "Tamil New Year" });
        Assert.Equal(7, (await Get("/api/v1/holidays?year=2028")).GetArrayLength());
        Assert.Equal(15, (await Post("/api/v1/shifts", new { name = "General", start = "09:00:00", end = "18:00:00" })).GetProperty("graceMinutes").GetInt32());
        Assert.Equal(1, (await Get("/api/v1/shifts")).GetArrayLength());

        await CreateEmployee("R-1");
        var fix = (await Post("/api/v1/attendance/regularize", new { employeeCode = "R-1", date = Today, reason = "Forgot punch", checkIn = "09:15:00" })).GetProperty("id").GetString()!;
        Assert.Equal("Approved", (await Post($"/api/v1/attendance/regularize/{fix}/decision", new { decision = "Approved" })).GetProperty("status").GetString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/attendance/regularize/{fix}/decision", new { decision = "Approved" });
        var record = Assert.Single((await Get("/api/v1/attendance")).EnumerateArray());
        Assert.Equal(new TimeOnly(3, 45), TimeOnly.FromDateTime(record.GetProperty("checkIn").GetDateTimeOffset().UtcDateTime)); // 9:15 in India
        await Fails(HttpStatusCode.NotFound, HttpMethod.Post, "/api/v1/attendance/regularize", new { employeeCode = "GHOST", date = Today, reason = "x" });
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/attendance/regularize", new { employeeCode = "R-1", date = Today.AddDays(1), reason = "x" });

        Assert.Equal(1200000, (await Post("/api/v1/payroll/structure", new { annualCtc = 2400000 })).GetProperty("annual").GetProperty("basic").GetDecimal());
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/payroll/structure", new { annualCtc = 0 });
    }
}

[Trait("Category", "Integration")]
public class PayrollIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    [Fact]
    public async Task OnePayroll_FromInvitedUsersToABankFile()
    {
        // The owner invites payroll and an employee, and people get salaries and bank accounts.
        await CreatePaidEmployee("E-1", 100000); await CreatePaidEmployee("E-2", 20000);
        var payroll = await SignInAs("PayrollAdmin"); var asha = await SignInAs("Employee", "E-1");
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/payroll/runs", new { month = "Dec-2026" }, payroll);
        await Fails(HttpStatusCode.NotFound, HttpMethod.Post, "/api/v1/payroll/salaries", new { employeeCode = "GHOST", monthlyPay = 1, state = "Karnataka" });
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/payroll/salaries", new { employeeCode = "E-1", monthlyBasic = -1 });

        // Payroll prepares the month. Pressing the button twice makes one run.
        var run = (await Post("/api/v1/payroll/runs", new { month = ThisMonth }, payroll)).GetProperty("run").GetProperty("id").GetString()!;
        Assert.Equal(run, (await Post("/api/v1/payroll/runs", new { month = ThisMonth }, payroll)).GetProperty("run").GetProperty("id").GetString());
        var detail = await Get($"/api/v1/payroll/runs/{run}", payroll);
        Assert.Equal((0, 2, "Admin"), (detail.GetProperty("openItems").GetInt32(), detail.GetProperty("step").GetInt32(), detail.GetProperty("approver").GetString()));
        var slip = (await Get($"/api/v1/payroll/runs/{run}/payslips", payroll)).EnumerateArray().Single(s => s.GetProperty("employeeCode").GetString() == "E-1");
        Assert.Equal((100000, 3000, 200), (slip.GetProperty("gross").GetDecimal(), slip.GetProperty("pf").GetDecimal(), Today.Month == 2 ? 200 : slip.GetProperty("professionalTax").GetDecimal()));
        Assert.DoesNotContain("ipher", slip.ToString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Get, $"/api/v1/compliance/{run}/bank-file", token: payroll); // not approved yet

        // A second person approves.
        await Post($"/api/v1/payroll/runs/{run}/submit", null, payroll);
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/v1/payroll/runs/{run}/approve", token: payroll);
        Assert.Contains((await Get("/api/v1/approvals")).GetProperty("items").EnumerateArray(), i => i.GetProperty("kind").GetString() == "Payroll");
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/payroll/runs", new { month = ThisMonth }, payroll);
        Assert.Equal("Approved", (await Post($"/api/v1/payroll/runs/{run}/approve")).GetProperty("status").GetString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/payroll/runs/{run}/approve");

        // The bank file and the returns come from the approved payslips.
        var bank = await (await Send(HttpMethod.Get, $"/api/v1/compliance/{run}/bank-file", token: payroll)).Content.ReadAsStringAsync();
        Assert.Equal(3, bank.Trim().Split("\r\n").Length);
        Assert.Contains("HDFC0001234", bank);
        Assert.Contains("#~#", await (await Send(HttpMethod.Get, $"/api/v1/compliance/{run}/pf-return", token: payroll)).Content.ReadAsStringAsync());
        var registers = await Get($"/api/v1/compliance/{run}/registers", payroll);
        Assert.Equal(3000 + 1200, registers.GetProperty("totals").GetProperty("pf").GetDecimal());
        Assert.Contains("E-2", await (await Send(HttpMethod.Get, $"/api/v1/compliance/{run}/registers/esi.csv", token: payroll)).Content.ReadAsStringAsync());

        // Employees see a payslip only once it is shared.
        Assert.Equal(0, (await Get("/api/v1/me/payslips", asha)).GetArrayLength());
        await Post($"/api/v1/payroll/runs/{run}/paid", null, payroll);
        await Post($"/api/v1/payroll/runs/{run}/share", null, payroll);
        Assert.Equal(1, (await Get("/api/v1/me/payslips", asha)).GetArrayLength());
        Assert.Equal(100000, (await Get("/api/v1/compliance/form130/E-1", payroll)).GetProperty("grossSalary").GetDecimal());
        Assert.Equal("Form 130", (await Get("/api/v1/compliance/form16/E-1", payroll)).GetProperty("form").GetString());
        await Fails(HttpStatusCode.NotFound, HttpMethod.Get, "/api/v1/compliance/form130/GHOST", token: payroll);

        var filing = (await Get("/api/v1/compliance/filings", payroll)).EnumerateArray().First(i => i.GetProperty("kind").GetString() == "PF");
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/compliance/filings", new { kind = "PF", period = ThisMonth }, payroll);
        await Post("/api/v1/compliance/filings", new { kind = "PF", period = ThisMonth, reference = "TRRN 1" }, payroll);
        Assert.Contains((await Get("/api/v1/compliance/filings", payroll)).EnumerateArray(), i => i.GetProperty("reference").GetString() == "TRRN 1");
        Assert.Equal(1, (await Get("/api/v1/payroll/home", payroll)).GetProperty("past").GetArrayLength());

        foreach (var report in new[] { "employees", "leave", "expenses", $"payroll/{run}", $"journal/{run}" })
            Assert.StartsWith("\"", await (await Send(HttpMethod.Get, $"/api/v1/reports/{report}.csv", token: payroll)).Content.ReadAsStringAsync());
        await Send(HttpMethod.Get, "/api/v1/reports/audit.csv");
        var journal = (await (await Send(HttpMethod.Get, $"/api/v1/reports/journal/{run}.csv", token: payroll)).Content.ReadAsStringAsync()).Trim().Split("\r\n").Skip(1).Select(l => l.Split(',').Select(c => c.Trim('"')).ToArray()).ToList();
        static decimal Sum(IEnumerable<string> v) => v.Where(x => x != "").Sum(decimal.Parse);
        Assert.Equal(Sum(journal.Select(l => l[2])), Sum(journal.Select(l => l[3]))); // debits equal credits

        var actions = (await Get("/api/v1/audit?pageSize=100")).GetProperty("items").EnumerateArray().Select(a => a.GetProperty("action").GetString()).ToHashSet();
        Assert.Superset(new HashSet<string?> { "salary.set", "paydetails.changed", "payroll.prepared", "payroll.submitted", "payroll.approved", "payroll.bankfile", "payroll.paid", "payroll.shared", "user.invited" }, actions);
    }

    [Fact]
    public async Task Issues_MustBeDecided_BeforeSending()
    {
        await CreatePaidEmployee("E-1"); await CreateEmployee("E-2");
        await Post("/api/v1/payroll/salaries", new { employeeCode = "E-2", monthlyPay = 30000, state = "Karnataka" }); // no bank account
        var payroll = await SignInAs("PayrollAdmin");
        var run = (await Post("/api/v1/payroll/runs", new { month = ThisMonth }, payroll)).GetProperty("run").GetProperty("id").GetString()!;
        Assert.Contains("1 item", await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/payroll/runs/{run}/submit", token: payroll));
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/payroll/runs/{run}/decisions", new { key = "bank:E-2", action = "pay" }, payroll);
        await Post($"/api/v1/payroll/runs/{run}/decisions", new { key = "bank:E-2", action = "hold" }, payroll);
        var detail = await Get($"/api/v1/payroll/runs/{run}", payroll);
        Assert.Equal((0, 1), (detail.GetProperty("openItems").GetInt32(), detail.GetProperty("held").GetInt32()));
        await Post($"/api/v1/payroll/runs/{run}/submit", null, payroll);
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/payroll/runs/{run}/send-back", new { });
        Assert.Equal("Preview", (await Post($"/api/v1/payroll/runs/{run}/send-back", new { note = "Wait for E-2" })).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/v1/payroll/runs/{run}", token: payroll)).StatusCode);
        await Fails(HttpStatusCode.NotFound, HttpMethod.Get, $"/api/v1/payroll/runs/{run}", token: payroll);
    }

    [Fact]
    public async Task TwoPeopleApprovingAtOnce_ApproveOnce()
    {
        await CreatePaidEmployee("E-1");
        var payroll = await SignInAs("PayrollAdmin"); var second = await SignInAs("TenantAdmin");
        var runs = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Send(HttpMethod.Post, "/api/v1/payroll/runs", new { month = ThisMonth }, payroll)));
        Assert.All(runs, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict));
        var run = Assert.Single((await Get("/api/v1/payroll/runs", payroll)).EnumerateArray()).GetProperty("id").GetString();
        await Post($"/api/v1/payroll/runs/{run}/submit", null, payroll);
        var admin = await AdminToken();
        var approvals = await Task.WhenAll(new[] { admin, second, admin, second }.Select(t => Send(HttpMethod.Post, $"/api/v1/payroll/runs/{run}/approve", token: t)));
        Assert.Single(approvals, r => r.StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task SalaryChange_WaitsForASecondPerson_AndKeepsHistory()
    {
        var id = await CreatePaidEmployee("E-1", 50000);
        var hr = await SignInAs("HrAdmin");
        var asked = await Post("/api/v1/payroll/salaries", new { employeeCode = "E-1", monthlyPay = 60000, reason = "Promotion" }, hr);
        Assert.False(asked.GetProperty("applied").GetBoolean());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/payroll/salaries", new { employeeCode = "E-1", monthlyPay = 70000 }, hr);
        var change = asked.GetProperty("request").GetProperty("id").GetString();
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/v1/changes/{change}/decision", new { decision = "Approved" }, hr);
        await Post($"/api/v1/changes/{change}/decision", new { decision = "Approved" });
        var pay = await Get($"/api/v1/employees/{id}/pay");
        Assert.Equal((2, 60000), (pay.GetProperty("history").GetArrayLength(), pay.GetProperty("current").GetProperty("monthlyGross").GetDecimal()));

        var bank = await Put($"/api/v1/employees/{id}/pay-details", new { bankName = "ICICI", ifsc = "ICIC0001234", accountNumber = "998877665544" }, hr);
        Assert.False(bank.GetProperty("applied").GetBoolean());
        var bankChange = bank.GetProperty("request").GetProperty("id").GetString();
        Assert.Equal("Cancelled", (await Post($"/api/v1/changes/{bankChange}/withdraw", null, hr)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task TaxRules_PublishPreviewProposeCalculate()
    {
        await CreatePaidEmployee("E-1", 200000);
        var text = await (await Send(HttpMethod.Get, "/api/v1/tax/rules")).Content.ReadAsStringAsync();
        var rules = JsonSerializer.Deserialize<TaxRuleSet>(text, JsonSerializerOptions.Web)!;
        Assert.Equal(292500, (await Post("/api/v1/tax/calculate", new { annualGross = 2400000, regime = "New" })).GetProperty("totalTax").GetDecimal());
        var published = await Put("/api/v1/tax/rules", rules with { Summary = "Same again" });
        Assert.Equal(rules.Version + 1, published.GetProperty("version").GetInt32());
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Put, "/api/v1/tax/rules", rules with { NewRegimeSlabs = [] });
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Put, "/api/v1/tax/rules", new { });

        var draft = rules with { CessPercent = 10, Summary = "Cess 10%", EffectiveFrom = PayMonth.FirstDay(ThisMonth).AddMonths(2) };
        var payroll = await SignInAs("PayrollAdmin");
        var preview = await Post("/api/v1/tax/rules/preview", draft, payroll);
        Assert.True(preview.GetProperty("affected").GetInt32() == 1 && preview.GetProperty("totalChange").GetDecimal() < 0);
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Put, "/api/v1/tax/rules", draft, payroll);
        await Post("/api/v1/tax/rules/propose", draft, payroll);
        var versions = await Get("/api/v1/tax/rules/versions");
        Assert.True(versions.GetProperty("proposal").GetProperty("canDecide").GetBoolean());
        await Post($"/api/v1/changes/{versions.GetProperty("proposal").GetProperty("id").GetString()}/decision", new { decision = "Approved" });
        Assert.Equal(rules.Version + 2, (await Get("/api/v1/tax/rules/versions")).GetProperty("versions")[0].GetProperty("version").GetInt32());
    }
}

[Trait("Category", "Integration")]
public class PlatformIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    [Fact]
    public async Task Integrations_AreHonest_ApiKeysWork_WebhooksAreChecked()
    {
        await CreateEmployee("K-1");
        var apps = await Get("/api/v1/marketplace/apps");
        Assert.Equal(6, apps.GetArrayLength());
        Assert.All(apps.EnumerateArray(), a => Assert.False(a.GetProperty("available").GetBoolean())); // none of them exist yet
        await Post("/api/v1/marketplace/apps/tally/request");
        await Fails(HttpStatusCode.NotFound, HttpMethod.Post, "/api/v1/marketplace/apps/nope/request");

        var key = await Post("/api/v1/marketplace/api-keys", new { name = "Test key", scopes = new[] { "employee.read" } });
        var raw = key.GetProperty("apiKey").GetString()!;
        Assert.StartsWith("hcm_", raw);
        Assert.DoesNotContain(raw, (await Get("/api/v1/marketplace/api-keys")).ToString()); // never listed again
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/marketplace/api-keys", new { name = "x", scopes = new[] { "payroll.read" } });
        async Task<HttpResponseMessage> Public(string k) { var r = new HttpRequestMessage(HttpMethod.Get, "/api/v1/public/employees"); r.Headers.Add("X-Api-Key", k); return await Client.SendAsync(r); }
        Assert.Equal("K-1", Assert.Single((await Json(await Public(raw))).EnumerateArray()).GetProperty("employeeCode").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Public("hcm_bogus")).StatusCode);
        await Post($"/api/v1/marketplace/api-keys/{key.GetProperty("id").GetString()}/revoke");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Public(raw)).StatusCode);

        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/marketplace/webhooks", new { url = "http://insecure.example/hook" });
        var hook = await Post("/api/v1/marketplace/webhooks", new { url = "https://example.com/hook", events = new[] { "payroll.approved" } });
        Assert.False(string.IsNullOrEmpty(hook.GetProperty("signingSecret").GetString()));
        Assert.False((await Get("/api/v1/marketplace/webhooks"))[0].GetProperty("delivering").GetBoolean());
        await Post($"/api/v1/marketplace/webhooks/{hook.GetProperty("id").GetString()}/remove");
    }

    [Fact]
    public async Task Performance_And_Expenses()
    {
        await CreateEmployee("P-1");
        object Goal(string title, int weight, string code = "P-1") => new { employeeCode = code, title, weightage = weight, dueDate = "2027-03-31" };
        var goal = (await Post("/api/v1/goals", Goal("Ship v2", 60))).GetProperty("id").GetString()!;
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/goals", Goal("Too much", 50));
        await Fails(HttpStatusCode.NotFound, HttpMethod.Post, "/api/v1/goals", Goal("x", 10, "GHOST"));
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/goals/{goal}/progress", new { progress = 101 });
        Assert.Equal("Completed", (await Post($"/api/v1/goals/{goal}/progress", new { progress = 100 })).GetProperty("status").GetString());
        Assert.Equal(1, (await Get("/api/v1/goals?employeeCode=P-1")).GetArrayLength());
        object Review(int self) => new { employeeCode = "P-1", cycle = "2026-27", selfRating = self, managerRating = 5, comments = "Great" };
        Assert.Equal(5, (await Post("/api/v1/reviews", Review(4))).GetProperty("managerRating").GetInt32());
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/reviews", Review(9));
        Assert.Equal(1, (await Get("/api/v1/reviews")).GetArrayLength());

        object Claim(decimal amount) => new { employeeCode = "P-1", category = "Travel", amount, expenseDate = Today, description = "Client visit" };
        var claim = (await Post("/api/v1/expenses", Claim(4500))).GetProperty("id").GetString()!;
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/expenses", Claim(0));
        Assert.Equal("Approved", (await Post($"/api/v1/expenses/{claim}/decision", new { decision = "Approved" })).GetProperty("status").GetString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/expenses/{claim}/decision", new { decision = "Approved" });
        Assert.Equal(4500, (await Get("/api/v1/expenses?employeeCode=P-1")).GetProperty("approvedTotal").GetDecimal());
        await Post($"/api/v1/expenses/{claim}/reopen");
        Assert.Equal(4500, (await Get("/api/v1/expenses")).GetProperty("pendingTotal").GetDecimal());
        Assert.Contains((await Get("/api/v1/audit?search=claim")).GetProperty("items").EnumerateArray(), a => a.GetProperty("action").GetString() == "expense.approved");
    }

    [Fact]
    public async Task Hiring_Assets_Analytics_Audit()
    {
        var job = (await Post("/api/v1/jobs", new { title = "Backend Engineer", department = "Engineering", location = "Coimbatore", openings = 2 })).GetProperty("id").GetString()!;
        var candidate = (await Post($"/api/v1/jobs/{job}/candidates", new { name = "Divya Menon", email = "divya@test.example", expectedCtc = 1800000 })).GetProperty("id").GetString()!;
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/v1/candidates/{candidate}/stage", new { stage = "Limbo" });
        await Post($"/api/v1/candidates/{candidate}/stage", new { stage = "Interview" });
        Assert.Equal(1, (await Get("/api/v1/jobs"))[0].GetProperty("pipeline").GetProperty("Interview").GetInt32());
        Assert.Equal("Invited", (await Post($"/api/v1/candidates/{candidate}/stage", new { stage = "Hired", joiningDate = "2027-02-01" })).GetProperty("onboarding").GetProperty("status").GetString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/candidates/{candidate}/stage", new { stage = "Hired" }); // not onboarded twice
        await Post($"/api/v1/jobs/{job}/status", new { status = "Closed" });
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/jobs/{job}/candidates", new { name = "x", email = "x@test.example" });

        var asset = (await Post("/api/v1/assets", new { assetTag = "LT-1", name = "MacBook", category = "Laptop" })).GetProperty("id").GetString()!;
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/assets", new { assetTag = "lt-1", name = "Dup" });
        await CreateEmployee("A-1");
        Assert.Equal("Assigned", (await Post($"/api/v1/assets/{asset}/assign", new { employeeCode = "A-1" })).GetProperty("status").GetString());
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/v1/assets/{asset}/assign", new { employeeCode = "A-1" });
        Assert.Equal("Emp A-1", (await Get("/api/v1/assets"))[0].GetProperty("assignedName").GetString());
        Assert.Equal("Available", (await Post($"/api/v1/assets/{asset}/assign", new { employeeCode = (string?)null })).GetProperty("status").GetString());

        Assert.Equal(1, (await Get("/api/v1/analytics/overview")).GetProperty("headcount").GetInt32());
        Assert.Equal(JsonValueKind.Array, (await Get("/api/v1/home")).GetProperty("away").ValueKind);
        var audit = await Get("/api/v1/audit?pageSize=2");
        Assert.Equal(2, audit.GetProperty("items").GetArrayLength());
        Assert.True(audit.GetProperty("total").GetInt32() > 2);
    }

    [Fact]
    public async Task Assistant_AnswersFromRules_AndSharesOnlyWhatTheRoleAllows()
    {
        await CreateEmployee("E-1");
        var employee = await SignInAs("Employee", "E-1");
        async Task<string> Ask(string question, string? token = null) => (await Post("/api/v1/ai/ask", new { question }, token)).GetProperty("answer").GetString()!;
        Assert.Contains("1 people", await Ask("How many employees do we have?"));
        Assert.DoesNotContain("work here", await Ask("How many employees do we have?", employee));
        Assert.Contains("12 of 12 casual", await Ask("How much leave do I have?", employee));
        Assert.Contains("payslip", await Ask("What was my salary?", employee));
        Assert.NotEqual("", await Ask("When is the next holiday?"));
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/ai/ask", new { question = "" });
    }

    [Fact]
    public async Task Billing_PlansInvoices_AndUnsignedWebhooksChangeNothing()
    {
        Assert.Equal(3, (await Json(await Client.GetAsync("/api/v1/billing/plans"))).GetArrayLength());
        var invoice = (await Post("/api/v1/billing/subscribe", new { planId = "growth" })).GetProperty("invoice");
        Assert.Equal(invoice.GetProperty("subtotal").GetDecimal() * 0.18m, invoice.GetProperty("gst").GetDecimal());
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/billing/subscribe", new { planId = "platinum" });
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/billing/subscribe", new { planId = "growth" });
        var id = invoice.GetProperty("id").GetString();
        await Fails(HttpStatusCode.NotImplemented, HttpMethod.Post, $"/api/v1/billing/invoices/{id}/pay"); // Razorpay is not set up here

        var forged = $$$"""{"event":"payment.captured","payload":{"payment":{"entity":{"id":"pay_1","order_id":"o","amount":1,"currency":"INR","notes":{"invoice":"{{{invoice.GetProperty("tenantId").GetString()}}}:{{{id}}}" } } } } }""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.PostAsync("/api/v1/billing/razorpay/webhook", new StringContent(forged))).StatusCode);
        var signed = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/razorpay/webhook") { Content = new StringContent(forged) };
        signed.Headers.Add("X-Razorpay-Signature", Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(Array.Empty<byte>(), Encoding.UTF8.GetBytes(forged))).ToLowerInvariant());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.SendAsync(signed)).StatusCode);
        Assert.Equal("Issued", (await Get("/api/v1/billing/invoices")).GetProperty("invoices")[0].GetProperty("status").GetString());
        Assert.Equal(0, (await Post("/api/v1/notifications/dispatch")).GetProperty("sent").GetInt32()); // SMTP is not set up here either
    }
}

/// <summary>Billing with Razorpay set up, and the provider's API replaced by a stub.</summary>
[Trait("Category", "Integration")]
public class RazorpayIntegrationTests(HcmFactory f) : IntegrationBase(f)
{
    private const string Secret = "whsec_test_only";
    private sealed class Provider : HttpMessageHandler
    {
        public int Orders;
        public string LastBody = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastBody = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = $"order_{Interlocked.Increment(ref Orders)}" }) };
        }
    }

    [Fact]
    public async Task AnOrderIsPaidOnce_OnlyByAMatchingSignedPayment()
    {
        var provider = new Provider();
        await using var app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddSingleton<Hcm.Application.IPaymentGateway>(new Hcm.Infrastructure.RazorpayGateway(new("key_id", "key_secret", Secret), new HttpClient(provider)))));
        var client = app.CreateClient();
        async Task<JsonElement> Call(HttpMethod method, string url, object? body, string? token) 
        {
            var r = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
            if (token is not null) r.Headers.Authorization = new("Bearer", token);
            return await Json(await client.SendAsync(r));
        }
        var token = (await Call(HttpMethod.Post, "/api/v1/tenants/signup", new { companyName = $"Pay {Guid.NewGuid():N}", adminName = "A", email = "a@test.example", password = Password }, null)).GetProperty("token").GetString();
        var invoice = (await Call(HttpMethod.Post, "/api/v1/billing/subscribe", new { planId = "growth" }, token)).GetProperty("invoice");
        var (id, tenant, total) = (invoice.GetProperty("id").GetString(), invoice.GetProperty("tenantId").GetString(), invoice.GetProperty("total").GetDecimal());
        var first = await Call(HttpMethod.Post, $"/api/v1/billing/invoices/{id}/pay", null, token);
        Assert.Equal("order_1", first.GetProperty("orderId").GetString());
        Assert.Contains($"{tenant}:{id}", provider.LastBody); // the order names its invoice, so the payment can be matched
        Assert.Equal("order_1", (await Call(HttpMethod.Post, $"/api/v1/billing/invoices/{id}/pay", null, token)).GetProperty("orderId").GetString()); // no second order

        async Task<string> Pay(string order, long paise)
        {
            var body = $$$"""{"event":"payment.captured","payload":{"payment":{"entity":{"id":"pay_9","order_id":"{{{order}}}","amount":{{{paise}}},"currency":"INR","notes":{"invoice":"{{{tenant}}}:{{{id}}}" } } } } }""";
            var r = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/razorpay/webhook") { Content = new StringContent(body) };
            r.Headers.Add("X-Razorpay-Signature", Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant());
            await Json(await client.SendAsync(r));
            return (await Call(HttpMethod.Get, "/api/v1/billing/invoices", null, token)).GetProperty("invoices")[0].GetProperty("status").GetString()!;
        }
        var due = (long)(total * 100);
        Assert.Equal("Issued", await Pay("order_other", due));
        Assert.Equal("Issued", await Pay("order_1", due - 1));
        Assert.Equal("Paid", await Pay("order_1", due));
        Assert.Equal("Paid", await Pay("order_1", due)); // the provider may repeat itself
    }
}
