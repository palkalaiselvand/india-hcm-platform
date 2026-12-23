using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Hcm.Tests;

/// <summary>Who can call what, checked for every endpoint so a new one cannot be forgotten.</summary>
[Trait("Category", "Integration")]
public class AccessTests(HcmFactory f) : IntegrationBase(f)
{
    private static readonly string[] Open =
    [
        "GET /health", "GET /health/ready", "POST /api/v1/tenants/signup", "POST /api/v1/auth/login", "POST /api/v1/auth/refresh", "POST /api/v1/auth/logout", "GET /api/v1/auth/options",
        "POST /api/v1/auth/forgot", "POST /api/v1/auth/link", "POST /api/v1/auth/accept-invite", "POST /api/v1/auth/reset", "GET /api/v1/auth/sso/{tenantSlug}/login", "GET /api/v1/auth/sso/callback",
        "POST /api/v1/auth/sso/exchange", "GET /api/v1/billing/plans",
        "GET /api/v1/public/employees",         // checks an API key itself
        "POST /api/v1/billing/razorpay/webhook", // checks a signature itself
    ];

    private IEnumerable<(string Method, string Route, bool Anonymous)> Endpoints() =>
        Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => (m, "/" + e.RoutePattern.RawText!.Trim('/'), e.Metadata.GetMetadata<IAllowAnonymous>() is not null)));

    [Fact]
    public void OnlyTheseEndpoints_WorkWithoutSigningIn() =>
        Assert.Equal(Open.Order(), Endpoints().Where(e => e.Anonymous).Select(e => $"{e.Method} {e.Route}").Order());

    private static string Fill(string route) => System.Text.RegularExpressions.Regex.Replace(route, @"\{(\w+)(:[^}]*(\([^)]*\))?)?\}", m =>
        m.Value.Contains("guid") ? Guid.NewGuid().ToString() : m.Value.Contains("int") ? "2027" : "x");

    [Fact]
    public async Task EveryOtherEndpoint_Gives401_WithoutAToken_OrWithABadOne()
    {
        var count = 0;
        foreach (var (method, route, _) in Endpoints().Where(e => !e.Anonymous))
        {
            foreach (var token in new[] { null, "a.b.c" })
            {
                var req = new HttpRequestMessage(new(method), Fill(route)) { Content = method == "GET" ? null : JsonContent.Create(new { }) };
                if (token is not null) req.Headers.Authorization = new("Bearer", token);
                var res = await Client.SendAsync(req);
                Assert.True(res.StatusCode == HttpStatusCode.Unauthorized, $"{method} {route} gave {(int)res.StatusCode}");
            }
            count++;
        }
        Assert.True(count > 90, $"Only {count} endpoints were checked");
    }

    // What someone with no permissions can reach. Everything else must answer 403.
    private static bool SelfService(string route) => route.StartsWith("/api/v1/me") || route is "/api/v1/ai/ask" or "/api/v1/approvals" or "/api/v1/approvals/count" or "/api/v1/home" or "/api/v1/changes/{id:guid}/withdraw";

    [Fact]
    public async Task AnEmployee_ReachesOnlySelfService()
    {
        await CreateEmployee("E-1");
        var token = await SignInAs("Employee", "E-1");
        foreach (var (method, route, _) in Endpoints().Where(e => !e.Anonymous))
        {
            var res = await Send(new(method), Fill(route), method == "GET" ? null : new { }, token);
            var forbidden = res.StatusCode == HttpStatusCode.Forbidden;
            Assert.True(forbidden != SelfService(route), $"{method} {route} gave {(int)res.StatusCode} to an employee");
            Assert.True((int)res.StatusCode < 500 || res.StatusCode == HttpStatusCode.NotImplemented, $"{method} {route} gave {(int)res.StatusCode}");
        }
    }

    [Fact]
    public async Task AnEmployee_CanAskForLeave_ClockIn_Claim_AndSeeHolidays()
    {
        await CreateEmployee("M-1"); await CreateEmployee("E-1", manager: "M-1");
        var me = await SignInAs("Employee", "E-1"); var manager = await SignInAs("Manager", "M-1");
        await Post("/api/v1/holidays/seed-india/2027");
        Assert.Equal(6, (await Get("/api/v1/me/holidays?year=2027", me)).GetArrayLength());
        var monday = WorkingMonday();
        Assert.Equal(2, (await Get($"/api/v1/me/leave/days?from={monday:yyyy-MM-dd}&to={monday.AddDays(1):yyyy-MM-dd}", me)).GetProperty("days").GetInt32());
        var leave = await Post("/api/v1/me/leave", new { leaveType = "Casual", from = monday, to = monday.AddDays(1), reason = "Family" }, me);
        await Post("/api/v1/me/attendance/clock-in", new { }, me);
        await Post("/api/v1/me/attendance/clock-out", null, me);
        await Post("/api/v1/me/attendance/corrections", new { date = Today, checkOut = "18:00:00", reason = "Forgot" }, me);
        var claim = await Post("/api/v1/me/expenses", new { category = "Travel", amount = 450, expenseDate = Today, description = "Taxi" }, me);
        Assert.Equal(450, (await Get("/api/v1/me/expenses", me)).GetProperty("pendingTotal").GetDecimal());
        Assert.Equal("Emp M-1", (await Get("/api/v1/me/profile", me)).GetProperty("managerName").GetString());

        // The manager sees all three in one list and decides them.
        var waiting = (await Get("/api/v1/approvals", manager)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("kind").GetString()!).Order();
        Assert.Equal(["Attendance", "Expense", "Leave"], waiting);
        Assert.Equal(0, (await Get("/api/v1/approvals", me)).GetProperty("items").GetArrayLength());
        await Post($"/api/v1/leave/{leave.GetProperty("id").GetString()}/decision", new { decision = "Approved", note = "Enjoy" }, manager);
        await Post($"/api/v1/expenses/{claim.GetProperty("id").GetString()}/decision", new { decision = "Rejected" }, manager);
        Assert.Contains((await Get("/api/v1/me/leave/balance", me)).EnumerateArray(), b => b.GetProperty("leaveType").GetString() == "Casual" && (b.GetProperty("used").GetDecimal() == 2 || monday.Year != Today.Year));
        var news = await Get("/api/v1/me/notifications", me);
        Assert.Contains(news.EnumerateArray(), n => n.GetProperty("body").GetString()!.Contains("Enjoy"));
        Assert.True((await Get("/api/v1/me", me)).GetProperty("unread").GetInt32() > 0);
        await Post("/api/v1/me/notifications/read", null, me);
        Assert.Equal(0, (await Get("/api/v1/me", me)).GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task AManager_DecidesForTheirTeamOnly()
    {
        await CreateEmployee("M-1"); await CreateEmployee("M-2"); await CreateEmployee("E-1", manager: "M-1");
        var manager = await SignInAs("Manager", "M-1"); var other = await SignInAs("Manager", "M-2");
        var monday = WorkingMonday();
        object Leave(string code) => new { employeeCode = code, leaveType = "Casual", from = monday, to = monday };
        var theirs = (await Post("/api/v1/leave", Leave("E-1"))).GetProperty("id").GetString();
        var own = (await Post("/api/v1/leave", Leave("M-1"))).GetProperty("id").GetString();
        Assert.Equal(0, (await Get("/api/v1/leave", other)).GetArrayLength());
        await Fails(HttpStatusCode.NotFound, HttpMethod.Get, "/api/v1/leave/balance/E-1", token: other);
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/v1/leave/{theirs}/decision", new { decision = "Approved" }, other);
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/v1/leave/{own}/decision", new { decision = "Approved" }, manager);
        Assert.Equal("Approved", (await Post($"/api/v1/leave/{theirs}/decision", new { decision = "Approved" }, manager)).GetProperty("status").GetString());
        Assert.Equal("Pending", (await Post($"/api/v1/leave/{theirs}/reopen", null, manager)).GetProperty("status").GetString());
        // No pay for managers, in any list.
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Get, "/api/v1/payroll/salaries", token: manager);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await Get("/api/v1/employees", manager)).GetProperty("items")[0].GetProperty("payroll").ValueKind);
    }

    [Fact]
    public async Task Users_InviteRoleDisableAndSafeguards()
    {
        await CreateEmployee("E-1");
        var hr = await SignInAs("HrAdmin");
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Post, "/api/v1/users/invite", new { fullName = "X", email = "x@test.example", role = "TenantAdmin" }, hr); // HR cannot hand out more than they have
        var invited = await Post("/api/v1/users/invite", new { fullName = "Emp", email = "emp@test.example", role = "Employee", employeeCode = "E-1" }, hr);
        var link = invited.GetProperty("link").GetProperty("url").GetString()!.Split("#token=")[1];
        var info = await Json(await Client.PostAsJsonAsync("/api/v1/auth/link", new { token = link }));
        Assert.Equal(("Invite", "Emp"), (info.GetProperty("purpose").GetString(), info.GetProperty("fullName").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.PostAsJsonAsync("/api/v1/auth/accept-invite", new { token = link, password = "short" })).StatusCode);
        var token = (await Json(await Client.PostAsJsonAsync("/api/v1/auth/accept-invite", new { token = link, password = Password }))).GetProperty("token").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await Client.PostAsJsonAsync("/api/v1/auth/accept-invite", new { token = link, password = Password })).StatusCode); // once only
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/users/invite", new { fullName = "Emp", email = "emp@test.example", role = "Auditor" });

        var users = (await Get("/api/v1/users")).EnumerateArray().ToList();
        var (admin, emp) = (Id("admin@test.example"), Id("emp@test.example"));
        string Id(string email) => users.Single(u => u.GetProperty("email").GetString() == email).GetProperty("id").GetString()!;
        Assert.DoesNotContain("password", users[0].ToString(), StringComparison.OrdinalIgnoreCase);
        // A new role works on the very next request, with the same token.
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Get, "/api/v1/employees", token: token);
        await Post($"/api/v1/users/{emp}/role", new { role = "Auditor" });
        await Get("/api/v1/employees", token);
        await Post($"/api/v1/users/{emp}/disable");
        await Fails(HttpStatusCode.Unauthorized, HttpMethod.Get, "/api/v1/employees", token: token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.PostAsJsonAsync("/api/v1/auth/login", new { tenantSlug = Slug, email = "emp@test.example", password = Password })).StatusCode);
        await Post($"/api/v1/users/{emp}/enable");
        // Nobody can lock themselves out, so the workspace always keeps an owner.
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/v1/users/{admin}/disable");
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/v1/users/{admin}/role", new { role = "Employee" });
    }

    [Fact]
    public async Task AnotherWorkspace_Gets404_ForEveryRecord()
    {
        var emp = await CreatePaidEmployee("E-1");
        await SignInAs("TenantAdmin");
        var monday = WorkingMonday();
        async Task<string> Id(string url, object body) => (await Post(url, body)).GetProperty("id").GetString()!;
        var leave = await Id("/api/v1/leave", new { employeeCode = "E-1", leaveType = "Casual", from = monday, to = monday });
        var fix = await Id("/api/v1/attendance/regularize", new { employeeCode = "E-1", date = Today, reason = "x" });
        var claim = await Id("/api/v1/expenses", new { employeeCode = "E-1", category = "Travel", amount = 10, expenseDate = Today });
        var goal = await Id("/api/v1/goals", new { employeeCode = "E-1", title = "Secret", weightage = 10, dueDate = "2027-03-31" });
        var onboarding = await Id("/api/v1/onboarding", new { candidateName = "N", email = "n@test.example" });
        var document = await Id("/api/v1/documents", new { employeeCode = "E-1", docType = "PAN", number = "ABCDE1234F" });
        var job = await Id("/api/v1/jobs", new { title = "Dev", department = "Eng" });
        var candidate = await Id($"/api/v1/jobs/{job}/candidates", new { name = "C", email = "c@test.example" });
        var asset = await Id("/api/v1/assets", new { assetTag = "LT-1", name = "Laptop" });
        var run = (await Post("/api/v1/payroll/runs", new { month = ThisMonth })).GetProperty("run").GetProperty("id").GetString();
        var user = (await Get("/api/v1/users"))[0].GetProperty("id").GetString();
        var key = await Id("/api/v1/marketplace/api-keys", new { name = "k" });
        var invoice = (await Post("/api/v1/billing/subscribe", new { planId = "growth" })).GetProperty("invoice").GetProperty("id").GetString();

        var (stranger, _) = await Signup();
        var yes = new { decision = "Approved" };
        foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, $"employees/{emp}", null), (HttpMethod.Put, $"employees/{emp}", new { fullName = "X" }), (HttpMethod.Post, $"employees/{emp}/status", new { status = "Active" }),
            (HttpMethod.Get, $"employees/{emp}/pay", null), (HttpMethod.Put, $"employees/{emp}/pay-details", new { pan = "ABCDE1234F" }), (HttpMethod.Post, $"employees/{emp}/pay-details/reveal", new { field = "pan", reason = "x" }),
            (HttpMethod.Post, $"leave/{leave}/decision", yes), (HttpMethod.Post, $"leave/{leave}/reopen", null), (HttpMethod.Post, $"me/leave/{leave}/cancel", null), (HttpMethod.Get, "leave/balance/E-1", null),
            (HttpMethod.Post, $"attendance/regularize/{fix}/decision", yes), (HttpMethod.Post, "attendance/clock-in", new { employeeCode = "E-1" }),
            (HttpMethod.Post, $"expenses/{claim}/decision", yes), (HttpMethod.Post, $"expenses/{claim}/reopen", null), (HttpMethod.Post, $"me/expenses/{claim}/cancel", null),
            (HttpMethod.Post, $"goals/{goal}/progress", new { progress = 5 }), (HttpMethod.Post, $"onboarding/{onboarding}/checklist", new { item = "PAN verified", done = true }), (HttpMethod.Post, $"onboarding/{onboarding}/join", new { employeeCode = "N-1" }),
            (HttpMethod.Post, $"documents/{document}/decision", new { decision = "Verified" }), (HttpMethod.Post, $"documents/{document}/reveal", new { reason = "x" }),
            (HttpMethod.Get, $"jobs/{job}/candidates", null), (HttpMethod.Post, $"candidates/{candidate}/stage", new { stage = "Hired" }), (HttpMethod.Post, $"assets/{asset}/assign", new { employeeCode = "E-1" }),
            (HttpMethod.Get, $"payroll/runs/{run}", null), (HttpMethod.Get, $"payroll/runs/{run}/payslips", null), (HttpMethod.Post, $"payroll/runs/{run}/submit", null), (HttpMethod.Post, $"payroll/runs/{run}/approve", null), (HttpMethod.Delete, $"payroll/runs/{run}", null),
            (HttpMethod.Post, "payroll/salaries", new { employeeCode = "E-1", monthlyPay = 1 }), (HttpMethod.Get, $"compliance/{run}/bank-file", null), (HttpMethod.Get, $"compliance/{run}/registers", null), (HttpMethod.Get, $"reports/payroll/{run}.csv", null),
            (HttpMethod.Get, "compliance/form130/E-1", null), (HttpMethod.Post, $"users/{user}/disable", null), (HttpMethod.Post, $"users/{user}/link", null), (HttpMethod.Post, $"marketplace/api-keys/{key}/revoke", null), (HttpMethod.Post, $"billing/invoices/{invoice}/pay", null),
        })
            await Fails(HttpStatusCode.NotFound, method, $"/api/v1/{url}", body, stranger);
        foreach (var list in new[] { "leave", "attendance", "goals", "reviews", "onboarding", "documents", "jobs", "assets", "payroll/runs", "payroll/salaries", "marketplace/api-keys", "departments", "holidays" })
            Assert.Equal(0, (await Get($"/api/v1/{list}", stranger)).GetArrayLength());
    }
}

[Trait("Category", "Integration")]
public class StartupTests
{
    private sealed class App(string environment, params (string Key, string Value)[] settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
        }
    }
    private static async Task<string> FailsToStart(string environment, params (string, string)[] settings)
    {
        await using var app = new App(environment, settings);
        return Assert.ThrowsAny<Exception>(() => app.CreateClient()).ToString();
    }
    private const string Good = "a-private-key-for-this-test-0123456789-abcdef";

    [Fact]
    public async Task Production_RefusesToStart_WithoutItsOwnKeys()
    {
        Assert.Contains("Auth:SigningKey", await FailsToStart("Production"));
        Assert.Contains("Auth:SigningKey", await FailsToStart("Production", ("Auth:SigningKey", "dev-only-signing-key-change-me-in-production"), ("Security:DataKey", Good)));
        Assert.Contains("Security:DataKey", await FailsToStart("Production", ("Auth:SigningKey", Good)));
        await using var app = new App("Production", ("Auth:SigningKey", Good), ("Security:DataKey", Good + "2"));
        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.False((await client.GetAsync("/swagger/index.html")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", // no demo users
            new { tenantSlug = "technova-solutions", email = "admin@technova.example", password = "Demo@12345" })).StatusCode);
    }

    [Fact]
    public async Task Development_SeedsTheDemoWorkspaces_AndLimitsSignInTries()
    {
        await using var app = new App("Development");
        var client = app.CreateClient();
        async Task<HttpResponseMessage> Login(string slug, string email, string password) => await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantSlug = slug, email, password });
        Assert.Equal(HttpStatusCode.OK, (await Login("shree-manufacturing", "admin@shree.example", "Demo@12345")).StatusCode);
        var login = await (await Login("technova-solutions", "admin@technova.example", "Demo@12345")).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        client.DefaultRequestHeaders.Authorization = new("Bearer", login.GetProperty("token").GetString());
        var people = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/employees?pageSize=100");
        Assert.All(people.GetProperty("items").EnumerateArray(), e => Assert.StartsWith("TN-", e.GetProperty("employeeCode").GetString()));
        var home = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/payroll/home");
        Assert.Equal(2, home.GetProperty("past").GetArrayLength());
        for (var i = 0; ; i++)
        {
            Assert.True(i < 25, "Sign-in tries are not limited");
            if ((await Login("technova-solutions", $"nobody{i}@x.example", "wrong")).StatusCode == HttpStatusCode.TooManyRequests) break;
        }
    }
}
