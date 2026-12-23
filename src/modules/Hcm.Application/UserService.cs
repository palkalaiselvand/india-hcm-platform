using Hcm.Domain;

namespace Hcm.Application;

/// <summary>Inviting people to sign in, changing what they can do, and taking access away.</summary>
public sealed class UserService(IUserStore users, IPeopleStore people, IAuditStore audit, IPasswordHasher hasher, AuthService auth)
{
    public static readonly TimeSpan InviteTime = TimeSpan.FromDays(7);
    public static readonly TimeSpan ResetTime = TimeSpan.FromMinutes(30);

    public static string RoleLabel(string role) => role switch
    {
        Roles.TenantAdmin => "Workspace owner", Roles.HrAdmin => "HR admin", Roles.PayrollAdmin => "Payroll admin",
        Roles.Manager => "Manager", Roles.Auditor => "Auditor, read only", _ => "Employee",
    };

    public static Checks CheckPassword(Checks checks, string? password) =>
        checks.That(password is { Length: >= 10 }, "password", "Use at least 10 characters.").That((password?.Length ?? 0) <= 200, "password", "Keep this under 200 characters.");

    /// <summary>Creates an account that works once the person opens the link and sets a password.</summary>
    public async Task<(User User, string Token)> Invite(Actor me, string? fullName, string? email, string? role, string? employeeCode)
    {
        role ??= Roles.Employee;
        var checks = new Checks().Required(fullName, "fullName", "Enter their name.").Email(email).OneOf(role, Roles.All, "role", "Role");
        checks.That(role != Roles.Employee || !string.IsNullOrWhiteSpace(employeeCode), "employeeCode", "Choose which person this sign-in is for.").ThrowIfFailed();
        // HR may give people access to their own record. Any wider role is the owner's decision.
        if (role != Roles.Employee && !me.Can(Permissions.TenantAdmin)) throw Rule.Forbidden("Only a workspace owner can give this role.");
        email = email!.Trim().ToLowerInvariant();
        var code = await CheckEmployee(me.TenantId, employeeCode, null);
        var existing = await users.FindUser(me.TenantId, email);
        if (existing is not null && existing.Status != UserStatus.Invited) throw Rule.Conflict("Someone in this workspace already signs in with this email address.");
        if (existing is not null && !me.Can(Permissions.TenantAdmin) && !existing.Roles.SequenceEqual([Roles.Employee])) throw Rule.Forbidden("Only a workspace owner can invite this person again.");
        var user = new User(existing?.Id ?? Guid.NewGuid(), me.TenantId, fullName!.Trim(), email, hasher.Hash(SecureToken.New()), [role],
            existing?.CreatedAt ?? DateTimeOffset.UtcNow, code) { Status = UserStatus.Invited };
        if (existing is null) await users.AddUser(user); else await users.UpdateUser(user);
        await audit.AddAudit(me.Audit("user.invited", "User", user.Id.ToString(), $"{user.FullName} invited", RoleLabel(role)));
        return (user, await auth.IssueAccountToken(user, AccountTokenPurpose.Invite, InviteTime));
    }

    private async Task<string?> CheckEmployee(Guid tenantId, string? employeeCode, Guid? exceptUser)
    {
        if (string.IsNullOrWhiteSpace(employeeCode)) return null;
        var person = await people.FindEmployeeByCode(tenantId, employeeCode.Trim()) ?? throw Rule.NotFound("We couldn’t find that person.");
        if ((await users.ListUsers(tenantId)).Any(u => u.Id != exceptUser && u.Status != UserStatus.Invited && person.EmployeeCode.Equals(u.EmployeeCode, StringComparison.OrdinalIgnoreCase)))
            throw Rule.Conflict($"{person.FullName} already has a sign-in.");
        return person.EmployeeCode;
    }

    private async Task<User> Find(Actor me, Guid id) => await users.FindUserById(me.TenantId, id) ?? throw Rule.NotFound();

    private async Task MustKeepAnOwner(User changing)
    {
        if (!changing.Roles.Contains(Roles.TenantAdmin) || changing.Status != UserStatus.Active) return;
        if (!(await users.ListUsers(changing.TenantId)).Any(u => u.Id != changing.Id && u.Status == UserStatus.Active && u.Roles.Contains(Roles.TenantAdmin)))
            throw Rule.Conflict("This is the only workspace owner. Make someone else an owner first.");
    }

    public async Task<User> ChangeRole(Actor me, Guid id, string? role)
    {
        new Checks().OneOf(role, Roles.All, "role", "Role").ThrowIfFailed();
        var user = await Find(me, id);
        if (user.Id == me.UserId) throw Rule.Forbidden("Another workspace owner has to change your role.");
        if (role != Roles.TenantAdmin) await MustKeepAnOwner(user);
        var updated = user with { Roles = [role!] };
        await users.UpdateUser(updated);
        await audit.AddAudit(me.Audit("user.role", "User", id.ToString(), $"Role changed for {user.FullName}", $"{string.Join(", ", user.Roles.Select(RoleLabel))} to {RoleLabel(role!)}"));
        return updated;
    }

    public async Task<User> SetActive(Actor me, Guid id, bool active)
    {
        var user = await Find(me, id);
        if (user.Id == me.UserId) throw Rule.Forbidden("You can’t remove your own access.");
        if (!active) await MustKeepAnOwner(user);
        if (active && user.Status == UserStatus.Invited) throw Rule.Conflict("This person hasn’t accepted their invitation yet.");
        var updated = user with { Status = active ? UserStatus.Active : UserStatus.Disabled };
        await users.UpdateUser(updated);
        if (!active) await auth.RevokeSessions(updated);
        await audit.AddAudit(me.Audit(active ? "user.enabled" : "user.disabled", "User", id.ToString(), $"Access {(active ? "given back to" : "removed for")} {user.FullName}"));
        return updated;
    }

    /// <summary>A new link for someone who lost theirs: the invitation again, or a password reset.</summary>
    public async Task<(User User, string Token, string Purpose)> NewLink(Actor me, Guid id)
    {
        var user = await Find(me, id);
        if (user.Status == UserStatus.Disabled) throw Rule.Conflict("Give this person access again first.");
        var purpose = user.Status == UserStatus.Invited ? AccountTokenPurpose.Invite : AccountTokenPurpose.PasswordReset;
        await audit.AddAudit(me.Audit("user.link", "User", id.ToString(), purpose == AccountTokenPurpose.Invite ? $"{user.FullName} invited again" : $"Password reset link made for {user.FullName}"));
        return (user, await auth.IssueAccountToken(user, purpose, purpose == AccountTokenPurpose.Invite ? InviteTime : ResetTime), purpose);
    }

    /// <summary>For someone who lost their phone and their backup codes.</summary>
    public async Task<User> ResetMfa(Actor me, Guid id)
    {
        var user = await Find(me, id);
        if (user.Id == me.UserId) throw Rule.Forbidden("Turn off your own two-step sign-in from your profile.");
        var updated = user with { MfaEnabled = false, TotpSecret = null, PendingTotpSecret = null, BackupCodeHashes = [], LastTotpStep = 0 };
        await users.UpdateUser(updated);
        await auth.RevokeSessions(updated);
        await audit.AddAudit(me.Audit("mfa.reset", "User", id.ToString(), $"Two-step sign-in turned off for {user.FullName}"));
        return updated;
    }

    /// <summary>Sets the password from an invitation or reset link, and signs every other device out.</summary>
    public async Task<User?> SetPassword(string? token, string? password, string purpose)
    {
        CheckPassword(new Checks(), password).ThrowIfFailed();
        if (await auth.RedeemAccountToken(token ?? "", purpose) is not { } user) return null;
        var updated = user with { PasswordHash = hasher.Hash(password!), Status = UserStatus.Active, FailedSignIns = 0, LockedUntil = null };
        await users.UpdateUser(updated);
        await auth.RevokeSessions(updated);
        await audit.AddAudit(Actor.For(updated).Audit(purpose == AccountTokenPurpose.Invite ? "user.joined" : "auth.reset", "User", user.Id.ToString(),
            purpose == AccountTokenPurpose.Invite ? $"{user.FullName} accepted the invitation" : $"{user.FullName} reset their password"));
        return updated;
    }
}
