using System.Net;
using System.Net.Http.Json;
using Hcm.Application;

namespace Hcm.Tests;

/// <summary>Signing in, sessions, two-step sign-in and resets, over HTTP. Cross-tenant cases are in AccessTests.</summary>
[Trait("Category", "Integration")]
public class TenancyAndAuthTests(HcmFactory f) : IntegrationBase(f)
{
    private Task<HttpResponseMessage> Login(string password = Password, string? mfaCode = null, string? deviceToken = null, bool trustDevice = false, string? slug = null) =>
        Client.PostAsJsonAsync("/api/v1/auth/login", new { tenantSlug = slug ?? Slug, email = "admin@test.example", password, mfaCode, deviceToken, trustDevice });
    private static string CodeFor(string secret, int step = 0) => Totp.Code(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30 + step);

    [Fact]
    public async Task Health_And_Ready_And_SecurityHeaders()
    {
        var res = await Client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", res.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("no-store", res.Headers.CacheControl!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task Signup_ChecksEveryField_AndRefusesATakenName()
    {
        var bad = await Client.PostAsJsonAsync("/api/v1/tenants/signup", new { companyName = "", adminName = "A", email = "bad", password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var fields = (await bad.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("fields");
        Assert.True(fields.TryGetProperty("companyName", out _) && fields.TryGetProperty("email", out _) && fields.TryGetProperty("password", out _));
        await AdminToken();
        var taken = await Client.PostAsJsonAsync("/api/v1/tenants/signup", new { companyName = Slug.Replace('-', ' '), adminName = "A", email = "x@test.example", password = Password });
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        var me = await Get("/api/v1/me");
        Assert.Equal(Slug, me.GetProperty("tenantSlug").GetString());
        Assert.Contains("tenant.admin", me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
    }

    [Fact]
    public async Task Signup_KeepsTheChosenPlanAsATrial_WithoutAnInvoice()
    {
        object Body(string? plan) => new { companyName = $"Plan {Guid.NewGuid():N}", adminName = "A", email = "a@test.example", password = Password, planId = plan };
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.PostAsJsonAsync("/api/v1/tenants/signup", Body("gold"))).StatusCode);
        var signed = await Json(await Client.PostAsJsonAsync("/api/v1/tenants/signup", Body("growth")));
        var billing = await Get("/api/v1/billing/invoices", signed.GetProperty("token").GetString());
        Assert.Equal(("growth", "Trial"), (billing.GetProperty("subscription").GetProperty("planId").GetString(), billing.GetProperty("subscription").GetProperty("status").GetString()));
        Assert.Equal(0, billing.GetProperty("invoices").GetArrayLength());
    }

    [Fact]
    public async Task Login_IsScopedToTheWorkspace()
    {
        await AdminToken();
        var (_, other) = await Signup(email: "other@test.example");
        Assert.Equal(HttpStatusCode.OK, (await Login()).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(slug: other)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("Wrong-Horse-99")).StatusCode);
        var token = await AdminToken();
        await Fails(HttpStatusCode.Unauthorized, HttpMethod.Get, "/api/v1/employees", token: token[..^4] + "xxxx");
    }

    [Fact]
    public async Task Refresh_ReplacesTheToken_AndLogoutEndsTheSession()
    {
        await AdminToken();
        async Task<HttpResponseMessage> Refresh(string t) => await Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = t });
        var first = (await Json(await Login())).GetProperty("refreshToken").GetString()!;
        var second = (await Json(await Refresh(first))).GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(first)).StatusCode);
        await Client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = second });
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(second)).StatusCode);

        // Signing out everywhere else keeps this device and ends the others.
        var here = (await Json(await Login())).GetProperty("refreshToken").GetString()!;
        var there = (await Json(await Login())).GetProperty("refreshToken").GetString()!;
        var sessions = await Post("/api/v1/me/sessions/list", new { refreshToken = here });
        Assert.Single(sessions.EnumerateArray(), s => s.GetProperty("current").GetBoolean());
        await Post("/api/v1/me/sessions/revoke-others", new { refreshToken = here });
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Unauthorized), ((await Refresh(here)).StatusCode, (await Refresh(there)).StatusCode));
    }

    [Fact]
    public async Task Mfa_EnrolSignInBackupCodesTrustedDevice_AndNeverTurnsItselfOff()
    {
        await AdminToken();
        var secret = (await Post("/api/v1/me/mfa/enroll")).GetProperty("secret").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await Login()).StatusCode); // nothing changes until a code is confirmed
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/me/mfa/verify", new { code = "12345" });
        var enabled = await Post("/api/v1/me/mfa/verify", new { code = CodeFor(secret) });
        var backup = enabled.GetProperty("backupCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Equal(8, backup.Count);

        var asked = await Login();
        Assert.Equal(HttpStatusCode.Unauthorized, asked.StatusCode);
        Assert.True((await asked.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("mfaRequired").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(mfaCode: CodeFor(secret))).StatusCode); // that code was used to enrol
        Assert.Equal(HttpStatusCode.OK, (await Login(mfaCode: CodeFor(secret, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(mfaCode: backup[0])).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(mfaCode: backup[0])).StatusCode);        // each works once
        var device = (await Json(await Login(mfaCode: backup[1], trustDevice: true))).GetProperty("deviceToken").GetString();
        Assert.Equal(HttpStatusCode.OK, (await Login(deviceToken: device)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("Wrong-Horse-99", deviceToken: device)).StatusCode);

        // Enrolling again used to switch two-step sign-in off.
        await Fails(HttpStatusCode.Conflict, HttpMethod.Post, "/api/v1/me/mfa/enroll");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login()).StatusCode);
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/me/mfa/disable", new { password = "wrong", code = backup[2] });
        await Post("/api/v1/me/mfa/disable", new { password = Password, code = backup[2] });
        Assert.Equal(HttpStatusCode.OK, (await Login()).StatusCode);
    }

    [Fact]
    public async Task Mfa_RequiredForAdmins_AllowsOnlySettingItUp()
    {
        await Put("/api/v1/settings", new { mfaForAdmins = true });
        Assert.True((await Get("/api/v1/me")).GetProperty("mfaSetupRequired").GetBoolean());
        await Fails(HttpStatusCode.Forbidden, HttpMethod.Get, "/api/v1/employees");
        var secret = (await Post("/api/v1/me/mfa/enroll")).GetProperty("secret").GetString()!;
        await Post("/api/v1/me/mfa/verify", new { code = CodeFor(secret) });
        await Get("/api/v1/employees");
    }

    [Fact]
    public async Task ResetLink_ReplacesThePasswordOnce_AndEndsOldSessions()
    {
        await AdminToken();
        var session = (await Json(await Login())).GetProperty("refreshToken").GetString();
        var user = (await Get("/api/v1/users"))[0].GetProperty("id").GetString();
        var url = (await Post($"/api/v1/users/{user}/link")).GetProperty("link").GetProperty("url").GetString()!;
        Assert.Contains("/reset#token=", url);
        var token = url.Split("#token=")[1];
        await Json(await Client.PostAsJsonAsync("/api/v1/auth/reset", new { token, password = "New-Horse-2027" }));
        Assert.Equal(HttpStatusCode.NotFound, (await Client.PostAsJsonAsync("/api/v1/auth/reset", new { token, password = "New-Horse-2028" })).StatusCode);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), ((await Login()).StatusCode, (await Login("New-Horse-2027")).StatusCode));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = session })).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await Client.PostAsJsonAsync("/api/v1/auth/forgot", new { tenantSlug = Slug, email = "admin@test.example" })).StatusCode); // no SMTP here
        await Fails(HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/me/password", new { currentPassword = "wrong", password = Password });
        await Post("/api/v1/me/password", new { currentPassword = "New-Horse-2027", password = Password });
        Assert.Equal(HttpStatusCode.OK, (await Login()).StatusCode);
    }

    [Fact]
    public async Task Sso_Unconfigured_Returns501()
    {
        await AdminToken();
        Assert.Equal(HttpStatusCode.NotImplemented, (await Client.GetAsync($"/api/v1/auth/sso/{Slug}/login")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await Client.GetAsync("/api/v1/auth/sso/callback?code=x&state=y")).StatusCode);
        Assert.False((await Json(await Client.GetAsync("/api/v1/auth/options"))).GetProperty("ssoEnabled").GetBoolean());
    }
}
