using Hcm.Application;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Hcm.Api;

/// <summary>OpenID Connect sign-in with an authorization code. Needs Sso:Authority, ClientId, ClientSecret and RedirectUri.</summary>
public sealed class SsoClient(IConfiguration config, IHttpClientFactory http)
{
    private ConfigurationManager<OpenIdConnectConfiguration>? _discovery;
    private string Authority => config["Sso:Authority"]!.TrimEnd('/');
    public bool IsConfigured => new[] { "Authority", "ClientId", "ClientSecret", "RedirectUri" }.All(k => !string.IsNullOrWhiteSpace(config[$"Sso:{k}"]));

    private Task<OpenIdConnectConfiguration> Discover(CancellationToken ct) =>
        (_discovery ??= new($"{Authority}/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever())).GetConfigurationAsync(ct);

    public async Task<string> AuthorizeUrl(string state, string nonce, CancellationToken ct)
    {
        var endpoint = (await Discover(ct)).AuthorizationEndpoint;
        return $"{endpoint}{(endpoint.Contains('?') ? '&' : '?')}response_type=code&client_id={Uri.EscapeDataString(config["Sso:ClientId"]!)}" +
            $"&redirect_uri={Uri.EscapeDataString(config["Sso:RedirectUri"]!)}&scope=openid%20email%20profile&state={state}&nonce={nonce}";
    }

    /// <summary>The verified email address of the person who signed in, or null when the provider's answer cannot be trusted.</summary>
    public async Task<string?> VerifiedEmail(string code, string nonce, CancellationToken ct)
    {
        var oidc = await Discover(ct);
        using var client = http.CreateClient("sso");
        using var response = await client.PostAsync(oidc.TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = config["Sso:RedirectUri"]!,
            ["client_id"] = config["Sso:ClientId"]!, ["client_secret"] = config["Sso:ClientSecret"]!,
        }), ct);
        if (!response.IsSuccessStatusCode) return null;
        var token = (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct)).GetProperty("id_token").GetString();
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = oidc.Issuer, ValidAudience = config["Sso:ClientId"], IssuerSigningKeys = oidc.SigningKeys, ValidateLifetime = true,
        });
        if (!result.IsValid || !result.Claims.TryGetValue("nonce", out var sent) || sent as string != nonce) return null;
        // An address the provider says it has not checked could belong to anyone.
        if (result.Claims.TryGetValue("email_verified", out var verified) && !string.Equals(verified.ToString(), "true", StringComparison.OrdinalIgnoreCase)) return null;
        return result.Claims.TryGetValue("email", out var email) ? (email as string)?.ToLowerInvariant() : null;
    }

    public static (string State, string Nonce) NewState() => (SecureToken.New(16), SecureToken.New(16));
}
