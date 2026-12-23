using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
namespace Hcm.Tests;
[Trait("Category", "Integration")]
public class TimeLeaveOnboardingTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    public TimeLeaveOnboardingTests(WebApplicationFactory<Program> f) => _client = f.CreateClient();
    private async Task<string> Token()
    {
        var r = await _client.PostAsJsonAsync("/api/v1/tenants/signup",
            new { companyName = $"TimeCo {Guid.NewGuid():N}", adminName = "A", email = "a@t.example", password = "Password@123" });
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }
    private HttpRequestMessage Req(HttpMethod m, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(m, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return req;
    }
    [Fact]
    public async Task Onboarding_ToEmployee_AndLeaveFlow_AreTenantIsolated()
    {
        var token = await Token(); var other = await Token();
        var created = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/onboarding", token,
            new { candidateName = "New Joiner", email = "new@t.example", department = "Engineering", designation = "Engineer" }));
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var joined = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/onboarding/{id}/join", token,
            new { employeeCode = "T-001" }));
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);

        var leave = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/leave", token,
            new { employeeCode = "T-001", leaveType = "Casual", from = "2026-12-28", to = "2026-12-29", reason = "Family" }));
        var leaveId = (await leave.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var cross = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/leave/{leaveId}/decision", other,
            new { decision = "Approved" }));
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        var approved = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/leave/{leaveId}/decision", token,
            new { decision = "Approved" }));
        Assert.Equal("Approved", (await approved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }
}
