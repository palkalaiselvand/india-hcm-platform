using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Hcm.Tests;

/// <summary>
/// Phase 0 exit criteria: tenant isolation + auth, proven over HTTP.
/// Every new resource type must add its cross-tenant case here.
/// </summary>
[Trait("Category", "Integration")]
public class TenancyAndAuthTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    public TenancyAndAuthTests(WebApplicationFactory<Program> factory) => _client = factory.CreateClient();

    private async Task<(string Token, string Slug)> Signup(string company, string email)
    {
        var res = await _client.PostAsJsonAsync("/api/v1/tenants/signup",
            new { companyName = company, adminName = "Admin", email, password = "Password@123" });
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (json.GetProperty("token").GetString()!,
                json.GetProperty("tenant").GetProperty("slug").GetString()!);
    }

    private HttpRequestMessage Authed(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return req;
    }

    [Fact]
    public async Task Health_IsOk()
    {
        var res = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Signup_CreatesTenant_AndTokenCarriesTenant()
    {
        var (token, slug) = await Signup($"Acme {Guid.NewGuid():N}", "admin@acme.example");
        var me = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/me", token));
        me.EnsureSuccessStatusCode();
        var json = await me.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(slug, json.GetProperty("tenantSlug").GetString());
        Assert.Contains("tenant.admin",
            json.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
    }

    [Fact]
    public async Task CrossTenant_EmployeeRead_Returns404_AndListIsIsolated()
    {
        var (tokenA, _) = await Signup($"Alpha {Guid.NewGuid():N}", "admin@alpha.example");
        var (tokenB, _) = await Signup($"Beta {Guid.NewGuid():N}", "admin@beta.example");

        var created = await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/employees", tokenA,
            new { employeeCode = "A-001", fullName = "Alpha Emp", email = "emp@alpha.example", department = "Eng", designation = "Dev" }));
        created.EnsureSuccessStatusCode();
        var emp = await created.Content.ReadFromJsonAsync<JsonElement>();
        var empId = emp.GetProperty("id").GetString();

        // Tenant B must not see Tenant A's employee by id…
        var cross = await _client.SendAsync(Authed(HttpMethod.Get, $"/api/v1/employees/{empId}", tokenB));
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);

        // …nor in its list.
        var listB = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/employees", tokenB));
        var employeesB = await listB.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, employeesB.GetProperty("total").GetInt32());

        // Same employee code in another tenant is allowed (unique per tenant, not global).
        var sameCode = await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/employees", tokenB,
            new { employeeCode = "A-001", fullName = "Beta Emp", email = "emp@beta.example", department = "Ops", designation = "Exec" }));
        Assert.Equal(HttpStatusCode.Created, sameCode.StatusCode);
    }

    [Fact]
    public async Task Login_IsScopedToTenant()
    {
        var (_, slugA) = await Signup($"Gamma {Guid.NewGuid():N}", "same@person.example");
        var (_, slugB) = await Signup($"Delta {Guid.NewGuid():N}", "other@person.example");

        var ok = await _client.PostAsJsonAsync("/api/v1/auth/login",
            new { tenantSlug = slugA, email = "same@person.example", password = "Password@123" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        // Correct email+password, wrong workspace → rejected.
        var wrongTenant = await _client.PostAsJsonAsync("/api/v1/auth/login",
            new { tenantSlug = slugB, email = "same@person.example", password = "Password@123" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongTenant.StatusCode);

        var wrongPassword = await _client.PostAsJsonAsync("/api/v1/auth/login",
            new { tenantSlug = slugA, email = "same@person.example", password = "Wrong@12345" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_AndTamperedToken_AreRejected()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.GetAsync("/api/v1/employees")).StatusCode);

        var (token, _) = await Signup($"Echo {Guid.NewGuid():N}", "admin@echo.example");
        var tampered = token[..^2] + "xx";
        var res = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/employees", tampered));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task DemoSeed_TenantsAreIsolated()
    {
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login",
            new { tenantSlug = "technova-solutions", email = "admin@technova.example", password = "Demo@12345" });
        login.EnsureSuccessStatusCode();
        var json = await login.Content.ReadFromJsonAsync<JsonElement>();
        var token = json.GetProperty("token").GetString()!;

        var list = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/employees", token));
        var page = await list.Content.ReadFromJsonAsync<JsonElement>();
        var employees = page.GetProperty("items");
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.All(employees.EnumerateArray(),
            e => Assert.StartsWith("TN-", e.GetProperty("employeeCode").GetString()));
    }
}
