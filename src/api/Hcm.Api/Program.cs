using Hcm.Application;
using Hcm.Domain;
using Hcm.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<IHcmStore, InMemoryHcmStore>();
builder.Services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
builder.Services.AddSingleton<ITokenService>(_ => new JwtTokenService(
    builder.Configuration["Auth:SigningKey"] ?? "dev-only-signing-key-change-me-in-production"));
builder.Services.AddSingleton<TenantOnboardingService>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<EmployeeImportService>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod())); // tighten per-environment in Phase 1

var app = builder.Build();
app.UseCors();
if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }

// Demo data: on by default for local/demo, must be off in production.
if (builder.Configuration.GetValue("SeedDemo", true))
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

app.MapPost("/api/v1/tenants/signup", (SignupRequest req, TenantOnboardingService onboarding, ITokenService tokens) =>
{
    if (string.IsNullOrWhiteSpace(req.CompanyName) || string.IsNullOrWhiteSpace(req.AdminName)
        || !req.Email.Contains('@') || req.Password.Length < 10)
        return Results.BadRequest(new { error = "Company, admin name, valid email and a 10+ character password are required." });
    try
    {
        var (tenant, admin) = onboarding.Signup(req.CompanyName, req.AdminName, req.Email, req.Password);
        return Results.Created($"/api/v1/tenants/{tenant.Slug}", AuthResponse(tenant, admin, tokens));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});

app.MapPost("/api/v1/auth/login", (LoginRequest req, AuthService auth, ITokenService tokens) =>
{
    var result = auth.Login(req.TenantSlug, req.Email, req.Password);
    // Same generic error for unknown tenant / user / password: no account enumeration.
    return result is null
        ? Results.Json(new { error = "Invalid workspace, email or password." }, statusCode: 401)
        : Results.Ok(AuthResponse(result.Value.Tenant, result.Value.User, tokens));
});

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

app.MapGet("/api/v1/audit", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.AuditRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListAudit(user.TenantId));
});

static object AuthResponse(Tenant tenant, User user, ITokenService tokens) => new
{
    token = tokens.Issue(user, tenant),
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
public sealed record LoginRequest(string TenantSlug, string Email, string Password);
public sealed record CreateEmployeeRequest(string EmployeeCode, string FullName, string Email,
    string? Department, string? Designation, DateOnly? JoiningDate,
    string? Phone = null, string? Location = null, string? ManagerEmployeeCode = null, string? Grade = null);
public sealed record StatusRequest(string Status);
public sealed record NameRequest(string Name);
public sealed record LocationRequest(string Name, string? City, string? State);

public partial class Program { } // for WebApplicationFactory in tests
