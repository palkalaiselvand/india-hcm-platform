using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record CodeRequest(string? Code);
public sealed record PasswordRequest(string? CurrentPassword, string? Password, string? RefreshToken);
public sealed record MfaOffRequest(string? Password, string? Code);
public sealed record LeaveBody(string? EmployeeCode, string? LeaveType, DateOnly From, DateOnly To, string? Reason);
public sealed record ClockBody(string? EmployeeCode, string? Source);
public sealed record FixBody(string? EmployeeCode, DateOnly Date, TimeOnly? CheckIn, TimeOnly? CheckOut, string? Reason);
public sealed record ExpenseBody(string? EmployeeCode, string? Category, decimal Amount, DateOnly ExpenseDate, string? Description);
public sealed record ProgressRequest(int Progress);
public sealed record DocumentBody(string? EmployeeCode, string? DocType, string? Number, string? FileName, DateOnly? ExpiresOn);

/// <summary>
/// What everyone can do for themselves, whatever their role. Every handler works only on the
/// signed-in person's own linked employee record.
/// </summary>
public static class MeEndpoints
{
    /// <summary>The employee record linked to this sign-in. Someone like an outside auditor has none.</summary>
    private static string Code(Actor me) => me.EmployeeCode ?? throw Rule.Conflict("Your sign-in isn’t linked to an employee record. Ask HR to link it.");

    /// <summary>Messages go to a person's work email, which can differ from the email they sign in with.</summary>
    private static async Task<string[]> Addresses(Actor me, IPeopleStore people)
    {
        var record = me.EmployeeCode is null ? null : await people.FindEmployeeByCode(me.TenantId, me.EmployeeCode);
        return [.. new[] { me.Email, record?.Email }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static async Task<IReadOnlyList<Notification>> Inbox(Actor me, IPeopleStore people, IPlatformStore platform)
    {
        var all = new List<Notification>();
        foreach (var address in await Addresses(me, people)) all.AddRange(await platform.ListNotifications(me.TenantId, address));
        return [.. all.OrderByDescending(n => n.CreatedAt)];
    }

    public static void MapMe(this RouteGroupBuilder api)
    {
        // Available even before two-step sign-in is set up, because these screens are how it gets set up.
        api.MapGet("/me", async (Actor me, IUserStore users, ITenantStore tenants, IPeopleStore people, IPlatformStore platform) =>
        {
            var user = (await users.FindUserById(me.TenantId, me.UserId))!;
            var tenant = await tenants.FindTenant(me.TenantId);
            var settings = await tenants.GetSettings(me.TenantId);
            var setup = !user.MfaEnabled && settings.RequiresMfa(user.Roles);
            return new
            {
                userId = me.UserId, tenantId = me.TenantId, tenant = tenant?.Name, tenantSlug = tenant?.Slug, plan = tenant?.Plan,
                fullName = me.FullName, email = me.Email, roles = me.Roles, roleLabel = string.Join(", ", me.Roles.Select(UserService.RoleLabel)),
                permissions = setup ? [] : Roles.PermissionsFor(me.Roles), employeeCode = me.EmployeeCode,
                mfaEnabled = user.MfaEnabled, mfaSetupRequired = setup, brandColour = settings.BrandColour, weekend = settings.Weekend,
                unread = setup ? 0 : (await Inbox(me, people, platform)).Count(n => n.ReadAt is null),
            };
        }).RequireAuthorization(Access.SignedIn);

        var my = api.MapGroup("/me");
        MapSecurity(my);
        MapProfile(my);
        MapTimeAndClaims(my);
    }

    private static void MapSecurity(RouteGroupBuilder my)
    {
        var mfa = my.MapGroup("/mfa").RequireAuthorization(Access.SignedIn).RequireRateLimiting(Setup.AuthLimit);
        mfa.MapPost("/enroll", async (Actor me, IUserStore users, AuthService auth) =>
        {
            var user = (await users.FindUserById(me.TenantId, me.UserId))!;
            if (user.MfaEnabled) throw Rule.Conflict("Two-step sign-in is already on. Turn it off first to move it to another phone.");
            var secret = await auth.StartMfa(user);
            return new { secret, otpauth = $"otpauth://totp/India%20HCM:{Uri.EscapeDataString(me.Email)}?secret={secret}&issuer=India%20HCM" };
        });
        mfa.MapPost("/verify", async (CodeRequest body, Actor me, IUserStore users, AuthService auth, IAuditStore audit) =>
        {
            var codes = await auth.ConfirmMfa((await users.FindUserById(me.TenantId, me.UserId))!, body.Code ?? "")
                ?? throw Rule.Invalid("That code didn’t work. Check the app for a new one.", "code");
            await audit.AddAudit(me.Audit("mfa.enabled", "User", me.UserId.ToString(), $"{me.FullName} turned on two-step sign-in"));
            return new { mfaEnabled = true, backupCodes = codes };
        });
        mfa.MapPost("/disable", async (MfaOffRequest body, Actor me, IUserStore users, IPasswordHasher hasher, AuthService auth, IAuditStore audit) =>
        {
            var user = (await users.FindUserById(me.TenantId, me.UserId))!;
            if (!user.MfaEnabled) throw Rule.Conflict("Two-step sign-in is already off.");
            if (!hasher.Verify(body.Password ?? "", user.PasswordHash)) throw Rule.Invalid("That password isn’t right.", "password");
            var checkedUser = auth.CheckCode(user, body.Code ?? "") ?? throw Rule.Invalid("That code didn’t work. Check the app for a new one.", "code");
            await users.UpdateUser(checkedUser with { MfaEnabled = false, TotpSecret = null, PendingTotpSecret = null, BackupCodeHashes = [] });
            await audit.AddAudit(me.Audit("mfa.disabled", "User", me.UserId.ToString(), $"{me.FullName} turned off two-step sign-in"));
            return new { mfaEnabled = false };
        });
        my.MapPost("/password", async (PasswordRequest body, Actor me, IUserStore users, IPasswordHasher hasher, AuthService auth, IAuditStore audit) =>
        {
            var user = (await users.FindUserById(me.TenantId, me.UserId))!;
            if (!hasher.Verify(body.CurrentPassword ?? "", user.PasswordHash)) throw Rule.Invalid("That password isn’t right.", "currentPassword");
            UserService.CheckPassword(new Checks(), body.Password).ThrowIfFailed();
            await users.UpdateUser(user with { PasswordHash = hasher.Hash(body.Password!) });
            await auth.RevokeSessions(user, SecureToken.Hash(body.RefreshToken ?? ""));
            await audit.AddAudit(me.Audit("auth.password", "User", me.UserId.ToString(), $"{me.FullName} changed their password"));
            return new { changed = true };
        }).RequireRateLimiting(Setup.AuthLimit);

        my.MapPost("/sessions/list", async (RefreshRequest body, Actor me, IUserStore users) =>
        {
            var current = SecureToken.Hash(body.RefreshToken ?? "");
            return (await users.ListRefreshTokens(me.TenantId, me.UserId)).Where(t => !t.Revoked && t.ExpiresAt > DateTimeOffset.UtcNow)
                .Select(t => new { t.Id, device = t.Device == "" ? "Older sign-in" : t.Device, t.SignedInAt, t.LastUsedAt, current = t.TokenHash == current });
        });
        my.MapPost("/sessions/{id:guid}/revoke", async (Guid id, Actor me, IUserStore users) =>
        {
            var session = (await users.ListRefreshTokens(me.TenantId, me.UserId)).FirstOrDefault(t => t.Id == id) ?? throw Rule.NotFound();
            await users.SaveRefreshToken(session with { Revoked = true });
            return new { signedOut = true };
        });
        my.MapPost("/sessions/revoke-others", async (RefreshRequest body, Actor me, IUserStore users, AuthService auth, IAuditStore audit) =>
        {
            await auth.RevokeSessions((await users.FindUserById(me.TenantId, me.UserId))!, SecureToken.Hash(body.RefreshToken ?? ""));
            await audit.AddAudit(me.Audit("auth.signout", "User", me.UserId.ToString(), $"{me.FullName} signed out everywhere else"));
            return new { signedOut = true };
        });
    }

    private static void MapProfile(RouteGroupBuilder my)
    {
        my.MapGet("/profile", async (Actor me, IPeopleStore people, IPayrollStore payroll) =>
        {
            var person = me.EmployeeCode is null ? null : await people.FindEmployeeByCode(me.TenantId, me.EmployeeCode);
            var manager = person?.ManagerEmployeeCode is { } m ? await people.FindEmployeeByCode(me.TenantId, m) : null;
            var salary = person is null ? null : SalaryAssignment.InForce(await payroll.ListSalaries(me.TenantId, person.EmployeeCode), IndiaTime.Today());
            return new { me.FullName, me.Email, me.Roles, me.EmployeeCode, employee = person is null ? null : PeopleEndpoints.View(person), managerName = manager?.FullName, regime = salary?.Regime };
        });
        my.MapGet("/payslips", async (Actor me, IPayrollStore payroll) => me.EmployeeCode is null ? [] : await SharedPayslips(me, payroll));
        my.MapGet("/pay-details", async (Actor me, IPeopleStore people, IPayrollStore payroll) =>
        {
            var details = await people.FindPayDetails(me.TenantId, Code(me));
            var waiting = (await payroll.ListChangeRequests(me.TenantId, RequestStatus.Pending)).FirstOrDefault(c => c.Kind == ChangeKind.PayDetails && me.Is(c.Subject));
            return PeopleEndpoints.PayDetailsView(details, waiting);
        });
        my.MapPut("/pay-details", async (PayDetailsInput body, Actor me, ChangeService changes) => ChangeView(await changes.ChangePayDetails(me, Code(me), body)));
        my.MapGet("/notifications", async (Actor me, IPeopleStore people, IPlatformStore platform) =>
            (await Inbox(me, people, platform)).Take(50).Select(n => new { n.Id, n.Subject, n.Body, n.CreatedAt, read = n.ReadAt is not null }));
        my.MapPost("/notifications/read", async (Actor me, IPeopleStore people, IPlatformStore platform) =>
        {
            foreach (var address in await Addresses(me, people)) await platform.MarkNotificationsRead(me.TenantId, address);
            return new { read = true };
        });
        my.MapGet("/goals", async (Actor me, ITalentStore talent) => me.EmployeeCode is null ? [] : await talent.ListGoals(me.TenantId, me.EmployeeCode));
        my.MapPost("/goals/{id:guid}/progress", async (Guid id, ProgressRequest body, Actor me, ITalentStore talent) =>
        {
            var goal = await talent.FindGoal(me.TenantId, id);
            return goal is null || !me.Is(goal.EmployeeCode) ? throw Rule.NotFound() : await TalentEndpoints.SetProgress(talent, goal, body.Progress);
        });
        my.MapGet("/assets", async (Actor me, ITalentStore talent) => (await talent.ListAssets(me.TenantId)).Where(a => me.Is(a.AssignedTo)));
        my.MapGet("/documents", async (Actor me, IPeopleStore people) => me.EmployeeCode is null ? [] : (await people.ListDocuments(me.TenantId, me.EmployeeCode)).Select(PeopleEndpoints.View));
        my.MapPost("/documents", async (DocumentBody body, Actor me, IPeopleStore people, ISecretBox secrets) =>
            Results.Created("/api/v1/me/documents", PeopleEndpoints.View(await PeopleEndpoints.AddDocument(me.TenantId, Code(me), body, people, secrets))));
    }

    private static void MapTimeAndClaims(RouteGroupBuilder my)
    {
        my.MapGet("/holidays", async (int? year, Actor me, ITimeStore time) => await time.ListHolidays(me.TenantId, year));
        my.MapGet("/leave", async (Actor me, ITimeStore time) => me.EmployeeCode is null ? [] : await time.ListLeave(me.TenantId, me.EmployeeCode));
        my.MapGet("/leave/balance", async (int? year, Actor me, TimeService service) => await service.Balances(me.TenantId, Code(me), year ?? IndiaTime.Today().Year));
        my.MapGet("/leave/days", async (DateOnly from, DateOnly to, Actor me, TimeService service) =>
            new { days = to < from || to.DayNumber - from.DayNumber > 366 ? 0 : await service.WorkingDaysBetween(me.TenantId, from, to) });
        my.MapPost("/leave", async (LeaveBody body, Actor me, TimeService service) =>
        {
            var item = await service.RequestLeave(me.TenantId, Code(me), body.LeaveType, body.From, body.To, body.Reason);
            return Results.Created($"/api/v1/me/leave/{item.Id}", item);
        });
        my.MapPost("/leave/{id:guid}/cancel", (Guid id, Actor me, TimeService service) => service.CancelLeave(me, id));

        my.MapGet("/attendance", async (DateOnly? from, DateOnly? to, Actor me, ITimeStore time) =>
        {
            var end = to ?? IndiaTime.Today();
            return me.EmployeeCode is null ? [] : await time.ListAttendance(me.TenantId, from ?? end.AddDays(-6), end, me.EmployeeCode);
        });
        my.MapPost("/attendance/clock-in", (ClockBody? body, Actor me, TimeService service) => service.ClockIn(me.TenantId, Code(me), body?.Source));
        my.MapPost("/attendance/clock-out", (Actor me, TimeService service) => service.ClockOut(me.TenantId, Code(me)));
        my.MapGet("/attendance/corrections", async (Actor me, ITimeStore time) => me.EmployeeCode is null ? [] : await time.ListRegularizations(me.TenantId, me.EmployeeCode));
        my.MapPost("/attendance/corrections", async (FixBody body, Actor me, TimeService service) =>
        {
            var item = await service.RequestFix(me.TenantId, Code(me), body.Date, body.CheckIn, body.CheckOut, body.Reason, byHr: false);
            return Results.Created($"/api/v1/me/attendance/corrections/{item.Id}", item);
        });

        my.MapGet("/expenses", async (Actor me, IPayrollStore payroll) => ExpenseEndpoints.Summary(me.EmployeeCode is null ? [] : await payroll.ListExpenses(me.TenantId, me.EmployeeCode)));
        my.MapPost("/expenses", async (ExpenseBody body, Actor me, ExpenseService service) =>
        {
            var claim = await service.Submit(me.TenantId, Code(me), body.Category, body.Amount, body.ExpenseDate, body.Description);
            return Results.Created($"/api/v1/me/expenses/{claim.Id}", claim);
        });
        my.MapPost("/expenses/{id:guid}/cancel", (Guid id, Actor me, ExpenseService service) => service.Cancel(me, id));
    }

    /// <summary>Payslips this person may see: from runs that count and have been shared.</summary>
    public static async Task<IReadOnlyList<object>> SharedPayslips(Actor me, IPayrollStore payroll)
    {
        var shared = (await payroll.ListPayrollRuns(me.TenantId)).Where(r => r.SharedAt is not null && !r.Duplicate).ToDictionary(r => r.Id);
        return (await payroll.ListPayslipsForEmployee(me.TenantId, me.EmployeeCode!)).Where(p => shared.ContainsKey(p.PayrollRunId))
            .Select(p => PayrollEndpoints.View(p, shared[p.PayrollRunId])).ToList();
    }

    public static object ChangeView(ChangeResult result) => new
    {
        applied = result.Applied,
        request = result.Request is { } r ? new { r.Id, r.Kind, r.Title, r.Detail, r.Status, r.RequestedAt } : null,
    };
}
