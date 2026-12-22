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

app.MapGet("/api/v1/employees", (HttpContext ctx, ITokenService tokens, IHcmStore store) =>
{
    var gate = Require(ctx, tokens, Permissions.EmployeeRead, out var user);
    if (gate != Results.Empty) return gate;
    return Results.Ok(store.ListEmployees(user.TenantId).Select(EmployeeResponse));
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
    var employee = new Employee(Guid.NewGuid(), user.TenantId, req.EmployeeCode.Trim(), req.FullName.Trim(),
        req.Email.Trim().ToLowerInvariant(), req.Department ?? "", req.Designation ?? "",
        req.JoiningDate ?? DateOnly.FromDateTime(DateTime.UtcNow));
    store.AddEmployee(employee);
    store.AddAudit(new AuditEntry(Guid.NewGuid(), user.TenantId, user.UserId, "employee.created",
        "Employee", employee.Id.ToString(), DateTimeOffset.UtcNow));
    return Results.Created($"/api/v1/employees/{employee.Id}", EmployeeResponse(employee));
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
};

app.Run();

public sealed record SignupRequest(string CompanyName, string AdminName, string Email, string Password);
public sealed record LoginRequest(string TenantSlug, string Email, string Password);
public sealed record CreateEmployeeRequest(string EmployeeCode, string FullName, string Email,
    string? Department, string? Designation, DateOnly? JoiningDate);

public partial class Program { } // for WebApplicationFactory in tests
