using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Hcm.Tests;

/// <summary>
/// Test categories (xUnit traits):
///   Category=Unit        pure logic, no HTTP, milliseconds
///   Category=Integration full HTTP pipeline via WebApplicationFactory (in-memory store)
///   Category=Flaky       known-intermittent; excluded from the merge gate, run in a
///                        separate non-blocking CI job and tracked in docs/TESTING.md.
///                        Tag a test flaky ONLY with an issue link in a comment.
/// </summary>
public sealed class HcmFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseEnvironment("Testing"); // no demo seed, no rate limiting
}

public abstract class IntegrationBase : IClassFixture<HcmFactory>
{
    protected readonly HttpClient Client;
    private string? _token;
    private string? _slug;
    private readonly SemaphoreSlim _gate = new(1, 1);

    protected IntegrationBase(HcmFactory factory) => Client = factory.CreateClient();

    /// <summary>One fresh tenant per test class; tests use unique codes inside it.</summary>
    protected async Task<string> AdminToken()
    {
        if (_token is not null) return _token;
        await _gate.WaitAsync();
        try
        {
            if (_token is not null) return _token;
            var name = $"TestCo {Guid.NewGuid():N}";
            var res = await Client.PostAsJsonAsync("/api/v1/tenants/signup",
                new { companyName = name, adminName = "Admin", email = "admin@test.example", password = "Password@123" });
            res.EnsureSuccessStatusCode();
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            _token = json.GetProperty("token").GetString()!;
            _slug = json.GetProperty("tenant").GetProperty("slug").GetString()!;
            return _token;
        }
        finally { _gate.Release(); }
    }

    protected string Slug => _slug ?? throw new InvalidOperationException("Call AdminToken first.");
    protected static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    protected async Task<HttpResponseMessage> Send(HttpMethod method, string url, object? body = null, string? token = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? await AdminToken());
        if (body is not null) req.Content = JsonContent.Create(body);
        return await Client.SendAsync(req);
    }

    protected async Task<JsonElement> Json(HttpResponseMessage res)
    {
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    protected async Task<string> CreateEmployee(string code, string department = "Engineering", string? manager = null)
    {
        var res = await Send(HttpMethod.Post, "/api/v1/employees", new
        {
            employeeCode = code, fullName = $"Emp {code}", email = $"{code.ToLowerInvariant()}@test.example",
            department, designation = "Engineer", joiningDate = "2026-01-05",
            phone = "9999999999", location = "Coimbatore", managerEmployeeCode = manager, grade = "L3",
        });
        var json = await Json(res);
        return json.GetProperty("id").GetString()!;
    }
}
