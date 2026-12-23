using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Hcm.Application;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using Hcm.Domain;
using Hcm.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
var pgConnection = builder.Configuration.GetConnectionString("Hcm");
if (!string.IsNullOrWhiteSpace(pgConnection))
{
    var migrationsDir = builder.Configuration["MigrationsDir"] ?? "db/migrations";
    if (Directory.Exists(migrationsDir)) PostgresHcmStore.Migrate(pgConnection, migrationsDir);
    builder.Services.AddSingleton<IHcmStore>(_ => new PostgresHcmStore(pgConnection));
}
else builder.Services.AddSingleton<IHcmStore, InMemoryHcmStore>();
builder.Services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
builder.Services.AddSingleton<ITokenService>(_ => new JwtTokenService(
    builder.Configuration["Auth:SigningKey"] ?? "dev-only-signing-key-change-me-in-production"));
builder.Services.AddSingleton<TenantOnboardingService>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<EmployeeImportService>();
builder.Services.AddSingleton<PayrollService>();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) }));
});
var corsOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (corsOrigins is { Length: > 0 }) p.WithOrigins(corsOrigins);
    else p.AllowAnyOrigin(); // dev only — set Cors:Origins in production
    p.AllowAnyHeader().AllowAnyMethod();
}));

var app = builder.Build();
app.UseCors();
if (!app.Environment.IsEnvironment("Testing")) app.UseRateLimiter(); // tests must not be throttled
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    if (!ctx.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment())
        ctx.Response.Headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
    await next();
});
if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }

// Demo data: on by default for local/demo, must be off in production.
if (!app.Environment.IsEnvironment("Testing") && builder.Configuration.GetValue("SeedDemo", true))
    DemoSeed.Seed(app.Services.GetRequiredService<IHcmStore>(),
                  app.Services.GetRequiredService<IPasswordHasher>());

static AuthenticatedUser? CurrentUser(HttpContext ctx, ITokenService tokens)
{
    var header = ctx.Request.Headers.Authorization.ToString();
    return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        ? tokens.Validate(header["Bearer ".Length..].Trim()) : null;
}

static IResult Require(HttpContext ctx, ITokenService tokens, string permission, out AuthenticatedUser user)
{
    user = CurrentUser(ctx, tokens)!;
    if (user is null) return Results.Unauthorized();
    return Roles.Has(user.Roles, permission)
        ? Results.Empty
        : Results.Json(new { error = $"Missing permission: {permission}" }, statusCode: 403);
}

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "india-hcm-api", phase = 0 }));

app.MapPost("/api/v1/tenants/signup", (SignupRequest req, TenantOnboardingService onboarding, ITokenService tokens, IHcmStore store) =>
{
    if (string.IsNullOrWhiteSpace(req.CompanyName) || string.IsNullOrWhiteSpace(req.AdminName)
        || !req.Email.Contains('@') || req.Password.Length < 10)
        return Results.BadRequest(new { error = "Company, admin name, valid email and a 10+ character password are required." });
    try
    {
        var (tenant, admin) = onboarding.Signup(req.CompanyName, req.AdminName, req.Email, req.Password);
        return Results.Created($"/api/v1/tenants/{tenant.Slug}", AuthResponse(tenant, admin, tokens, store));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});

app.MapPost("/api/v1/auth/login", (LoginRequest req, AuthService auth, ITokenService tokens, IHcmStore store) =>
{
    var result = auth.Login(req.TenantSlug, req.Email, req.Password);
    // Same generic error for unknown tenant / user / password: no account enumeration.
    if (result is null)
        return Results.Json(new { error = "Invalid workspace, email or password." }, statusCode: 401);
    var loggedIn = result.Value.User;
    if (loggedIn.MfaEnabled && (req.MfaCode is null || loggedIn.TotpSecret is null
        || !Totp.Verify(loggedIn.TotpSecret, req.MfaCode)))
        return Results.Json(new { error = "MFA code required.", mfaRequired = true }, statusCode: 401);
    return Results.Ok(AuthResponse(result.Value.Tenant, loggedIn, tokens, store));
}).RequireRateLimiting("auth");

app.MapGet("/api/v1/me", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var user = CurrentUser(ctx, tokens);
    if (user is null) return Results.Unauthorized();
    var tenant = store.FindTenant(user.TenantId);
    return Results.Ok(new
    {
        userId = user.UserId, tenantId = user.TenantId, tenant = tenant?.Name,
        tenantSlug = tenant?.Slug, email = user.Email, roles = user.Roles,
        permissions = Roles.PermissionsFor(user.Roles),
    });
});

app.MapGet("/api/v1/employees", (HttpContext ctx, ITokenService tokens, IHcmStore store,
    string? search, string? department, string? status, int page = 1, int pageSize = 50) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var query = store.ListEmployees(user.TenantId).AsEnumerable();
    if (!string.IsNullOrWhiteSpace(search))
        query = query.Where(e => e.FullName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || e.EmployeeCode.Contains(search, StringComparison.OrdinalIgnoreCase)
            || e.Email.Contains(search, StringComparison.OrdinalIgnoreCase));
    if (!string.IsNullOrWhiteSpace(department))
        query = query.Where(e => e.Department.Equals(department, StringComparison.OrdinalIgnoreCase));
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(e => e.Status.Equals(status, StringComparison.OrdinalIgnoreCase));
    var all = query.ToList();
    page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 200);
    return Results.Ok(new
    {
        items = all.Skip((page - 1) * pageSize).Take(pageSize).Select(EmployeeResponse),
        total = all.Count, page, pageSize,
    });
});

app.MapGet("/api/v1/employees/{id:guid}", (Guid id, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var employee = store.FindEmployee(user.TenantId, id); // other tenant's id → null → 404
    return employee is null ? Results.NotFound() : Results.Ok(EmployeeResponse(employee));
});

app.MapPost("/api/v1/employees", (CreateEmployeeRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (string.IsNullOrWhiteSpace(req.EmployeeCode) || string.IsNullOrWhiteSpace(req.FullName) || !req.Email.Contains('@'))
        return Results.BadRequest(new { error = "Employee code, full name and valid email are required." });
    if (store.EmployeeCodeExists(user.TenantId, req.EmployeeCode.Trim()))
        return Results.Conflict(new { error = "Employee code already exists in this workspace." });
    if (store.EmployeeEmailExists(user.TenantId, req.Email.Trim()))
        return Results.Conflict(new { error = "Email already exists in this workspace." });
    var employee = new Employee(Guid.NewGuid(), user.TenantId, req.EmployeeCode.Trim(), req.FullName.Trim(),
        req.Email.Trim().ToLowerInvariant(), req.Department ?? "", req.Designation ?? "",
        req.JoiningDate ?? DateOnly.FromDateTime(DateTime.UtcNow),
        Phone: req.Phone ?? "", Location: req.Location ?? "",
        ManagerEmployeeCode: req.ManagerEmployeeCode, Grade: req.Grade ?? "");
    store.AddEmployee(employee);
    if (employee.Department != "") store.EnsureDepartment(user.TenantId, employee.Department);
    if (employee.Location != "") store.EnsureLocation(user.TenantId, employee.Location);
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId, "employee.created",
        "Employee", employee.Id.ToString(), DateTimeOffset.UtcNow));
    return Results.Created($"/api/v1/employees/{employee.Id}", EmployeeResponse(employee));
});


app.MapPut("/api/v1/employees/{id:guid}", (Guid id, CreateEmployeeRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    var existing = store.FindEmployee(user.TenantId, id);
    if (existing is null) return Results.NotFound();
    var updated = existing with
    {
        FullName = req.FullName.Trim(), Department = req.Department ?? existing.Department,
        Designation = req.Designation ?? existing.Designation, Phone = req.Phone ?? existing.Phone,
        Location = req.Location ?? existing.Location,
        ManagerEmployeeCode = req.ManagerEmployeeCode ?? existing.ManagerEmployeeCode,
        Grade = req.Grade ?? existing.Grade,
    };
    store.UpdateEmployee(updated);
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId, "employee.updated",
        "Employee", id.ToString(), DateTimeOffset.UtcNow));
    return Results.Ok(EmployeeResponse(updated));
});

app.MapPost("/api/v1/employees/{id:guid}/status", (Guid id, StatusRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (!EmployeeStatus.IsValid(req.Status))
        return Results.BadRequest(new { error = $"Status must be one of: {string.Join(", ", EmployeeStatus.All)}" });
    var existing = store.FindEmployee(user.TenantId, id);
    if (existing is null) return Results.NotFound();
    var updated = existing with { Status = EmployeeStatus.Normalize(req.Status) };
    store.UpdateEmployee(updated);
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId,
        $"employee.status.{updated.Status.ToLowerInvariant()}", "Employee", id.ToString(), DateTimeOffset.UtcNow));
    return Results.Ok(EmployeeResponse(updated));
});

app.MapGet("/api/v1/departments", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var employees = store.ListEmployees(user.TenantId);
    return Results.Ok(store.ListDepartments(user.TenantId).Select(d => new
    {
        id = d.Id, name = d.Name, code = d.Code,
        headcount = employees.Count(e => e.Department.Equals(d.Name, StringComparison.OrdinalIgnoreCase)),
    }));
});

app.MapPost("/api/v1/departments", (NameRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Name is required." });
    var dept = store.EnsureDepartment(user.TenantId, req.Name.Trim());
    return Results.Ok(new { id = dept.Id, name = dept.Name, code = dept.Code });
});

app.MapGet("/api/v1/locations", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListLocations(user.TenantId)
        .Select(l => new { id = l.Id, name = l.Name, city = l.City, state = l.State }));
});

app.MapPost("/api/v1/locations", (LocationRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Name is required." });
    var loc = store.EnsureLocation(user.TenantId, req.Name.Trim(), req.City ?? "", req.State ?? "");
    return Results.Ok(new { id = loc.Id, name = loc.Name, city = loc.City, state = loc.State });
});

app.MapGet("/api/v1/hr/summary", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var employees = store.ListEmployees(user.TenantId);
    return Results.Ok(new
    {
        total = employees.Count,
        byStatus = employees.GroupBy(e => e.Status).ToDictionary(g => g.Key, g => g.Count()),
        byDepartment = employees.GroupBy(e => e.Department).ToDictionary(g => g.Key, g => g.Count()),
        byLocation = employees.Where(e => e.Location != "")
            .GroupBy(e => e.Location).ToDictionary(g => g.Key, g => g.Count()),
    });
});

app.MapGet("/api/v1/org-chart", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var employees = store.ListEmployees(user.TenantId);
    object Node(Employee e, HashSet<string> seen) => new
    {
        employeeCode = e.EmployeeCode, fullName = e.FullName, designation = e.Designation,
        department = e.Department,
        reports = seen.Add(e.EmployeeCode)
            ? employees.Where(r => r.ManagerEmployeeCode == e.EmployeeCode).Select(r => Node(r, seen)).ToList()
            : [],
    };
    var codes = employees.Select(e => e.EmployeeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var roots = employees.Where(e => e.ManagerEmployeeCode is null || !codes.Contains(e.ManagerEmployeeCode));
    return Results.Ok(roots.Select(r => Node(r, new HashSet<string>(StringComparer.OrdinalIgnoreCase))));
});

app.MapGet("/api/v1/employees/import/template", (HttpContext ctx, ITokenService tokens) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out _);
    if (gate != Results.Empty) return gate;
    return Results.Text(EmployeeImportService.Template, "text/csv");
});

app.MapPost("/api/v1/employees/import", async (HttpContext ctx, ITokenService tokens,
    EmployeeImportService importer, IHcmStore store, bool dryRun = true) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    using var reader = new StreamReader(ctx.Request.Body);
    var csv = await reader.ReadToEndAsync();
    if (string.IsNullOrWhiteSpace(csv)) return Results.BadRequest(new { error = "CSV body is empty." });
    var result = importer.Import(user.TenantId, csv, dryRun);
    if (!dryRun && result.CreatedRows > 0)
        store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId,
            $"employee.import.{result.CreatedRows}", "Employee", "bulk", DateTimeOffset.UtcNow));
    return Results.Ok(result);
});


// ---- Onboarding ----
app.MapGet("/api/v1/onboarding", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListOnboarding(user.TenantId));
});
app.MapPost("/api/v1/onboarding", (OnboardingRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (string.IsNullOrWhiteSpace(req.CandidateName) || !req.Email.Contains('@'))
        return Results.BadRequest(new { error = "Candidate name and valid email are required." });
    var item = new OnboardingCase(Guid.NewGuid(), user.TenantId, req.CandidateName.Trim(),
        req.Email.Trim().ToLowerInvariant(), req.Department ?? "", req.Designation ?? "",
        req.JoiningDate ?? DateOnly.FromDateTime(DateTime.UtcNow), "Invited",
        Onboarding.DefaultChecklist, []);
    store.SaveOnboarding(item);
    return Results.Created($"/api/v1/onboarding/{item.Id}", item);
});
app.MapPost("/api/v1/onboarding/{id:guid}/checklist", (Guid id, ChecklistRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    var item = store.FindOnboarding(user.TenantId, id);
    if (item is null) return Results.NotFound();
    if (!item.Checklist.Contains(req.Item)) return Results.BadRequest(new { error = "Unknown checklist item." });
    var completed = item.Completed.ToHashSet();
    if (req.Done) completed.Add(req.Item); else completed.Remove(req.Item);
    var status = completed.Count == item.Checklist.Count ? "Ready"
        : completed.Count > 0 ? "DocsPending" : item.Status;
    var updated = item with { Completed = completed.ToList(), Status = status };
    store.SaveOnboarding(updated);
    return Results.Ok(updated);
});
app.MapPost("/api/v1/onboarding/{id:guid}/join", (Guid id, JoinRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    var item = store.FindOnboarding(user.TenantId, id);
    if (item is null) return Results.NotFound();
    if (store.EmployeeCodeExists(user.TenantId, req.EmployeeCode))
        return Results.Conflict(new { error = "Employee code already exists." });
    var employee = new Employee(Guid.NewGuid(), user.TenantId, req.EmployeeCode.Trim(), item.CandidateName,
        item.Email, item.Department, item.Designation, item.JoiningDate, Status: EmployeeStatus.Probation);
    store.AddEmployee(employee);
    store.EnsureDepartment(user.TenantId, item.Department);
    store.SaveOnboarding(item with { Status = "Joined" });
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId, "onboarding.joined",
        "Employee", employee.Id.ToString(), DateTimeOffset.UtcNow));
    return Results.Created($"/api/v1/employees/{employee.Id}", EmployeeResponse(employee));
});

// ---- Time & Leave ----
app.MapPost("/api/v1/attendance/clock-in", (ClockRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindEmployeeByCode(user.TenantId, req.EmployeeCode) is null) return Results.NotFound();
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var existing = store.FindAttendance(user.TenantId, req.EmployeeCode, today);
    if (existing?.CheckIn is not null) return Results.Conflict(new { error = "Already clocked in today." });
    var record = new AttendanceRecord(existing?.Id ?? Guid.NewGuid(), user.TenantId,
        req.EmployeeCode, today, DateTimeOffset.UtcNow, null, "Present", req.Source ?? "Web");
    store.SaveAttendance(record);
    return Results.Ok(record);
});
app.MapPost("/api/v1/attendance/clock-out", (ClockRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var existing = store.FindAttendance(user.TenantId, req.EmployeeCode, today);
    if (existing?.CheckIn is null) return Results.BadRequest(new { error = "Clock in first." });
    var updated = existing with { CheckOut = DateTimeOffset.UtcNow };
    store.SaveAttendance(updated);
    return Results.Ok(updated);
});
app.MapGet("/api/v1/attendance", (HttpContext ctx, ITokenService tokens, IHcmStore store, DateOnly? date) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListAttendance(user.TenantId, date));
});
app.MapPost("/api/v1/leave", (LeaveRequestBody req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindEmployeeByCode(user.TenantId, req.EmployeeCode) is null) return Results.NotFound();
    if (!LeavePolicy.AnnualQuota.ContainsKey(req.LeaveType))
        return Results.BadRequest(new { error = $"Leave type must be one of: {string.Join(", ", LeavePolicy.AnnualQuota.Keys)}" });
    if (req.To < req.From) return Results.BadRequest(new { error = "End date cannot be before start date." });
    var holidayDates = store.ListHolidays(user.TenantId).Select(h => h.Date).ToHashSet();
    var days = WorkingDays.Between(req.From, req.To, holidayDates);
    if (days == 0) return Results.BadRequest(new { error = "Selected range has no working days (weekends/holidays only)." });
    var overlap = store.ListLeave(user.TenantId).Any(l => l.EmployeeCode == req.EmployeeCode
        && l.Status != "Rejected" && l.From <= req.To && req.From <= l.To);
    if (overlap) return Results.Conflict(new { error = "Overlaps an existing leave request." });
    var item = new LeaveRequest(Guid.NewGuid(), user.TenantId, req.EmployeeCode, req.LeaveType,
        req.From, req.To, days, req.Reason ?? "", "Pending");
    store.SaveLeave(item);
    return Results.Created($"/api/v1/leave/{item.Id}", item);
});
app.MapGet("/api/v1/leave", (HttpContext ctx, ITokenService tokens, IHcmStore store, string? status) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var items = store.ListLeave(user.TenantId);
    if (!string.IsNullOrWhiteSpace(status))
        items = items.Where(l => l.Status.Equals(status, StringComparison.OrdinalIgnoreCase)).ToList();
    return Results.Ok(items);
});
app.MapPost("/api/v1/leave/{id:guid}/decision", (Guid id, DecisionRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.LeaveApprove, out var user);
    if (gate != Results.Empty) return gate;
    if (req.Decision is not ("Approved" or "Rejected"))
        return Results.BadRequest(new { error = "Decision must be Approved or Rejected." });
    var item = store.FindLeave(user.TenantId, id);
    if (item is null) return Results.NotFound();
    if (item.Status != "Pending") return Results.Conflict(new { error = $"Already {item.Status}." });
    var updated = item with { Status = req.Decision };
    store.SaveLeave(updated);
    var leaveEmp = store.FindEmployeeByCode(user.TenantId, item.EmployeeCode);
    if (leaveEmp is not null)
        store.AddNotification(new Notification(Guid.NewGuid(), user.TenantId, leaveEmp.Email,
            $"Leave {req.Decision.ToLowerInvariant()}",
            $"Your {item.LeaveType} leave {item.From:dd-MMM-yyyy} to {item.To:dd-MMM-yyyy} was {req.Decision.ToLowerInvariant()}.",
            "email", "Queued", DateTimeOffset.UtcNow));
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId,
        $"leave.{req.Decision.ToLowerInvariant()}", "LeaveRequest", id.ToString(), DateTimeOffset.UtcNow));
    return Results.Ok(updated);
});
app.MapGet("/api/v1/leave/balance/{employeeCode}", (string employeeCode, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindEmployeeByCode(user.TenantId, employeeCode) is null) return Results.NotFound();
    var year = DateTime.UtcNow.Year;
    var approved = store.ListLeave(user.TenantId)
        .Where(l => l.EmployeeCode == employeeCode && l.Status == "Approved" && l.From.Year == year);
    return Results.Ok(LeavePolicy.AnnualQuota.Select(q => new
    {
        leaveType = q.Key, quota = q.Value,
        used = approved.Where(l => l.LeaveType == q.Key).Sum(l => l.Days),
        balance = q.Value - approved.Where(l => l.LeaveType == q.Key).Sum(l => l.Days),
    }));
});


// ---- Payroll + customisable Tax ----
app.MapGet("/api/v1/tax/rules", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.GetTaxRules(user.TenantId));
});
app.MapPut("/api/v1/tax/rules", (TaxRuleSet rules, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.TaxManage, out var user);
    if (gate != Results.Empty) return gate;
    var current = store.GetTaxRules(user.TenantId);
    var published = rules with { Version = current.Version + 1 };
    store.SaveTaxRules(user.TenantId, published);
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId,
        $"tax.rules.v{published.Version}", "TaxRuleSet", published.FinancialYear, DateTimeOffset.UtcNow));
    return Results.Ok(published);
});
app.MapPost("/api/v1/tax/calculate", (TaxCalcRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(TaxEngine.AnnualIncomeTax(store.GetTaxRules(user.TenantId),
        req.AnnualGross, req.Regime ?? "New", req.AnnualDeductions ?? 0));
});
app.MapPost("/api/v1/payroll/salaries", (SalaryRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindEmployeeByCode(user.TenantId, req.EmployeeCode) is null) return Results.NotFound();
    if (req.MonthlyBasic < 0 || req.MonthlyHra < 0 || req.MonthlyAllowances < 0)
        return Results.BadRequest(new { error = "Salary components cannot be negative." });
    var salary = new SalaryAssignment(Guid.NewGuid(), user.TenantId, req.EmployeeCode,
        req.MonthlyBasic, req.MonthlyHra, req.MonthlyAllowances, req.State ?? "Karnataka",
        req.Regime ?? "New", req.AnnualDeductions ?? 0);
    store.SaveSalary(salary);
    return Results.Ok(salary);
});
app.MapGet("/api/v1/payroll/salaries", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListSalaries(user.TenantId));
});
app.MapPost("/api/v1/payroll/runs", (PayrollRunRequest req, HttpContext ctx, ITokenService tokens,
    PayrollService payroll, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    if (!System.Text.RegularExpressions.Regex.IsMatch(req.Month ?? "", @"^\d{4}-(0[1-9]|1[0-2])$"))
        return Results.BadRequest(new { error = "Month must be yyyy-MM." });
    if (store.ListSalaries(user.TenantId).Count == 0)
        return Results.BadRequest(new { error = "Assign salaries before running payroll." });
    var run = payroll.RunPreview(user.TenantId, req.Month!);
    return Results.Created($"/api/v1/payroll/runs/{run.Id}",
        new { run, payslips = store.ListPayslips(user.TenantId, run.Id) });
});
app.MapGet("/api/v1/payroll/runs", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListPayrollRuns(user.TenantId));
});
app.MapGet("/api/v1/payroll/runs/{id:guid}/payslips", (Guid id, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindPayrollRun(user.TenantId, id) is null) return Results.NotFound();
    return Results.Ok(store.ListPayslips(user.TenantId, id));
});
app.MapPost("/api/v1/payroll/runs/{id:guid}/approve", (Guid id, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollApprove, out var user);
    if (gate != Results.Empty) return gate;
    var run = store.FindPayrollRun(user.TenantId, id);
    if (run is null) return Results.NotFound();
    if (run.Status != "Preview") return Results.Conflict(new { error = $"Run is already {run.Status}; approved payroll is immutable." });
    var approved = run with { Status = "Approved" };
    store.SavePayrollRun(approved);
    foreach (var slip in store.ListPayslips(user.TenantId, id))
    {
        var emp = store.FindEmployeeByCode(user.TenantId, slip.EmployeeCode);
        if (emp is not null)
            store.AddNotification(new Notification(Guid.NewGuid(), user.TenantId, emp.Email,
                $"Payslip ready — {slip.Month}",
                $"Your {slip.Month} payslip is ready. Net pay ₹{slip.Net:N0}.",
                "email", "Queued", DateTimeOffset.UtcNow));
    }
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId,
        "payroll.approved", "PayrollRun", id.ToString(), DateTimeOffset.UtcNow));
    return Results.Ok(approved);
});


// ---- Compliance reports (from a payroll run's frozen payslips) ----
app.MapGet("/api/v1/compliance/{runId:guid}/registers", (Guid runId, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    var run = store.FindPayrollRun(user.TenantId, runId);
    if (run is null) return Results.NotFound();
    var slips = store.ListPayslips(user.TenantId, runId);
    var salaries = store.ListSalaries(user.TenantId).ToDictionary(x => x.EmployeeCode);
    return Results.Ok(new
    {
        month = run.Month, status = run.Status,
        pfRegister = slips.Select(x => new { x.EmployeeCode, pfWage = Math.Min(salaries[x.EmployeeCode].MonthlyBasic, 15000), employeePf = x.Pf, employerPf = x.Pf }),
        esiRegister = slips.Where(x => x.Esi > 0).Select(x => new { x.EmployeeCode, wages = x.Gross, employeeEsi = x.Esi, employerEsi = TaxEngine.Round(x.Gross * 3.25m / 100m) }),
        ptRegister = slips.Select(x => new { x.EmployeeCode, state = salaries[x.EmployeeCode].State, amount = x.ProfessionalTax }),
        tdsRegister = slips.Select(x => new { x.EmployeeCode, gross = x.Gross, tds = x.Tds }),
        totals = new { pf = slips.Sum(x => x.Pf), esi = slips.Sum(x => x.Esi),
            pt = slips.Sum(x => x.ProfessionalTax), tds = slips.Sum(x => x.Tds), net = slips.Sum(x => x.Net) },
    });
});
app.MapGet("/api/v1/compliance/{runId:guid}/bank-file", (Guid runId, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindPayrollRun(user.TenantId, runId) is null) return Results.NotFound();
    var employees = store.ListEmployees(user.TenantId).ToDictionary(e => e.EmployeeCode);
    var lines = new List<string> { "employee_code,employee_name,net_amount,mode" };
    lines.AddRange(store.ListPayslips(user.TenantId, runId).Select(x =>
        $"{x.EmployeeCode},\"{employees[x.EmployeeCode].FullName}\",{x.Net},NEFT"));
    return Results.Text(string.Join("\n", lines), "text/csv");
});
app.MapGet("/api/v1/compliance/form16/{employeeCode}", (string employeeCode, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    var salary = store.ListSalaries(user.TenantId).FirstOrDefault(x => x.EmployeeCode == employeeCode);
    if (salary is null) return Results.NotFound();
    var rules = store.GetTaxRules(user.TenantId);
    var tax = TaxEngine.AnnualIncomeTax(rules, salary.MonthlyGross * 12, salary.Regime, salary.AnnualDeductions);
    return Results.Ok(new
    {
        employeeCode, financialYear = rules.FinancialYear, regime = salary.Regime,
        grossSalary = salary.MonthlyGross * 12, taxableIncome = tax.TaxableIncome,
        taxPayable = tax.TotalTax, tdsDeducted = TaxEngine.Round(tax.TotalTax / 12m) * 12,
        note = "Form 16 Part B data preview — final certificate after 24Q filing.",
    });
});

// ---- Marketplace + public API ----
app.MapGet("/api/v1/marketplace/apps", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var installed = store.ListInstalls(user.TenantId).Where(i => i.Status == "Installed")
        .Select(i => i.AppId).ToHashSet();
    return Results.Ok(MarketplaceCatalogue.Apps.Select(a => new
        { a.Id, a.Name, a.Category, a.Description, a.Scopes, installed = installed.Contains(a.Id) }));
});
app.MapPost("/api/v1/marketplace/apps/{appId}/install", (string appId, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.TenantAdmin, out var user);
    if (gate != Results.Empty) return gate;
    if (MarketplaceCatalogue.Apps.All(a => a.Id != appId)) return Results.NotFound();
    var install = new TenantAppInstall(Guid.NewGuid(), user.TenantId, appId, "Installed", DateTimeOffset.UtcNow);
    store.SaveInstall(install);
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId,
        $"marketplace.install.{appId}", "MarketplaceApp", appId, DateTimeOffset.UtcNow));
    return Results.Ok(install);
});
app.MapPost("/api/v1/marketplace/api-keys", (ApiKeyRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.TenantAdmin, out var user);
    if (gate != Results.Empty) return gate;
    var raw = "hcm_" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(raw)));
    var record = new ApiKeyRecord(Guid.NewGuid(), user.TenantId, req.Name ?? "Integration key",
        hash, raw[..12], req.Scopes ?? ["employee.read"], DateTimeOffset.UtcNow);
    store.SaveApiKey(record);
    // Raw key shown exactly once; only its SHA-256 hash is stored.
    return Results.Ok(new { id = record.Id, name = record.Name, apiKey = raw, scopes = record.Scopes });
});
app.MapGet("/api/v1/marketplace/api-keys", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.TenantAdmin, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListApiKeys(user.TenantId)
        .Select(k => new { k.Id, k.Name, k.Prefix, k.Scopes, k.CreatedAt, k.Revoked }));
});
app.MapPost("/api/v1/marketplace/webhooks", (WebhookRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.TenantAdmin, out var user);
    if (gate != Results.Empty) return gate;
    if (!Uri.TryCreate(req.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
        return Results.BadRequest(new { error = "Webhook URL must be https." });
    var hook = new WebhookSubscription(Guid.NewGuid(), user.TenantId, req.Url,
        req.Events ?? ["payroll.approved"],
        Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());
    store.SaveWebhook(hook);
    return Results.Ok(new { hook.Id, hook.Url, hook.Events, signingSecret = hook.Secret });
});
app.MapGet("/api/v1/public/employees", (HttpContext ctx, IHcmStore store) =>
{
    var raw = ctx.Request.Headers["X-Api-Key"].ToString();
    if (raw == "") return Results.Unauthorized();
    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(raw)));
    var key = store.FindApiKeyByHash(hash);
    if (key is null || !key.Scopes.Contains("employee.read")) return Results.Unauthorized();
    return Results.Ok(store.ListEmployees(key.TenantId)
        .Select(e => new { e.EmployeeCode, e.FullName, e.Department, e.Designation, e.Status }));
});


// ---- ESS (employee self-service): only own data, via linked employee code ----
static User? DbUser(HttpContext ctx, ITokenService tokens, IHcmStore store)
{
    var auth = CurrentUser(ctx, tokens);
    return auth is null ? null : store.FindUser(auth.TenantId, auth.Email);
}
app.MapGet("/api/v1/me/profile", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var me = DbUser(ctx, tokens, store);
    if (me is null) return Results.Unauthorized();
    var emp = me.EmployeeCode is null ? null : store.FindEmployeeByCode(me.TenantId, me.EmployeeCode);
    return Results.Ok(new { me.FullName, me.Email, me.Roles, me.EmployeeCode, me.MfaEnabled, employee = emp });
});
app.MapGet("/api/v1/me/payslips", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var me = DbUser(ctx, tokens, store);
    if (me is null) return Results.Unauthorized();
    if (me.EmployeeCode is null) return Results.Ok(Array.Empty<Payslip>());
    return Results.Ok(store.ListPayslipsForEmployee(me.TenantId, me.EmployeeCode));
});
app.MapGet("/api/v1/me/notifications", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var me = DbUser(ctx, tokens, store);
    if (me is null) return Results.Unauthorized();
    return Results.Ok(store.ListNotifications(me.TenantId, me.Email));
});

// ---- MFA (TOTP) ----
app.MapPost("/api/v1/me/mfa/enroll", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var me = DbUser(ctx, tokens, store);
    if (me is null) return Results.Unauthorized();
    var secret = Totp.NewSecret();
    store.UpdateUser(me with { TotpSecret = secret, MfaEnabled = false });
    return Results.Ok(new { secret,
        otpauth = $"otpauth://totp/IndiaHCM:{me.Email}?secret={secret}&issuer=IndiaHCM" });
});
app.MapPost("/api/v1/me/mfa/verify", (MfaVerifyRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var me = DbUser(ctx, tokens, store);
    if (me is null) return Results.Unauthorized();
    if (me.TotpSecret is null || !Totp.Verify(me.TotpSecret, req.Code))
        return Results.BadRequest(new { error = "Invalid code." });
    store.UpdateUser(me with { MfaEnabled = true });
    store.AddAudit(new AuditEntry(Guid.NewGuid(), me.TenantId, me.Id,
        "mfa.enabled", "User", me.Id.ToString(), DateTimeOffset.UtcNow));
    return Results.Ok(new { mfaEnabled = true });
});


// ---- Refresh tokens (rotating, hashed at rest) ----
app.MapPost("/api/v1/auth/refresh", (RefreshRequest req, ITokenService tokens, IHcmStore store) =>
{
    var record = store.FindRefreshToken(HashToken(req.RefreshToken));
    if (record is null || record.ExpiresAt < DateTimeOffset.UtcNow)
        return Results.Json(new { error = "Invalid or expired refresh token." }, statusCode: 401);
    var user = store.FindUserById(record.TenantId, record.UserId);
    var tenant = store.FindTenant(record.TenantId);
    if (user is null || tenant is null) return Results.Unauthorized();
    store.SaveRefreshToken(record with { Revoked = true }); // rotation: old token dies
    return Results.Ok(AuthResponse(tenant, user, tokens, store));
}).RequireRateLimiting("auth");
app.MapPost("/api/v1/auth/logout", (RefreshRequest req, IHcmStore store) =>
{
    var record = store.FindRefreshToken(HashToken(req.RefreshToken));
    if (record is not null) store.SaveRefreshToken(record with { Revoked = true });
    return Results.Ok(new { loggedOut = true });
});

// ---- SSO (OIDC authorization code flow) ----
// Config: Sso:Authority, Sso:ClientId, Sso:ClientSecret, Sso:RedirectUri
app.MapGet("/api/v1/auth/sso/{tenantSlug}/login", (string tenantSlug, HttpContext ctx, IConfiguration config, IHcmStore store) =>
{
    var authority = config["Sso:Authority"]; var clientId = config["Sso:ClientId"];
    var redirect = config["Sso:RedirectUri"];
    if (authority is null || clientId is null || redirect is null)
        return Results.Json(new { error = "SSO is not configured." }, statusCode: 501);
    if (store.FindTenantBySlug(tenantSlug) is null) return Results.NotFound();
    var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    ctx.Response.Cookies.Append("sso_state", $"{tenantSlug}:{state}",
        new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromMinutes(10) });
    var url = $"{authority.TrimEnd('/')}/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
        $"&redirect_uri={Uri.EscapeDataString(redirect)}&scope=openid%20email%20profile&state={state}";
    return Results.Redirect(url);
});
app.MapGet("/api/v1/auth/sso/callback", async (string code, string state, HttpContext ctx,
    IConfiguration config, IHcmStore store, ITokenService tokens) =>
{
    var authority = config["Sso:Authority"]; var clientId = config["Sso:ClientId"];
    var secret = config["Sso:ClientSecret"]; var redirect = config["Sso:RedirectUri"];
    if (authority is null || clientId is null || secret is null || redirect is null)
        return Results.Json(new { error = "SSO is not configured." }, statusCode: 501);
    var cookie = ctx.Request.Cookies["sso_state"] ?? "";
    var parts = cookie.Split(':');
    if (parts.Length != 2 || parts[1] != state)
        return Results.BadRequest(new { error = "Invalid SSO state." });
    var tenant = store.FindTenantBySlug(parts[0]);
    if (tenant is null) return Results.NotFound();
    var discovery = new ConfigurationManager<OpenIdConnectConfiguration>(
        $"{authority.TrimEnd('/')}/.well-known/openid-configuration",
        new OpenIdConnectConfigurationRetriever());
    var oidc = await discovery.GetConfigurationAsync(CancellationToken.None);
    using var http = new HttpClient();
    var tokenResponse = await http.PostAsync(oidc.TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["grant_type"] = "authorization_code", ["code"] = code,
        ["redirect_uri"] = redirect, ["client_id"] = clientId, ["client_secret"] = secret,
    }));
    if (!tokenResponse.IsSuccessStatusCode) return Results.Unauthorized();
    var payload = System.Text.Json.JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
    var idToken = payload.RootElement.GetProperty("id_token").GetString()!;
    var handler = new JwtSecurityTokenHandler();
    var principal = handler.ValidateToken(idToken, new TokenValidationParameters
    {
        ValidIssuer = oidc.Issuer, ValidAudience = clientId,
        IssuerSigningKeys = oidc.SigningKeys, ValidateLifetime = true,
    }, out _);
    var email = principal.FindFirst("email")?.Value;
    var user = email is null ? null : store.FindUser(tenant.Id, email);
    if (user is null) return Results.Json(new { error = "No user for this email in the workspace." }, statusCode: 403);
    return Results.Ok(AuthResponse(tenant, user, tokens, store));
});

// ---- Notification dispatch (SMTP) ----
// Config: Smtp:Host, Smtp:Port, Smtp:User, Smtp:Password, Smtp:From
app.MapPost("/api/v1/notifications/dispatch", (HttpContext ctx, ITokenService tokens,
    IHcmStore store, IConfiguration config) =>
{
    var gate = Require(ctx, tokens, Permissions.TenantAdmin, out var user);
    if (gate != Results.Empty) return gate;
    var queued = store.ListNotifications(user.TenantId).Where(n => n.Status == "Queued").ToList();
    var host = config["Smtp:Host"];
    if (host is null)
        return Results.Ok(new { queued = queued.Count, sent = 0, note = "SMTP not configured; notifications stay queued." });
    var sent = 0; var failed = 0;
    using var smtp = new SmtpClient(host, config.GetValue("Smtp:Port", 587))
    {
        EnableSsl = true,
        Credentials = new NetworkCredential(config["Smtp:User"], config["Smtp:Password"]),
    };
    foreach (var n in queued)
    {
        try
        {
            smtp.Send(new MailMessage(config["Smtp:From"] ?? "no-reply@example.com",
                n.RecipientEmail, n.Subject, n.Body));
            store.MarkNotificationSent(user.TenantId, n.Id, "Sent"); sent++;
        }
        catch { store.MarkNotificationSent(user.TenantId, n.Id, "Failed"); failed++; }
    }
    return Results.Ok(new { queued = queued.Count, sent, failed });
});


// ---- Holidays, shifts, regularization, salary structure ----
app.MapGet("/api/v1/holidays", (HttpContext ctx, ITokenService tokens, IHcmStore store, int? year) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListHolidays(user.TenantId, year));
});
app.MapPost("/api/v1/holidays/seed-india/{year:int}", (int year, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    foreach (var (date, name) in IndiaHolidays.ForYear(year))
        if (store.ListHolidays(user.TenantId, year).All(h => h.Date != date || h.Name != name))
            store.SaveHoliday(new Holiday(Guid.NewGuid(), user.TenantId, date, name));
    return Results.Ok(store.ListHolidays(user.TenantId, year));
});
app.MapPost("/api/v1/holidays", (HolidayRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    var holiday = new Holiday(Guid.NewGuid(), user.TenantId, req.Date, req.Name, req.Kind ?? "Public");
    store.SaveHoliday(holiday);
    return Results.Created($"/api/v1/holidays/{holiday.Id}", holiday);
});
app.MapGet("/api/v1/shifts", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListShifts(user.TenantId));
});
app.MapPost("/api/v1/shifts", (ShiftRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    var shift = new Shift(Guid.NewGuid(), user.TenantId, req.Name, req.Start, req.End, req.GraceMinutes ?? 15);
    store.SaveShift(shift);
    return Results.Created($"/api/v1/shifts/{shift.Id}", shift);
});
app.MapPost("/api/v1/attendance/regularize", (RegularizeRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindEmployeeByCode(user.TenantId, req.EmployeeCode) is null) return Results.NotFound();
    var item = new AttendanceRegularization(Guid.NewGuid(), user.TenantId,
        req.EmployeeCode, req.Date, req.Reason, "Pending");
    store.SaveRegularization(item);
    return Results.Created($"/api/v1/attendance/regularize/{item.Id}", item);
});
app.MapPost("/api/v1/attendance/regularize/{id:guid}/decision", (Guid id, DecisionRequest req,
    HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.LeaveApprove, out var user);
    if (gate != Results.Empty) return gate;
    var item = store.FindRegularization(user.TenantId, id);
    if (item is null) return Results.NotFound();
    if (item.Status != "Pending") return Results.Conflict(new { error = $"Already {item.Status}." });
    var updated = item with { Status = req.Decision };
    store.SaveRegularization(updated);
    if (req.Decision == "Approved")
    {
        var existing = store.FindAttendance(user.TenantId, item.EmployeeCode, item.Date);
        store.SaveAttendance(new AttendanceRecord(existing?.Id ?? Guid.NewGuid(), user.TenantId,
            item.EmployeeCode, item.Date,
            new DateTimeOffset(item.Date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.FromHours(5.5)),
            new DateTimeOffset(item.Date.ToDateTime(new TimeOnly(18, 0)), TimeSpan.FromHours(5.5)),
            "Present", "Regularized"));
    }
    return Results.Ok(updated);
});
app.MapPost("/api/v1/payroll/structure", (StructureRequest req, HttpContext ctx, ITokenService tokens) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out _);
    if (gate != Results.Empty) return gate;
    if (req.AnnualCtc <= 0) return Results.BadRequest(new { error = "Annual CTC must be positive." });
    return Results.Ok(new SalaryStructure(req.AnnualCtc,
        req.BasicPercent ?? 40, req.HraPercentOfBasic ?? 50).Breakup());
});
app.MapGet("/api/v1/leave/accrual/{employeeCode}", (string employeeCode, HttpContext ctx,
    ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var emp = store.FindEmployeeByCode(user.TenantId, employeeCode);
    if (emp is null) return Results.NotFound();
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var start = emp.JoiningDate.Year == today.Year ? emp.JoiningDate : new DateOnly(today.Year, 1, 1);
    var months = Math.Max(0, (today.Year - start.Year) * 12 + today.Month - start.Month + 1);
    var used = store.ListLeave(user.TenantId)
        .Where(l => l.EmployeeCode == employeeCode && l.Status == "Approved")
        .GroupBy(l => l.LeaveType).ToDictionary(g => g.Key, g => g.Sum(l => l.Days));
    return Results.Ok(LeavePolicy.AnnualQuota.Select(q => new
    {
        leaveType = q.Key, annualQuota = q.Value,
        accrued = Math.Round(q.Value * months / 12m, 1),
        used = used.GetValueOrDefault(q.Key),
        balance = Math.Round(q.Value * months / 12m, 1) - used.GetValueOrDefault(q.Key),
    }));
});


// ---- Performance, documents, expenses ----
app.MapPost("/api/v1/goals", (GoalRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindEmployeeByCode(user.TenantId, req.EmployeeCode) is null) return Results.NotFound();
    var totalWeight = store.ListGoals(user.TenantId, req.EmployeeCode)
        .Where(g => g.Status == "Active").Sum(g => g.Weightage) + req.Weightage;
    if (totalWeight > 100) return Results.BadRequest(new { error = $"Goal weightage would exceed 100% (now {totalWeight}%)." });
    var goal = new Goal(Guid.NewGuid(), user.TenantId, req.EmployeeCode, req.Title,
        req.Description ?? "", req.Weightage, 0, "Active", req.DueDate);
    store.SaveGoal(goal);
    return Results.Created($"/api/v1/goals/{goal.Id}", goal);
});
app.MapGet("/api/v1/goals", (HttpContext ctx, ITokenService tokens, IHcmStore store, string? employeeCode) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListGoals(user.TenantId, employeeCode));
});
app.MapPost("/api/v1/goals/{id:guid}/progress", (Guid id, ProgressRequest req,
    HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var goal = store.FindGoal(user.TenantId, id);
    if (goal is null) return Results.NotFound();
    var progress = Math.Clamp(req.Progress, 0, 100);
    var updated = goal with { Progress = progress, Status = progress == 100 ? "Completed" : "Active" };
    store.SaveGoal(updated);
    return Results.Ok(updated);
});
app.MapPost("/api/v1/reviews", (ReviewRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (req.SelfRating is < 0 or > 5 || req.ManagerRating is < 0 or > 5)
        return Results.BadRequest(new { error = "Ratings must be 0-5." });
    var review = new PerformanceReview(Guid.NewGuid(), user.TenantId, req.EmployeeCode,
        req.Cycle, req.SelfRating, req.ManagerRating, req.Comments ?? "", "Submitted");
    store.SaveReview(review);
    return Results.Created($"/api/v1/reviews/{review.Id}", review);
});
app.MapGet("/api/v1/reviews", (HttpContext ctx, ITokenService tokens, IHcmStore store, string? employeeCode) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListReviews(user.TenantId, employeeCode));
});
app.MapPost("/api/v1/documents", (DocumentRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindEmployeeByCode(user.TenantId, req.EmployeeCode) is null) return Results.NotFound();
    // Only the masked number is stored — raw PAN/Aadhaar never persists.
    var doc = new EmployeeDocument(Guid.NewGuid(), user.TenantId, req.EmployeeCode,
        req.DocType, Masking.Mask(req.Number), req.FileName ?? "", "PendingVerification");
    store.SaveDocument(doc);
    return Results.Created($"/api/v1/documents/{doc.Id}", doc);
});
app.MapGet("/api/v1/documents", (HttpContext ctx, ITokenService tokens, IHcmStore store, string? employeeCode) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListDocuments(user.TenantId, employeeCode));
});
app.MapPost("/api/v1/expenses", (ExpenseRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    if (req.Amount <= 0) return Results.BadRequest(new { error = "Amount must be positive." });
    if (store.FindEmployeeByCode(user.TenantId, req.EmployeeCode) is null) return Results.NotFound();
    var claim = new ExpenseClaim(Guid.NewGuid(), user.TenantId, req.EmployeeCode,
        req.Category, req.Amount, req.ExpenseDate, req.Description ?? "", "Pending");
    store.SaveExpense(claim);
    return Results.Created($"/api/v1/expenses/{claim.Id}", claim);
});
app.MapGet("/api/v1/expenses", (HttpContext ctx, ITokenService tokens, IHcmStore store, string? employeeCode) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var items = store.ListExpenses(user.TenantId, employeeCode);
    return Results.Ok(new
    {
        items,
        pendingTotal = items.Where(e => e.Status == "Pending").Sum(e => e.Amount),
        approvedTotal = items.Where(e => e.Status == "Approved").Sum(e => e.Amount),
    });
});
app.MapPost("/api/v1/expenses/{id:guid}/decision", (Guid id, DecisionRequest req,
    HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.LeaveApprove, out var user);
    if (gate != Results.Empty) return gate;
    var claim = store.FindExpense(user.TenantId, id);
    if (claim is null) return Results.NotFound();
    if (claim.Status != "Pending") return Results.Conflict(new { error = $"Already {claim.Status}." });
    var updated = claim with { Status = req.Decision };
    store.SaveExpense(updated);
    var emp = store.FindEmployeeByCode(user.TenantId, claim.EmployeeCode);
    if (emp is not null)
        store.AddNotification(new Notification(Guid.NewGuid(), user.TenantId, emp.Email,
            $"Expense {req.Decision.ToLowerInvariant()}",
            $"Your {claim.Category} claim of ₹{claim.Amount:N0} was {req.Decision.ToLowerInvariant()}.",
            "email", "Queued", DateTimeOffset.UtcNow));
    return Results.Ok(updated);
});


// ---- Recruitment (ATS), assets, analytics ----
app.MapPost("/api/v1/jobs", (JobRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    var job = new JobOpening(Guid.NewGuid(), user.TenantId, req.Title, req.Department,
        req.Location ?? "", Math.Max(1, req.Openings ?? 1), "Open");
    store.SaveJob(job);
    return Results.Created($"/api/v1/jobs/{job.Id}", job);
});
app.MapGet("/api/v1/jobs", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListJobs(user.TenantId).Select(j => new
    {
        job = j,
        pipeline = store.ListCandidates(user.TenantId, j.Id)
            .GroupBy(c => c.Stage).ToDictionary(g => g.Key, g => g.Count()),
    }));
});
app.MapPost("/api/v1/jobs/{jobId:guid}/candidates", (Guid jobId, CandidateRequest req,
    HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindJob(user.TenantId, jobId) is null) return Results.NotFound();
    var candidate = new Candidate(Guid.NewGuid(), user.TenantId, jobId, req.Name,
        req.Email.ToLowerInvariant(), "Applied", req.ExpectedCtc ?? 0);
    store.SaveCandidate(candidate);
    return Results.Created($"/api/v1/candidates/{candidate.Id}", candidate);
});
app.MapPost("/api/v1/candidates/{id:guid}/stage", (Guid id, StageRequest req,
    HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (!CandidateStages.All.Contains(req.Stage))
        return Results.BadRequest(new { error = $"Stage must be one of: {string.Join(", ", CandidateStages.All)}" });
    var candidate = store.FindCandidate(user.TenantId, id);
    if (candidate is null) return Results.NotFound();
    var updated = candidate with { Stage = req.Stage };
    store.SaveCandidate(updated);
    object? onboarding = null;
    if (req.Stage == "Hired")
    {
        var job = store.FindJob(user.TenantId, candidate.JobId);
        var item = new OnboardingCase(Guid.NewGuid(), user.TenantId, candidate.Name,
            candidate.Email, job?.Department ?? "", job?.Title ?? "",
            req.JoiningDate ?? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14),
            "Invited", Onboarding.DefaultChecklist, []);
        store.SaveOnboarding(item);
        onboarding = item;
    }
    return Results.Ok(new { candidate = updated, onboarding });
});
app.MapPost("/api/v1/assets", (AssetRequest req, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    if (store.ListAssets(user.TenantId).Any(a => a.AssetTag == req.AssetTag))
        return Results.Conflict(new { error = "Asset tag already exists." });
    var asset = new Asset(Guid.NewGuid(), user.TenantId, req.AssetTag, req.Name,
        req.Category ?? "Laptop", null, "Available");
    store.SaveAsset(asset);
    return Results.Created($"/api/v1/assets/{asset.Id}", asset);
});
app.MapGet("/api/v1/assets", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListAssets(user.TenantId));
});
app.MapPost("/api/v1/assets/{id:guid}/assign", (Guid id, AssignRequest req,
    HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeWrite, out var user);
    if (gate != Results.Empty) return gate;
    var asset = store.FindAsset(user.TenantId, id);
    if (asset is null) return Results.NotFound();
    if (req.EmployeeCode is not null && asset.Status == "Assigned")
        return Results.Conflict(new { error = $"Already assigned to {asset.AssignedTo}." });
    var updated = req.EmployeeCode is null
        ? asset with { AssignedTo = null, Status = "Available" }
        : asset with { AssignedTo = req.EmployeeCode, Status = "Assigned" };
    store.SaveAsset(updated);
    return Results.Ok(updated);
});
app.MapGet("/api/v1/analytics/overview", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var employees = store.ListEmployees(user.TenantId);
    var runs = store.ListPayrollRuns(user.TenantId);
    var leave = store.ListLeave(user.TenantId);
    return Results.Ok(new
    {
        headcount = employees.Count,
        byDepartment = employees.GroupBy(e => e.Department).ToDictionary(g => g.Key, g => g.Count()),
        byStatus = employees.GroupBy(e => e.Status).ToDictionary(g => g.Key, g => g.Count()),
        openJobs = store.ListJobs(user.TenantId).Count(j => j.Status == "Open"),
        candidatesInPipeline = store.ListCandidates(user.TenantId)
            .Count(c => c.Stage is not ("Hired" or "Rejected")),
        pendingLeave = leave.Count(l => l.Status == "Pending"),
        pendingExpenses = store.ListExpenses(user.TenantId).Count(e => e.Status == "Pending"),
        latestPayroll = runs.OrderByDescending(r => r.Month).FirstOrDefault() is { } latest
            ? new { latest.Month, latest.Status, latest.TotalGross, latest.TotalNet } : null,
        assetsAssigned = store.ListAssets(user.TenantId).Count(a => a.Status == "Assigned"),
        assetsAvailable = store.ListAssets(user.TenantId).Count(a => a.Status == "Available"),
    });
});


app.MapGet("/health/ready", (IHcmStore store) =>
{
    try { _ = store.ListEmployees(Guid.Empty); return Results.Ok(new { status = "ready" }); }
    catch { return Results.Json(new { status = "not-ready" }, statusCode: 503); }
});

// ---- AI assistant ----
// Config: Ai:Endpoint (OpenAI-compatible chat completions URL), Ai:ApiKey, Ai:Model.
// Without config, answers from tenant data with deterministic rules.
app.MapPost("/api/v1/ai/ask", async (AiAskRequest req, HttpContext ctx, ITokenService tokens,
    IHcmStore store, IConfiguration config) =>
{
    var me = DbUser(ctx, tokens, store);
    if (me is null) return Results.Unauthorized();
    var question = req.Question.Trim();
    var endpoint = config["Ai:Endpoint"]; var apiKey = config["Ai:ApiKey"];
    if (endpoint is not null && apiKey is not null)
    {
        var context = $"Tenant employees: {store.ListEmployees(me.TenantId).Count}. " +
            $"Holidays: {string.Join(", ", store.ListHolidays(me.TenantId).Select(h => $"{h.Name} {h.Date:dd-MMM}"))}. " +
            $"Leave quotas: {string.Join(", ", LeavePolicy.AnnualQuota.Select(q => $"{q.Key} {q.Value}"))}.";
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            model = config["Ai:Model"] ?? "gpt-4o-mini",
            messages = new[]
            {
                new { role = "system", content = "You are the India HCM assistant. Answer briefly using only this tenant context: " + context },
                new { role = "user", content = question },
            },
        });
        var response = await http.PostAsync(endpoint,
            new StringContent(body, Encoding.UTF8, "application/json"));
        if (!response.IsSuccessStatusCode)
            return Results.Json(new { error = "AI provider error." }, statusCode: 502);
        var payload = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var aiAnswer = payload.RootElement.GetProperty("choices")[0]
            .GetProperty("message").GetProperty("content").GetString();
        return Results.Ok(new { answer = aiAnswer, source = "ai" });
    }
    var q = question.ToLowerInvariant();
    string answer;
    if (q.Contains("leave") && me.EmployeeCode is not null)
    {
        var used = store.ListLeave(me.TenantId)
            .Where(l => l.EmployeeCode == me.EmployeeCode && l.Status == "Approved")
            .GroupBy(l => l.LeaveType).ToDictionary(g => g.Key, g => g.Sum(l => l.Days));
        answer = "Your leave balance: " + string.Join(", ", LeavePolicy.AnnualQuota
            .Select(x => $"{x.Key} {x.Value - used.GetValueOrDefault(x.Key)} of {x.Value} days left")) + ".";
    }
    else if (q.Contains("holiday"))
    {
        var upcoming = store.ListHolidays(me.TenantId)
            .Where(h => h.Date >= DateOnly.FromDateTime(DateTime.UtcNow)).Take(5).ToList();
        answer = upcoming.Count == 0 ? "No upcoming holidays in the calendar yet."
            : "Upcoming holidays: " + string.Join(", ", upcoming.Select(h => $"{h.Name} ({h.Date:dd-MMM-yyyy})")) + ".";
    }
    else if (q.Contains("payslip") || q.Contains("salary"))
    {
        var slip = me.EmployeeCode is null ? null
            : store.ListPayslipsForEmployee(me.TenantId, me.EmployeeCode).FirstOrDefault();
        answer = slip is null ? "No payslip generated for you yet."
            : $"Your latest payslip is {slip.Month}: gross ₹{slip.Gross:N0}, net ₹{slip.Net:N0}.";
    }
    else if (q.Contains("headcount") || q.Contains("employees"))
        answer = $"Your workspace has {store.ListEmployees(me.TenantId).Count} employees.";
    else
        answer = "I can answer about your leave balance, holidays, latest payslip and headcount. " +
            "Configure Ai:Endpoint/Ai:ApiKey for full AI answers.";
    return Results.Ok(new { answer, source = "rules" });
});


// ---- Reports export (CSV) ----
static string Csv(IEnumerable<string[]> rows) => string.Join("\n",
    rows.Select(r => string.Join(",", r.Select(c => $"\"{c.Replace("\"", "\"\"")}\""))));
app.MapGet("/api/v1/reports/employees.csv", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var rows = new List<string[]> { new[] { "code", "name", "email", "department", "designation", "location", "status", "joining_date" } };
    rows.AddRange(store.ListEmployees(user.TenantId).Select(e => new[]
        { e.EmployeeCode, e.FullName, e.Email, e.Department, e.Designation, e.Location, e.Status, e.JoiningDate.ToString("yyyy-MM-dd") }));
    return Results.Text(Csv(rows), "text/csv");
});
app.MapGet("/api/v1/reports/leave.csv", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var rows = new List<string[]> { new[] { "employee", "type", "from", "to", "working_days", "status" } };
    rows.AddRange(store.ListLeave(user.TenantId).Select(l => new[]
        { l.EmployeeCode, l.LeaveType, l.From.ToString("yyyy-MM-dd"), l.To.ToString("yyyy-MM-dd"), l.Days.ToString(), l.Status }));
    return Results.Text(Csv(rows), "text/csv");
});
app.MapGet("/api/v1/reports/expenses.csv", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    var rows = new List<string[]> { new[] { "employee", "category", "amount", "date", "status" } };
    rows.AddRange(store.ListExpenses(user.TenantId).Select(e => new[]
        { e.EmployeeCode, e.Category, e.Amount.ToString(), e.ExpenseDate.ToString("yyyy-MM-dd"), e.Status }));
    return Results.Text(Csv(rows), "text/csv");
});
app.MapGet("/api/v1/reports/payroll/{runId:guid}.csv", (Guid runId, HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.PayrollRead, out var user);
    if (gate != Results.Empty) return gate;
    if (store.FindPayrollRun(user.TenantId, runId) is null) return Results.NotFound();
    var rows = new List<string[]> { new[] { "employee", "month", "gross", "pf", "esi", "pt", "tds", "net" } };
    rows.AddRange(store.ListPayslips(user.TenantId, runId).Select(x => new[]
        { x.EmployeeCode, x.Month, x.Gross.ToString(), x.Pf.ToString(), x.Esi.ToString(),
          x.ProfessionalTax.ToString(), x.Tds.ToString(), x.Net.ToString() }));
    return Results.Text(Csv(rows), "text/csv");
});


// ---- Pricing & billing (Razorpay-ready) ----
app.MapGet("/api/v1/billing/plans", () => Results.Ok(PricingPlans.All));
app.MapPost("/api/v1/billing/subscribe", (SubscribeRequest req, HttpContext ctx,
    ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.TenantAdmin, out var user);
    if (gate != Results.Empty) return gate;
    var plan = PricingPlans.Find(req.PlanId);
    if (plan is null) return Results.BadRequest(new { error = "Unknown plan." });
    var headcount = Math.Max(store.ListEmployees(user.TenantId).Count, plan.MinEmployees);
    var subtotal = plan.PricePerEmployeeMonthly * headcount;
    var gst = Math.Round(subtotal * 0.18m, 2);
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var subscription = new Subscription(store.GetSubscription(user.TenantId)?.Id ?? Guid.NewGuid(),
        user.TenantId, plan.Id, headcount, "Active", today.AddMonths(1));
    store.SaveSubscription(subscription);
    var invoice = new Invoice(Guid.NewGuid(), user.TenantId,
        $"INV-{today:yyyyMM}-{store.ListInvoices(user.TenantId).Count + 1:D4}",
        plan.Id, headcount, subtotal, gst, subtotal + gst, "Issued", today);
    store.SaveInvoice(invoice);
    var tenant = store.FindTenant(user.TenantId);
    if (tenant is not null) store.UpdateTenant(tenant with { Plan = plan.Name });
    return Results.Ok(new { subscription, invoice });
});
app.MapGet("/api/v1/billing/invoices", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.TenantAdmin, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(new
    {
        subscription = store.GetSubscription(user.TenantId),
        invoices = store.ListInvoices(user.TenantId),
    });
});
app.MapPost("/api/v1/billing/invoices/{id:guid}/pay", async (Guid id, HttpContext ctx,
    ITokenService tokens, IHcmStore store, IConfiguration config) =>
{
    var gate = Require(ctx, tokens, Permissions.TenantAdmin, out var user);
    if (gate != Results.Empty) return gate;
    var invoice = store.FindInvoice(user.TenantId, id);
    if (invoice is null) return Results.NotFound();
    if (invoice.Status == "Paid") return Results.Conflict(new { error = "Already paid." });
    var keyId = config["Razorpay:KeyId"]; var keySecret = config["Razorpay:KeySecret"];
    if (keyId is null || keySecret is null)
        return Results.Ok(new { invoice, payment = "Razorpay not configured; invoice stays Issued." });
    using var http = new HttpClient();
    http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
        "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{keyId}:{keySecret}")));
    var body = System.Text.Json.JsonSerializer.Serialize(new
    {
        amount = (int)(invoice.Total * 100), currency = "INR", receipt = invoice.Number,
    });
    var response = await http.PostAsync("https://api.razorpay.com/v1/orders",
        new StringContent(body, Encoding.UTF8, "application/json"));
    if (!response.IsSuccessStatusCode)
        return Results.Json(new { error = "Razorpay order failed." }, statusCode: 502);
    var payload = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    return Results.Ok(new { invoice, razorpayOrderId = payload.RootElement.GetProperty("id").GetString(), keyId });
});
app.MapPost("/api/v1/billing/razorpay/webhook", async (HttpContext ctx, IHcmStore store, IConfiguration config) =>
{
    var secret = config["Razorpay:WebhookSecret"];
    using var reader = new StreamReader(ctx.Request.Body);
    var raw = await reader.ReadToEndAsync();
    if (secret is not null)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        if (!string.Equals(expected, ctx.Request.Headers["X-Razorpay-Signature"].ToString(),
                StringComparison.OrdinalIgnoreCase))
            return Results.Unauthorized();
    }
    var payload = System.Text.Json.JsonDocument.Parse(raw);
    if (payload.RootElement.TryGetProperty("event", out var ev) && ev.GetString() == "payment.captured")
    {
        var receipt = payload.RootElement.GetProperty("payload").GetProperty("payment")
            .GetProperty("entity").GetProperty("notes").GetProperty("invoice").GetString();
        // Invoice lookup across tenants is by unique number+tenant in production routing;
        // here the note carries tenantId:invoiceId.
        var parts = (receipt ?? "").Split(':');
        if (parts.Length == 2 && Guid.TryParse(parts[0], out var tenantId) && Guid.TryParse(parts[1], out var invoiceId))
        {
            var invoice = store.FindInvoice(tenantId, invoiceId);
            if (invoice is not null) store.SaveInvoice(invoice with { Status = "Paid" });
        }
    }
    return Results.Ok(new { received = true });
});

app.MapGet("/api/v1/audit", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.AuditRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListAudit(user.TenantId));
});

static string HashToken(string raw) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
static string IssueRefreshToken(IHcmStore store, User user)
{
    var raw = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    store.SaveRefreshToken(new RefreshToken(Guid.NewGuid(), user.TenantId, user.Id,
        HashToken(raw), DateTimeOffset.UtcNow.AddDays(14)));
    return raw;
}
static object AuthResponse(Tenant tenant, User user, ITokenService tokens, IHcmStore store) => new
{
    token = tokens.Issue(user, tenant),
    refreshToken = IssueRefreshToken(store, user),
    tenant = new { id = tenant.Id, name = tenant.Name, slug = tenant.Slug, plan = tenant.Plan },
    user = new { id = user.Id, name = user.FullName, email = user.Email, roles = user.Roles },
};

static object EmployeeResponse(Employee e) => new
{
    id = e.Id, tenantId = e.TenantId, employeeCode = e.EmployeeCode, fullName = e.FullName,
    email = e.Email, department = e.Department, designation = e.Designation, joiningDate = e.JoiningDate,
    phone = e.Phone, location = e.Location, managerEmployeeCode = e.ManagerEmployeeCode,
    employmentType = e.EmploymentType, status = e.Status, grade = e.Grade,
};

app.Run();

public sealed record SignupRequest(string CompanyName, string AdminName, string Email, string Password);
public sealed record LoginRequest(string TenantSlug, string Email, string Password, string? MfaCode = null);
public sealed record CreateEmployeeRequest(string EmployeeCode, string FullName, string Email,
    string? Department, string? Designation, DateOnly? JoiningDate,
    string? Phone = null, string? Location = null, string? ManagerEmployeeCode = null, string? Grade = null);
public sealed record StatusRequest(string Status);
public sealed record NameRequest(string Name);
public sealed record LocationRequest(string Name, string? City, string? State);

public partial class Program { } // for WebApplicationFactory in tests

public sealed record OnboardingRequest(string CandidateName, string Email, string? Department, string? Designation, DateOnly? JoiningDate);
public sealed record ChecklistRequest(string Item, bool Done);
public sealed record JoinRequest(string EmployeeCode);
public sealed record ClockRequest(string EmployeeCode, string? Source);
public sealed record LeaveRequestBody(string EmployeeCode, string LeaveType, DateOnly From, DateOnly To, string? Reason);
public sealed record DecisionRequest(string Decision);

public sealed record TaxCalcRequest(decimal AnnualGross, string? Regime, decimal? AnnualDeductions);
public sealed record SalaryRequest(string EmployeeCode, decimal MonthlyBasic, decimal MonthlyHra,
    decimal MonthlyAllowances, string? State, string? Regime, decimal? AnnualDeductions);
public sealed record PayrollRunRequest(string? Month);

public sealed record ApiKeyRequest(string? Name, string[]? Scopes);
public sealed record WebhookRequest(string Url, string[]? Events);

public sealed record MfaVerifyRequest(string Code);

public sealed record RefreshRequest(string RefreshToken);

public sealed record HolidayRequest(DateOnly Date, string Name, string? Kind);
public sealed record ShiftRequest(string Name, TimeOnly Start, TimeOnly End, int? GraceMinutes);
public sealed record RegularizeRequest(string EmployeeCode, DateOnly Date, string Reason);
public sealed record StructureRequest(decimal AnnualCtc, decimal? BasicPercent, decimal? HraPercentOfBasic);

public sealed record GoalRequest(string EmployeeCode, string Title, string? Description, int Weightage, DateOnly DueDate);
public sealed record ProgressRequest(int Progress);
public sealed record ReviewRequest(string EmployeeCode, string Cycle, int SelfRating, int ManagerRating, string? Comments);
public sealed record DocumentRequest(string EmployeeCode, string DocType, string Number, string? FileName);
public sealed record ExpenseRequest(string EmployeeCode, string Category, decimal Amount, DateOnly ExpenseDate, string? Description);

public sealed record JobRequest(string Title, string Department, string? Location, int? Openings);
public sealed record CandidateRequest(string Name, string Email, decimal? ExpectedCtc);
public sealed record StageRequest(string Stage, DateOnly? JoiningDate);
public sealed record AssetRequest(string AssetTag, string Name, string? Category);
public sealed record AssignRequest(string? EmployeeCode);

public sealed record AiAskRequest(string Question);

public sealed record SubscribeRequest(string PlanId);
