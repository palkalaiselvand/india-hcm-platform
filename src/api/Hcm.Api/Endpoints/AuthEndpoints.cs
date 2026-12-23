using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record SignupRequest(string? CompanyName, string? AdminName, string? Email, string? Password, string? PlanId = null);
public sealed record LoginRequest(string? TenantSlug, string? Email, string? Password, string? MfaCode = null, string? DeviceToken = null, bool TrustDevice = false);
public sealed record RefreshRequest(string? RefreshToken);
public sealed record ForgotRequest(string? TenantSlug, string? Email);
public sealed record LinkRequest(string? Token, string? Password);

/// <summary>Creating a workspace and signing in. Everything here is reachable without a token.</summary>
public static class AuthEndpoints
{
    public static void MapHealth(this WebApplication app)
    {
        app.MapGet("/health", () => new { status = "ok", service = "india-hcm-api" }).AllowAnonymous();
        app.MapGet("/health/ready", async (ITenantStore tenants, ILogger<Program> log) =>
        {
            try { await tenants.Ping(); return Results.Ok(new { status = "ready" }); }
            catch (Exception e) { log.LogError(e, "Readiness check failed"); return Results.Json(new { status = "not-ready" }, statusCode: 503); }
        }).AllowAnonymous();
    }

    public static void MapAuth(this RouteGroupBuilder api)
    {
        var open = api.MapGroup("").AllowAnonymous().RequireRateLimiting(Setup.AuthLimit);
        // Every open tab calls these, and a long random token can't be guessed, so only the general limit applies.
        var renew = api.MapGroup("").AllowAnonymous();
        open.MapPost("/tenants/signup", async (SignupRequest body, HttpContext http, TenantOnboardingService onboarding, IPlatformStore platform, Sessions sessions) =>
        {
            var checks = new Checks().Required(body.CompanyName, "companyName", "Enter your company name.", 120)
                .Required(body.AdminName, "adminName", "Enter your name.", 120).Email(body.Email);
            var plan = PricingPlans.Find(body.PlanId);
            checks.That(body.PlanId is null || plan is not null, "planId", "Choose one of the plans shown.");
            UserService.CheckPassword(checks, body.Password).ThrowIfFailed();
            var (tenant, admin) = await onboarding.Signup(body.CompanyName!, body.AdminName!, body.Email!, body.Password!);
            // The choice is kept for the end of the trial. Nothing is invoiced until the owner starts the plan from Billing.
            if (plan is not null) await platform.SaveSubscription(new Subscription(Guid.NewGuid(), tenant.Id, plan.Id, 1, "Trial", IndiaTime.Today().AddMonths(1)));
            return Results.Created($"/api/v1/tenants/{tenant.Slug}", await sessions.Start(tenant, admin, http));
        });

        open.MapPost("/auth/login", async (LoginRequest body, HttpContext http, AuthService auth, Sessions sessions) =>
        {
            var result = await auth.SignIn(body.TenantSlug ?? "", body.Email ?? "", body.Password ?? "", body.MfaCode, body.DeviceToken);
            return result.Outcome switch
            {
                SignInOutcome.Success => Results.Ok(await sessions.Start(result.Tenant!, result.User!, http,
                    body.TrustDevice && result.User!.MfaEnabled ? await auth.TrustDevice(result.User) : null)),
                SignInOutcome.CodeRequired => Results.Json(new
                {
                    error = string.IsNullOrWhiteSpace(body.MfaCode) ? "Enter the 6-digit code from your authenticator app." : "That code didn’t work. Check the app for a new one.",
                    mfaRequired = true,
                }, statusCode: 401),
                SignInOutcome.Locked => Reply.Error(429, "Too many wrong tries. Wait 15 minutes, or reset your password."),
                // The same answer for an unknown workspace, person or password, so nobody can find out who has an account.
                _ => Reply.Error(401, "That workspace, email or password isn’t right."),
            };
        });

        renew.MapPost("/auth/refresh", async (RefreshRequest body, IUserStore users, ITenantStore tenants, Sessions sessions) =>
        {
            var session = await users.FindRefreshToken(SecureToken.Hash(body.RefreshToken ?? ""));
            var user = session is null || session.ExpiresAt < DateTimeOffset.UtcNow ? null : await users.FindUserById(session.TenantId, session.UserId);
            var tenant = user is { Status: UserStatus.Active } ? await tenants.FindTenant(user.TenantId) : null;
            return tenant is { IsActive: true } ? Results.Ok(await sessions.Renew(tenant, user!, session!)) : Reply.Error(401, "Your session has ended. Sign in again.");
        });

        renew.MapPost("/auth/logout", async (RefreshRequest body, IUserStore users) =>
        {
            if (await users.FindRefreshToken(SecureToken.Hash(body.RefreshToken ?? "")) is { } session) await users.SaveRefreshToken(session with { Revoked = true });
            return Results.Ok(new { signedOut = true });
        });

        renew.MapGet("/auth/options", (SsoClient sso, IEmailSender email) => new { ssoEnabled = sso.IsConfigured, emailEnabled = email.IsConfigured });

        open.MapPost("/auth/forgot", async (ForgotRequest body, ITenantStore tenants, IUserStore users, AuthService auth, IEmailSender email, Links links, ILogger<Program> log) =>
        {
            if (!email.IsConfigured) return Reply.Error(501, "Email isn’t set up on this server. Ask your workspace owner for a reset link.");
            var tenant = await tenants.FindTenantBySlug((body.TenantSlug ?? "").Trim().ToLowerInvariant());
            var user = tenant is { IsActive: true } ? await users.FindUser(tenant.Id, (body.Email ?? "").Trim().ToLowerInvariant()) : null;
            if (user is { Status: UserStatus.Active })
                // Not awaited: waiting only when the account exists would give that away.
                _ = SendReset(user, auth, email, links, log);
            return Results.Ok(new { sent = true });
        });

        // What an invitation or reset link is for, so the page can greet the person. Does not use the link up.
        open.MapPost("/auth/link", async (LinkRequest body, IUserStore users, ITenantStore tenants) =>
        {
            var token = await users.FindAccountToken(SecureToken.Hash(body.Token ?? ""));
            var valid = token is { UsedAt: null } && token.ExpiresAt > DateTimeOffset.UtcNow && token.Purpose is AccountTokenPurpose.Invite or AccountTokenPurpose.PasswordReset;
            var user = valid ? await users.FindUserById(token!.TenantId, token.UserId) : null;
            var tenant = user is null or { Status: UserStatus.Disabled } ? null : await tenants.FindTenant(user.TenantId);
            return tenant is null ? Reply.Error(404, LinkExpired)
                : Results.Ok(new { purpose = token!.Purpose, fullName = user!.FullName, email = user.Email, tenant = tenant.Name, tenantSlug = tenant.Slug });
        });
        open.MapPost("/auth/accept-invite", (LinkRequest body, HttpContext http, UserService service, ITenantStore tenants, Sessions sessions) =>
            UseLink(body, AccountTokenPurpose.Invite, http, service, tenants, sessions));
        open.MapPost("/auth/reset", (LinkRequest body, HttpContext http, UserService service, ITenantStore tenants, Sessions sessions) =>
            UseLink(body, AccountTokenPurpose.PasswordReset, http, service, tenants, sessions));

        MapSso(open);
    }

    private const string LinkExpired = "This link has expired or was already used. Ask for a new one.";

    private static async Task<IResult> UseLink(LinkRequest body, string purpose, HttpContext http, UserService service, ITenantStore tenants, Sessions sessions)
    {
        if (await service.SetPassword(body.Token, body.Password, purpose) is not { } user) return Reply.Error(404, LinkExpired);
        var tenant = (await tenants.FindTenant(user.TenantId))!;
        // A reset link replaces the password, not the second step, so the person still signs in with their code.
        return user.MfaEnabled ? Results.Ok(new { signIn = true, tenant = new { slug = tenant.Slug } }) : Results.Ok(await sessions.Start(tenant, user, http));
    }

    private static async Task SendReset(User user, AuthService auth, IEmailSender email, Links links, ILogger log)
    {
        try
        {
            var token = await auth.IssueAccountToken(user, AccountTokenPurpose.PasswordReset, UserService.ResetTime);
            await email.Send(user.Email, "Reset your India HCM password", $"Hello {user.FullName},\n\nOpen this link within 30 minutes to choose a new password:\n{links.Reset(token)}\n\nIf you didn’t ask for this, you can ignore this email.");
        }
        catch (Exception e) { log.LogError(e, "A password reset email could not be sent to user {UserId}", user.Id); }
    }

    private static void MapSso(RouteGroupBuilder open)
    {
        const string cookie = "sso_state";
        open.MapGet("/auth/sso/{tenantSlug}/login", async (string tenantSlug, HttpContext http, SsoClient sso, ITenantStore tenants, CancellationToken ct) =>
        {
            if (!sso.IsConfigured) return Reply.Error(501, "Company sign-in isn’t set up on this server.");
            if (await tenants.FindTenantBySlug(tenantSlug) is not { } tenant) return Reply.Error(404, "We couldn’t find that workspace.");
            var (state, nonce) = SsoClient.NewState();
            http.Response.Cookies.Append(cookie, $"{tenant.Slug}:{state}:{nonce}", new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromMinutes(10) });
            return Results.Redirect(await sso.AuthorizeUrl(state, nonce, ct));
        });
        open.MapGet("/auth/sso/callback", async (string? code, string? state, HttpContext http, SsoClient sso, ITenantStore tenants, IUserStore users, AuthService auth, Links links, CancellationToken ct) =>
        {
            if (!sso.IsConfigured) return Reply.Error(501, "Company sign-in isn’t set up on this server.");
            var saved = (http.Request.Cookies[cookie] ?? "").Split(':');
            http.Response.Cookies.Delete(cookie);
            if (saved.Length != 3 || state is null || saved[1] != state || string.IsNullOrEmpty(code)) return Results.Redirect(links.SsoFailed("The sign-in took too long. Try again."));
            var tenant = await tenants.FindTenantBySlug(saved[0]);
            var email = await sso.VerifiedEmail(code, saved[2], ct);
            var user = tenant is { IsActive: true } && email is not null ? await users.FindUser(tenant.Id, email) : null;
            if (user is null or { Status: UserStatus.Disabled }) return Results.Redirect(links.SsoFailed("Your company account doesn’t have access to this workspace."));
            // The browser gets a one-minute, single-use token, not the real one, so nothing lasting stays in its history.
            return Results.Redirect(links.SsoReturn(await auth.IssueAccountToken(user, AccountTokenPurpose.SsoSignIn, TimeSpan.FromMinutes(1))));
        });
        open.MapPost("/auth/sso/exchange", async (LinkRequest body, HttpContext http, AuthService auth, IUserStore users, ITenantStore tenants, Sessions sessions) =>
        {
            if (await auth.RedeemAccountToken(body.Token ?? "", AccountTokenPurpose.SsoSignIn) is not { } user) return Reply.Error(401, "The sign-in took too long. Try again.");
            user = user with { Status = UserStatus.Active, LastSeenAt = DateTimeOffset.UtcNow };
            await users.UpdateUser(user);
            return Results.Ok(await sessions.Start((await tenants.FindTenant(user.TenantId))!, user, http));
        });
    }
}

/// <summary>Signed-in devices. One row each: renewing a session replaces its token, so an old one stops working.</summary>
public sealed class Sessions(IUserStore users, ITenantStore tenants, ITokenService tokens, Notifier notifier)
{
    private static readonly TimeSpan SessionTime = TimeSpan.FromDays(14);

    public async Task<object> Start(Tenant tenant, User user, HttpContext http, string? deviceToken = null)
    {
        var now = DateTimeOffset.UtcNow;
        var device = DeviceName(http.Request.Headers.UserAgent.ToString());
        var known = await users.ListRefreshTokens(user.TenantId, user.Id);
        var raw = SecureToken.New();
        await users.SaveRefreshToken(new RefreshToken(Guid.NewGuid(), user.TenantId, user.Id, SecureToken.Hash(raw), now + SessionTime) { Device = device, SignedInAt = now, LastUsedAt = now });
        var settings = await tenants.GetSettings(user.TenantId);
        if (settings.EmailNewDevices && known.Count > 0 && known.All(k => k.Device != device))
            await notifier.Tell(user.TenantId, user.Email, $"New sign-in on {device}", $"Someone signed in to your account on {device}, {IndiaTime.Today():d MMMM}. If this wasn’t you, change your password.");
        return Response(tenant, user, settings, raw, deviceToken);
    }

    public async Task<object> Renew(Tenant tenant, User user, RefreshToken session)
    {
        var raw = SecureToken.New(); var now = DateTimeOffset.UtcNow;
        await users.SaveRefreshToken(session with { TokenHash = SecureToken.Hash(raw), LastUsedAt = now, ExpiresAt = now + SessionTime });
        await users.UpdateUser(user with { LastSeenAt = now });
        return Response(tenant, user, await tenants.GetSettings(user.TenantId), raw, null);
    }

    private object Response(Tenant tenant, User user, TenantSettings settings, string refreshToken, string? deviceToken) => new
    {
        token = tokens.Issue(user, tenant), refreshToken, deviceToken,
        tenant = new { id = tenant.Id, name = tenant.Name, slug = tenant.Slug, plan = tenant.Plan },
        user = new { id = user.Id, name = user.FullName, email = user.Email, roles = user.Roles },
        mfaSetupRequired = !user.MfaEnabled && settings.RequiresMfa(user.Roles),
    };

    public static string DeviceName(string agent)
    {
        var browser = agent.Contains("Edg/") ? "Edge" : agent.Contains("OPR/") ? "Opera" : agent.Contains("Firefox/") ? "Firefox"
            : agent.Contains("Chrome/") || agent.Contains("CriOS/") ? "Chrome" : agent.Contains("Safari/") ? "Safari" : "";
        var system = agent.Contains("Android") ? "Android" : agent.Contains("iPhone") ? "iPhone" : agent.Contains("iPad") ? "iPad"
            : agent.Contains("Windows") ? "Windows" : agent.Contains("Mac OS") ? "Mac" : agent.Contains("Linux") ? "Linux" : "";
        return browser == "" ? "Another app" : system == "" ? browser : $"{browser} on {system}";
    }
}
