using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Hcm.Application;
using Hcm.Domain;
using Hcm.Infrastructure;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;

namespace Hcm.Api;

/// <summary>Service registration and the checks that must pass before the API accepts a request.</summary>
public static class Setup
{
    public const string AuthLimit = "auth";

    public static async Task AddHcm(this WebApplicationBuilder builder)
    {
        var (config, services, environment) = (builder.Configuration, builder.Services, builder.Environment);
        var connection = config.GetConnectionString("Hcm");
        var usesPostgres = !string.IsNullOrWhiteSpace(connection);

        if (usesPostgres)
        {
            var directory = Migrator.FindDirectory(config["MigrationsDir"], Directory.GetCurrentDirectory(), environment.ContentRootPath, AppContext.BaseDirectory);
            await Migrator.Run(connection!, config.GetConnectionString("HcmMigrations"), directory);
            services.AddSingleton(_ => NpgsqlDataSource.Create(connection!));
            services.AddSingleton<IHcmStore, PostgresHcmStore>();
        }
        else services.AddSingleton<IHcmStore, InMemoryHcmStore>();
        AddModuleStores(services);

        // Built now, so a missing or published key stops startup instead of the first sign-in.
        var throwaway = environment.IsDevelopment() || environment.IsEnvironment("Testing");
        services.AddSingleton<ITokenService>(new JwtTokenService(Key("Auth:SigningKey", throwaway)));
        // With a database, a random key would make every stored number unreadable after a restart.
        services.AddSingleton<ISecretBox>(new AesSecretBox(Key("Security:DataKey", throwaway && !usesPostgres)));
        string Key(string setting, bool allowRandom) => string.IsNullOrWhiteSpace(config[setting]) && allowRandom
            ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)) : config[setting] ?? "";

        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<Notifier>();
        services.AddSingleton<TenantOnboardingService>();
        services.AddSingleton<AuthService>();
        services.AddSingleton<UserService>();
        services.AddSingleton<EmployeeImportService>();
        services.AddSingleton<PayrollService>();
        services.AddSingleton<PayrollFlow>();
        services.AddSingleton<ComplianceService>();
        services.AddSingleton<ChangeService>();
        services.AddSingleton<TimeService>();
        services.AddSingleton<ExpenseService>();

        var smtp = new SmtpEmailSender(new(config["Smtp:Host"], config.GetValue("Smtp:Port", 587), config["Smtp:User"], config["Smtp:Password"],
            config["Smtp:From"] ?? "no-reply@example.com", config.GetValue("Smtp:UseTls", true)));
        services.AddSingleton<IEmailSender>(smtp);
        if (smtp.IsConfigured && !environment.IsEnvironment("Testing")) services.AddHostedService<NotificationDispatcher>();
        services.AddHttpClient();
        services.AddSingleton<IPaymentGateway>(sp => new RazorpayGateway(new(config["Razorpay:KeyId"], config["Razorpay:KeySecret"], config["Razorpay:WebhookSecret"]),
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("razorpay")));
        services.AddSingleton(sp => new AssistantClient(new(config["Ai:Endpoint"], config["Ai:ApiKey"], config["Ai:Model"] ?? "gpt-4o-mini"),
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("assistant")));
        services.AddSingleton<SsoClient>();
        services.AddSingleton<Links>();
        services.AddSingleton<Endpoints.Sessions>();

        services.AddAccess();
        services.AddExceptionHandler<ErrorHandler>();
        services.AddProblemDetails();
        services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
        services.AddRateLimiter(Limits);
        services.AddCors(o => o.AddDefaultPolicy(p =>
        {
            var origins = config.GetSection("Cors:Origins").Get<string[]>();
            if (origins is { Length: > 0 }) p.WithOrigins(origins);
            else if (environment.IsDevelopment()) p.SetIsOriginAllowed(o => new Uri(o).IsLoopback);
            p.AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Content-Disposition");
        }));
    }

    private static void AddModuleStores(IServiceCollection services)
    {
        services.AddSingleton<ITenantStore>(sp => sp.GetRequiredService<IHcmStore>());
        services.AddSingleton<IUserStore>(sp => sp.GetRequiredService<IHcmStore>());
        services.AddSingleton<IPeopleStore>(sp => sp.GetRequiredService<IHcmStore>());
        services.AddSingleton<ITimeStore>(sp => sp.GetRequiredService<IHcmStore>());
        services.AddSingleton<IPayrollStore>(sp => sp.GetRequiredService<IHcmStore>());
        services.AddSingleton<ITalentStore>(sp => sp.GetRequiredService<IHcmStore>());
        services.AddSingleton<IPlatformStore>(sp => sp.GetRequiredService<IHcmStore>());
        services.AddSingleton<IAuditStore>(sp => sp.GetRequiredService<IHcmStore>());
    }

    private static void Limits(RateLimiterOptions options)
    {
        options.OnRejected = async (context, ct) =>
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await context.HttpContext.Response.WriteAsJsonAsync(new { error = "Too many tries. Wait a minute and try again." }, ct);
        };
        // Signed-in people are counted one by one. A whole office can share one address.
        static string? Person(HttpContext c) => c.User.FindFirstValue(ClaimTypes.NameIdentifier);
        static string Address(HttpContext c) => c.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        static RateLimitPartition<string> PerMinute(string key, int limit) => RateLimitPartition.GetFixedWindowLimiter(key,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) });
        options.AddPolicy(AuthLimit, c => Person(c) is { } id ? PerMinute(id, 20) : PerMinute(Address(c), 60));
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(c => Person(c) is { } id ? PerMinute(id, 600) : PerMinute(Address(c), 1200));
    }
}

/// <summary>Addresses of web screens that emails and sign-in redirects point to.</summary>
public sealed class Links(IConfiguration config)
{
    private readonly string _web = (config["App:WebUrl"] ?? config.GetSection("Cors:Origins").Get<string[]>()?.FirstOrDefault() ?? "http://localhost:3000").TrimEnd('/');
    // The token goes after #, which browsers never send to a server, so it stays out of access logs.
    public string Invite(string token) => $"{_web}/welcome#token={token}";
    public string Reset(string token) => $"{_web}/reset#token={token}";
    public string SsoReturn(string token) => $"{_web}/login#sso={token}";
    public string SsoFailed(string reason) => $"{_web}/login#ssoError={Uri.EscapeDataString(reason)}";
}

/// <summary>Emails queued notifications every half minute. Runs only when SMTP is set up.</summary>
public sealed class NotificationDispatcher(IServiceProvider services, ILogger<NotificationDispatcher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                foreach (var tenant in await services.GetRequiredService<ITenantStore>().ListActiveTenants()) await Dispatch(services, tenant.Id, log, stop);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Sending notifications failed. It will be tried again."); }
        }
        while (await timer.WaitForNextTickAsync(stop));
    }

    public static async Task<(int Queued, int Sent, int Failed)> Dispatch(IServiceProvider services, Guid tenantId, ILogger log, CancellationToken ct)
    {
        var (platform, email) = (services.GetRequiredService<IPlatformStore>(), services.GetRequiredService<IEmailSender>());
        var queued = await platform.ListNotifications(tenantId, status: "Queued");
        if (!email.IsConfigured) return (queued.Count, 0, 0);
        int sent = 0, failed = 0;
        foreach (var n in queued)
        {
            // News from days ago, such as from before email was set up, would only confuse people.
            if (n.CreatedAt < DateTimeOffset.UtcNow.AddDays(-2)) { await platform.MarkNotificationSent(tenantId, n.Id, "Skipped"); continue; }
            try { await email.Send(n.RecipientEmail, n.Subject, n.Body, ct); await platform.MarkNotificationSent(tenantId, n.Id, "Sent"); sent++; }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Notification {Id} could not be emailed", n.Id);
                await platform.MarkNotificationSent(tenantId, n.Id, "Failed"); failed++;
            }
        }
        return (queued.Count, sent, failed);
    }
}
