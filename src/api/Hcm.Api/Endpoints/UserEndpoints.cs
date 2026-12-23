using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record InviteRequest(string? FullName, string? Email, string? Role, string? EmployeeCode);
public sealed record RoleRequest(string? Role);
public sealed record SettingsPatch(
    bool? SecondApproverForPayroll, bool? SecondApproverForBankChanges, bool? FlagSharedBankAccounts, bool? MfaForAdmins, bool? MfaForEveryone,
    bool? EmailNewDevices, bool? UnrecordedDaysAreUnpaid, string? CompanyName, string? LegalName, string? Pan, string? Tan, string? Gstin, string? PfCode, string? EsiCode,
    int? Payday, int? AttendanceLockDay, string? Weekend, string? BrandColour, string? DebitAccountNumber, string? DebitIfsc);

public static class UserEndpoints
{
    private static object View(User u) => new
    {
        u.Id, u.FullName, u.Email, role = u.Roles.FirstOrDefault() ?? Roles.Employee, roleLabel = string.Join(", ", u.Roles.Select(UserService.RoleLabel)),
        u.EmployeeCode, u.Status, u.MfaEnabled, u.LastSeenAt,
    };

    public static void MapUsers(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/users");
        group.MapGet("", async (Actor me, IUserStore users) => (await users.ListUsers(me.TenantId)).Select(View)).Needs(Permissions.TenantAdmin);
        // HR can invite employees to see their own record. UserService refuses any wider role from HR.
        group.MapPost("/invite", async (InviteRequest body, Actor me, UserService service, ITenantStore tenants, IEmailSender email, Links links, ILogger<Program> log) =>
        {
            var (user, token) = await service.Invite(me, body.FullName, body.Email, body.Role, body.EmployeeCode);
            return Results.Ok(new { user = View(user), link = await Deliver(user, AccountTokenPurpose.Invite, token, me, tenants, email, links, log) });
        }).Needs(Permissions.TenantAdmin, Permissions.EmployeeWrite);
        group.MapPost("/{id:guid}/role", async (Guid id, RoleRequest body, Actor me, UserService service) => View(await service.ChangeRole(me, id, body.Role))).Needs(Permissions.TenantAdmin);
        group.MapPost("/{id:guid}/disable", async (Guid id, Actor me, UserService service) => View(await service.SetActive(me, id, false))).Needs(Permissions.TenantAdmin);
        group.MapPost("/{id:guid}/enable", async (Guid id, Actor me, UserService service) => View(await service.SetActive(me, id, true))).Needs(Permissions.TenantAdmin);
        group.MapPost("/{id:guid}/reset-mfa", async (Guid id, Actor me, UserService service) => View(await service.ResetMfa(me, id))).Needs(Permissions.TenantAdmin);
        group.MapPost("/{id:guid}/link", async (Guid id, Actor me, UserService service, ITenantStore tenants, IEmailSender email, Links links, ILogger<Program> log) =>
        {
            var (user, token, purpose) = await service.NewLink(me, id);
            return new { user = View(user), link = await Deliver(user, purpose, token, me, tenants, email, links, log) };
        }).Needs(Permissions.TenantAdmin);
    }

    /// <summary>
    /// Emails the link. When email isn't set up or fails, the link goes back to the owner to pass on.
    /// It never goes through the notification queue, because that would store the link readable.
    /// </summary>
    private static async Task<object> Deliver(User user, string purpose, string token, Actor me, ITenantStore tenants, IEmailSender email, Links links, ILogger log)
    {
        var invite = purpose == AccountTokenPurpose.Invite;
        var url = invite ? links.Invite(token) : links.Reset(token);
        if (email.IsConfigured)
            try
            {
                var company = (await tenants.FindTenant(user.TenantId))?.Name;
                await email.Send(user.Email, invite ? $"{me.FullName} invited you to {company} on India HCM" : "Reset your India HCM password",
                    $"Hello {user.FullName},\n\n{(invite ? "Open this link within 7 days to choose a password and sign in" : "Open this link within 30 minutes to choose a new password")}:\n{url}");
                return new { emailed = true, url = (string?)null };
            }
            catch (Exception e) { log.LogError(e, "A link could not be emailed to user {UserId}", user.Id); }
        return new { emailed = false, url = (string?)url };
    }

    public static void MapSettings(this RouteGroupBuilder api)
    {
        api.MapGet("/settings", async (Actor me, ITenantStore tenants, IUserStore users, SsoClient sso, IEmailSender email) => await View(me, tenants, users, sso, email)).Needs(Permissions.TenantAdmin);
        api.MapPut("/settings", async (SettingsPatch body, Actor me, ITenantStore tenants, IUserStore users, IAuditStore audit, ISecretBox secrets, SsoClient sso, IEmailSender email) =>
        {
            var old = await tenants.GetSettings(me.TenantId);
            string? Number(string? v) => v is null ? null : Masking.Compact(v);
            var (pan, tan, gstin, account, ifsc) = (Number(body.Pan), Number(body.Tan), Number(body.Gstin), Number(body.DebitAccountNumber), Number(body.DebitIfsc));
            new Checks().That(body.CompanyName is null || body.CompanyName.Trim().Length is > 0 and <= 120, "companyName", "Enter your company name.")
                .Optional(body.LegalName, "legalName", 200)
                .That(string.IsNullOrEmpty(pan) || Checks.IsPan(pan), "pan", "A PAN looks like ABCDE1234F.")
                .That(string.IsNullOrEmpty(tan) || System.Text.RegularExpressions.Regex.IsMatch(tan, "^[A-Z]{4}[0-9]{5}[A-Z]$"), "tan", "A TAN looks like BLRA12345B.")
                .That(string.IsNullOrEmpty(gstin) || System.Text.RegularExpressions.Regex.IsMatch(gstin, "^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][0-9A-Z]Z[0-9A-Z]$"), "gstin", "A GSTIN has 15 characters, like 29ABCDE1234F1Z5.")
                .Optional(body.PfCode, "pfCode", 30).Optional(body.EsiCode, "esiCode", 30)
                .That(body.Payday is null or >= 0 and <= 28, "payday", "Choose the last day of the month, or a day from 1 to 28.")
                .That(body.AttendanceLockDay is null or >= 1 and <= 31, "attendanceLockDay", "Choose a day from 1 to 31.")
                .That(body.Weekend is null || WeekendDays.All.Contains(body.Weekend), "weekend", "Choose one of the options shown.")
                .That(body.BrandColour is null || TenantSettings.BrandColours.Contains(body.BrandColour), "brandColour", "Choose one of the colours shown.")
                .That(account is null || Checks.IsAccountNumber(account), "debitAccountNumber", "An account number has 9 to 18 digits.")
                .That(account is null || Checks.IsIfsc(ifsc), "debitIfsc", "An IFSC looks like HDFC0001234.").ThrowIfFailed();
            var next = old with
            {
                SecondApproverForPayroll = body.SecondApproverForPayroll ?? old.SecondApproverForPayroll,
                SecondApproverForBankChanges = body.SecondApproverForBankChanges ?? old.SecondApproverForBankChanges,
                FlagSharedBankAccounts = body.FlagSharedBankAccounts ?? old.FlagSharedBankAccounts,
                MfaForAdmins = body.MfaForAdmins ?? old.MfaForAdmins, MfaForEveryone = body.MfaForEveryone ?? old.MfaForEveryone,
                EmailNewDevices = body.EmailNewDevices ?? old.EmailNewDevices, UnrecordedDaysAreUnpaid = body.UnrecordedDaysAreUnpaid ?? old.UnrecordedDaysAreUnpaid,
                LegalName = body.LegalName?.Trim() ?? old.LegalName, Pan = pan ?? old.Pan, Tan = tan ?? old.Tan, Gstin = gstin ?? old.Gstin,
                PfCode = body.PfCode?.Trim() ?? old.PfCode, EsiCode = body.EsiCode?.Trim() ?? old.EsiCode, Payday = body.Payday ?? old.Payday,
                AttendanceLockDay = body.AttendanceLockDay ?? old.AttendanceLockDay, Weekend = body.Weekend ?? old.Weekend, BrandColour = body.BrandColour ?? old.BrandColour,
                DebitAccountCipher = account is null ? old.DebitAccountCipher : secrets.Protect(account), DebitAccountLast4 = account is null ? old.DebitAccountLast4 : Masking.Last4(account),
                DebitIfsc = account is null ? old.DebitIfsc : ifsc!,
            };
            await tenants.SaveSettings(next);
            if (body.CompanyName is { } name && await tenants.FindTenant(me.TenantId) is { } tenant && tenant.Name != name.Trim()) await tenants.UpdateTenant(tenant with { Name = name.Trim() });
            foreach (var (label, was, now) in Switches(old).Zip(Switches(next), (a, b) => (a.Label, a.On, b.On)).Where(s => s.Item2 != s.Item3))
                await audit.AddAudit(me.Audit("settings.security", "Settings", me.TenantId.ToString(), $"{label} turned {(now ? "on" : "off")}"));
            if (account is not null) await audit.AddAudit(me.Audit("settings.bank", "Settings", me.TenantId.ToString(), "Company bank account changed", $"Ending {next.DebitAccountLast4}"));
            if (Company(old) != Company(next) || body.CompanyName is not null) await audit.AddAudit(me.Audit("settings.company", "Settings", me.TenantId.ToString(), "Company settings changed"));
            return await View(me, tenants, users, sso, email);
        }).Needs(Permissions.TenantAdmin);
    }

    private static (string Label, bool On)[] Switches(TenantSettings s) =>
    [
        ("Second person approves payroll", s.SecondApproverForPayroll), ("Second person approves bank changes", s.SecondApproverForBankChanges),
        ("Flag shared bank accounts", s.FlagSharedBankAccounts), ("Two-step sign-in for admins", s.MfaForAdmins), ("Two-step sign-in for everyone", s.MfaForEveryone),
        ("Email about new devices", s.EmailNewDevices), ("Days with no clock-in are unpaid", s.UnrecordedDaysAreUnpaid),
    ];
    private static string Company(TenantSettings s) => (s.LegalName, s.Pan, s.Tan, s.Gstin, s.PfCode, s.EsiCode, s.Payday, s.AttendanceLockDay, s.Weekend, s.BrandColour).ToString();

    private static async Task<object> View(Actor me, ITenantStore tenants, IUserStore users, SsoClient sso, IEmailSender email)
    {
        var (s, people) = (await tenants.GetSettings(me.TenantId), (await users.ListUsers(me.TenantId)).Where(u => u.Status == UserStatus.Active).ToList());
        return new
        {
            companyName = (await tenants.FindTenant(me.TenantId))?.Name, s.LegalName, s.Pan, s.Tan, s.Gstin, s.PfCode, s.EsiCode, s.Payday, s.AttendanceLockDay, s.Weekend, s.BrandColour,
            s.SecondApproverForPayroll, s.SecondApproverForBankChanges, s.FlagSharedBankAccounts, s.MfaForAdmins, s.MfaForEveryone, s.EmailNewDevices, s.UnrecordedDaysAreUnpaid,
            debitAccountEnding = s.DebitAccountLast4, s.DebitIfsc, usersWithMfa = people.Count(u => u.MfaEnabled), users = people.Count,
            ssoEnabled = sso.IsConfigured, emailEnabled = email.IsConfigured,
        };
    }
}
