using Hcm.Domain;

namespace Hcm.Application;

public sealed class TenantOnboardingService(ITenantStore tenants, IUserStore users, IAuditStore audit, IPasswordHasher hasher)
{
    public async Task<(Tenant Tenant, User Admin)> Signup(string companyName, string adminName, string email, string password)
    {
        var slug = Slug.From(companyName);
        if (await tenants.FindTenantBySlug(slug) is not null)
            throw Rule.Conflict("A workspace with this company name already exists. Try signing in.");

        var tenant = new Tenant(Guid.NewGuid(), companyName.Trim(), slug, "Trial", DateTimeOffset.UtcNow);
        var admin = new User(Guid.NewGuid(), tenant.Id, adminName.Trim(), email.Trim().ToLowerInvariant(),
            hasher.Hash(password), [Roles.TenantAdmin], DateTimeOffset.UtcNow);
        await tenants.AddTenant(tenant);
        await users.AddUser(admin);
        await audit.AddAudit(Actor.For(admin).Audit("tenant.created", "Tenant", tenant.Id.ToString(), $"{tenant.Name} workspace created"));
        return (tenant, admin);
    }
}

public enum SignInOutcome { Success, Rejected, CodeRequired, Locked }
public sealed record SignInResult(SignInOutcome Outcome, Tenant? Tenant = null, User? User = null);

public sealed class AuthService(ITenantStore tenants, IUserStore users, IAuditStore audit, IPasswordHasher hasher, ISecretBox secrets)
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan TrustTime = TimeSpan.FromDays(30);
    private const string BackupCodeAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    // Checked when the account does not exist, so a missing account takes as long as a wrong password.
    private readonly Lazy<string> _decoyHash = new(() => hasher.Hash(SecureToken.New()));

    /// <summary>Sign-in is scoped to a workspace: the same email in another workspace is a different account.</summary>
    public async Task<SignInResult> SignIn(string tenantSlug, string email, string password, string? code = null, string? deviceToken = null)
    {
        var tenant = await tenants.FindTenantBySlug(tenantSlug.Trim().ToLowerInvariant());
        var user = tenant is { IsActive: true } ? await users.FindUser(tenant.Id, email.Trim().ToLowerInvariant()) : null;
        if (user is null)
        {
            hasher.Verify(password, _decoyHash.Value);
            return new(SignInOutcome.Rejected);
        }
        if (user.LockedUntil > DateTimeOffset.UtcNow) return new(SignInOutcome.Locked);
        if (user.Status != UserStatus.Active || !hasher.Verify(password, user.PasswordHash))
            return await Fail(user, "Wrong password");

        if (user.MfaEnabled && !await IsTrustedDevice(user, deviceToken))
        {
            if (string.IsNullOrWhiteSpace(code)) return new(SignInOutcome.CodeRequired);
            var checkedUser = CheckCode(user, code);
            if (checkedUser is null)
            {
                var failed = await Fail(user, "Wrong sign-in code");
                return failed.Outcome == SignInOutcome.Locked ? failed : new(SignInOutcome.CodeRequired);
            }
            user = checkedUser;
        }

        if (user.FailedSignIns > 0)
            await audit.AddAudit(Actor.For(user).Audit("auth.recovered", "User", user.Id.ToString(),
                user.FailedSignIns == 1 ? "1 failed sign-in" : $"{user.FailedSignIns} failed sign-ins", "Then signed in"));
        user = user with { FailedSignIns = 0, LockedUntil = null, LastSeenAt = DateTimeOffset.UtcNow };
        await users.UpdateUser(user);
        return new(SignInOutcome.Success, tenant, user);
    }

    private async Task<SignInResult> Fail(User user, string reason)
    {
        var failures = user.FailedSignIns + 1;
        var locked = failures >= MaxFailures;
        await users.UpdateUser(user with
        {
            FailedSignIns = locked ? 0 : failures,
            LockedUntil = locked ? DateTimeOffset.UtcNow + LockTime : null,
        });
        if (locked)
            await audit.AddAudit(Actor.For(user).Audit("auth.locked", "User", user.Id.ToString(),
                $"Sign-in locked for {user.FullName}", $"{MaxFailures} failed tries. Last: {reason.ToLowerInvariant()}"));
        return new(locked ? SignInOutcome.Locked : SignInOutcome.Rejected);
    }

    /// <summary>Accepts an authenticator code or a backup code. Each works once. Returns the user to save, or null.</summary>
    public User? CheckCode(User user, string code)
    {
        code = code.Replace(" ", "").Replace("-", "").ToLowerInvariant();
        if (user.TotpSecret is { } secret && Totp.MatchStep(secrets.Unprotect(secret), code) is { } step)
            return step > user.LastTotpStep ? user with { LastTotpStep = step } : null;
        var hash = SecureToken.Hash(code);
        return user.BackupCodeHashes.Contains(hash)
            ? user with { BackupCodeHashes = user.BackupCodeHashes.Where(h => h != hash).ToList() } : null;
    }

    private async Task<bool> IsTrustedDevice(User user, string? deviceToken)
    {
        if (string.IsNullOrWhiteSpace(deviceToken)) return false;
        var token = await users.FindAccountToken(SecureToken.Hash(deviceToken));
        return token is { UsedAt: null, Purpose: AccountTokenPurpose.TrustedDevice }
            && token.UserId == user.Id && token.TenantId == user.TenantId && token.ExpiresAt > DateTimeOffset.UtcNow;
    }

    public async Task<string> TrustDevice(User user) => await IssueAccountToken(user, AccountTokenPurpose.TrustedDevice, TrustTime);

    public async Task<string> IssueAccountToken(User user, string purpose, TimeSpan validFor)
    {
        var raw = SecureToken.New();
        await users.SaveAccountToken(new AccountToken(Guid.NewGuid(), user.TenantId, user.Id, purpose,
            SecureToken.Hash(raw), DateTimeOffset.UtcNow + validFor));
        return raw;
    }

    /// <summary>Uses up a single-use link and returns the person it was for.</summary>
    public async Task<User?> RedeemAccountToken(string raw, string purpose)
    {
        var token = await users.FindAccountToken(SecureToken.Hash(raw));
        if (token is null || token.Purpose != purpose || token.UsedAt is not null || token.ExpiresAt < DateTimeOffset.UtcNow) return null;
        var user = await users.FindUserById(token.TenantId, token.UserId);
        if (user is null || user.Status == UserStatus.Disabled) return null;
        await users.SaveAccountToken(token with { UsedAt = DateTimeOffset.UtcNow });
        return user;
    }

    /// <summary>Starts enrolment. Two-step sign-in stays exactly as it is until ConfirmMfa succeeds.</summary>
    public async Task<string> StartMfa(User user)
    {
        var secret = Totp.NewSecret();
        await users.UpdateUser(user with { PendingTotpSecret = secrets.Protect(secret) });
        return secret;
    }

    /// <summary>Turns two-step sign-in on and returns the backup codes, or null when the code is wrong.</summary>
    public async Task<IReadOnlyList<string>?> ConfirmMfa(User user, string code)
    {
        if (user.PendingTotpSecret is null) return null;
        if (Totp.MatchStep(secrets.Unprotect(user.PendingTotpSecret), code.Replace(" ", "")) is not { } step) return null;
        var codes = Enumerable.Range(0, 8).Select(_ => new string(
            System.Security.Cryptography.RandomNumberGenerator.GetItems<char>(BackupCodeAlphabet, 10))).ToList();
        await users.UpdateUser(user with
        {
            TotpSecret = user.PendingTotpSecret, PendingTotpSecret = null, MfaEnabled = true, LastTotpStep = step,
            BackupCodeHashes = codes.Select(SecureToken.Hash).ToList(),
        });
        return codes.Select(c => $"{c[..5]}-{c[5..]}").ToList();
    }

    public async Task RevokeSessions(User user, string? exceptTokenHash = null)
    {
        foreach (var t in await users.ListRefreshTokens(user.TenantId, user.Id))
            if (!t.Revoked && t.TokenHash != exceptTokenHash)
                await users.SaveRefreshToken(t with { Revoked = true });
    }
}
