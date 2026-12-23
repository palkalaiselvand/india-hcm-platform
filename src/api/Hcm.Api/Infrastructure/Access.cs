using System.Security.Claims;
using System.Text.Encodings.Web;
using Hcm.Application;
using Hcm.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Hcm.Api;

/// <summary>
/// Who may call what. Every endpoint needs a signed-in person unless it says AllowAnonymous, so a new
/// endpoint that forgets to ask for a permission is closed, not open.
/// </summary>
public static class Access
{
    public const string Scheme = "Bearer";
    /// <summary>Signed in, even if two-step sign-in still has to be set up. Only for the screens that set it up.</summary>
    public const string SignedIn = "signed-in";
    private const string PermissionClaim = "permission";
    private const string ReadyClaim = "ready";
    private const string ActorItem = "actor";

    public static IServiceCollection AddAccess(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, BearerHandler>(Scheme, null);
        var ready = new AuthorizationPolicyBuilder(Scheme).RequireAuthenticatedUser().RequireClaim(ReadyClaim).Build();
        services.AddAuthorizationBuilder().SetDefaultPolicy(ready).SetFallbackPolicy(ready)
            .AddPolicy(SignedIn, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());
        // Handlers take the signed-in person as a parameter: (Actor me, ...).
        services.AddScoped(sp => sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.Items[ActorItem] as Actor
            ?? throw new InvalidOperationException("This endpoint allows anonymous calls, so it has no Actor."));
        return services;
    }

    /// <summary>Closes an endpoint, or a whole group, to people without one of these permissions.</summary>
    public static T Needs<T>(this T builder, params string[] anyOf) where T : IEndpointConventionBuilder =>
        builder.RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser().RequireClaim(ReadyClaim).RequireClaim(PermissionClaim, anyOf));

    private sealed class BearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
        ITokenService tokens, IUserStore users, ITenantStore tenants) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
            if (tokens.Validate(header["Bearer ".Length..].Trim()) is not { } token) return AuthenticateResult.Fail("Invalid or expired token.");
            // Roles come from the store, so a removed or changed user loses access on the next request.
            var user = await users.FindUserById(token.TenantId, token.UserId);
            if (user is not { Status: UserStatus.Active }) return AuthenticateResult.Fail("This account is no longer active.");
            Context.Items[ActorItem] = Actor.For(user);
            var identity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, user.Id.ToString())], Scheme.Name);
            if (user.MfaEnabled || !(await tenants.GetSettings(user.TenantId)).RequiresMfa(user.Roles))
            {
                identity.AddClaim(new(ReadyClaim, "true"));
                identity.AddClaims(Roles.PermissionsFor(user.Roles).Select(p => new Claim(PermissionClaim, p)));
            }
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers.WWWAuthenticate = Access.Scheme;
            return Response.WriteAsJsonAsync(new { error = "Sign in to continue." });
        }

        protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return Context.User.HasClaim(c => c.Type == ReadyClaim)
                ? Response.WriteAsJsonAsync(new { error = "Your role doesn’t include this. Ask your workspace owner if you need it." })
                : Response.WriteAsJsonAsync(new { error = "Set up two-step sign-in to continue.", mfaSetupRequired = true });
        }
    }
}
