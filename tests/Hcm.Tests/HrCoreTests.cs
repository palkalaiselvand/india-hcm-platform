using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Hcm.Tests;

[Trait("Category", "Integration")]
public class HrCoreTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    public HrCoreTests(WebApplicationFactory<Program> factory) => _client = factory.CreateClient();

    private async Task<string> SignupToken()
    {
        var res = await _client.PostAsJsonAsync("/api/v1/tenants/signup",
            new { companyName = $"HrCo {Guid.NewGuid():N}", adminName = "Admin", email = "admin@hr.example", password = "Password@123" });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    private HttpRequestMessage Authed(HttpMethod m, string url, string token, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(m, url) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return req;
    }

    private const string Csv =
        "employee_code,full_name,email,department,designation,joining_date,phone,location,manager_code,employment_type,grade\n" +
        "E-100,Manager One,mgr@hr.example,Engineering,Manager,2023-01-10,,Bengaluru,,FullTime,L5\n" +
        "E-101,\"Dev, Junior\",dev@hr.example,Engineering,Engineer,2024-04-01,,Bengaluru,E-100,FullTime,L2\n" +
        "E-101,Duplicate Code,dup@hr.example,Engineering,Engineer,2024-04-01,,Bengaluru,,FullTime,L2\n" +
        "E-102,Bad Email,not-an-email,People,Executive,2024-04-01,,Chennai,,FullTime,L1\n" +
        "E-103,Ghost Manager,ghost@hr.example,People,Executive,2024-04-01,,Chennai,E-999,FullTime,L1\n";

    [Fact]
    public async Task Import_DryRun_ValidatesWithoutWriting_ThenCommitCreatesValidRows()
    {
        var token = await SignupToken();
        var dry = await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/employees/import?dryRun=true", token,
            new StringContent(Csv, Encoding.UTF8, "text/csv")));
        dry.EnsureSuccessStatusCode();
        var dryJson = await dry.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, dryJson.GetProperty("totalRows").GetInt32());
        Assert.Equal(2, dryJson.GetProperty("validRows").GetInt32());
        Assert.Equal(0, dryJson.GetProperty("createdRows").GetInt32());

        var list = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/employees", token));
        Assert.Equal(0, (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("total").GetInt32());

        var commit = await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/employees/import?dryRun=false", token,
            new StringContent(Csv, Encoding.UTF8, "text/csv")));
        var commitJson = await commit.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, commitJson.GetProperty("createdRows").GetInt32());

        // Import auto-created the department; search + summary reflect the tenant only.
        var depts = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/departments", token));
        var deptJson = await depts.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(deptJson.EnumerateArray(), d => d.GetProperty("name").GetString() == "Engineering"
            && d.GetProperty("headcount").GetInt32() == 2);

        var search = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/employees?search=junior", token));
        Assert.Equal(1, (await search.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Lifecycle_StatusChange_AndCrossTenantUpdateBlocked()
    {
        var tokenA = await SignupToken();
        var tokenB = await SignupToken();
        var created = await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/employees", tokenA,
            JsonContent.Create(new { employeeCode = "L-1", fullName = "Life Cycle", email = "life@hr.example", department = "Ops", designation = "Exec" })));
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        var status = await _client.SendAsync(Authed(HttpMethod.Post, $"/api/v1/employees/{id}/status", tokenA,
            JsonContent.Create(new { status = "OnNotice" })));
        Assert.Equal("OnNotice", (await status.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        var cross = await _client.SendAsync(Authed(HttpMethod.Post, $"/api/v1/employees/{id}/status", tokenB,
            JsonContent.Create(new { status = "Exited" })));
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
    }
}
