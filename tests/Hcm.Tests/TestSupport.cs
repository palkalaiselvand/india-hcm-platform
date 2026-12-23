using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hcm.Application;
using Hcm.Domain;
using Hcm.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Hcm.Tests;

/// <summary>
/// Test categories (xUnit traits):
///   Category=Unit        no HTTP, milliseconds
///   Category=Integration full HTTP pipeline via WebApplicationFactory
///   Category=Flaky       known-intermittent; excluded from the merge gate, run in a
///                        separate non-blocking CI job and tracked in docs/TESTING.md.
///                        Tag a test flaky ONLY with an issue link in a comment.
///
/// Set HCM_TEST_POSTGRES to a PostgreSQL connection string that may create databases and roles, and the
/// store tests and every integration test also run on Postgres, as the restricted role production uses.
/// </summary>
public sealed class HcmFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing"); // no demo seed, no rate limiting
        if (!TestDatabase.Available) return;
        builder.UseSetting("ConnectionStrings:Hcm", TestDatabase.App);
        builder.UseSetting("ConnectionStrings:HcmMigrations", TestDatabase.Owner);
        builder.UseSetting("Security:DataKey", TestDatabase.DataKey);
        builder.UseSetting("MigrationsDir", TestDatabase.Migrations);
    }
}

/// <summary>One migrated database for the test run, dropped when it ends.</summary>
public static class TestDatabase
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("HCM_TEST_POSTGRES");
    private const string AppPassword = "test-only-app-role";
    public const string DataKey = "test-only-data-key-0123456789-abcdefghijklmnop";
    public static bool Available => !string.IsNullOrWhiteSpace(Server);
    public static string Migrations => Migrator.FindDirectory(null, AppContext.BaseDirectory, Directory.GetCurrentDirectory(), SourceFolder());
    private static string SourceFolder([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static readonly Lazy<string> Shared = new(() =>
    {
        var owner = Create().GetAwaiter().GetResult();
        Migrator.Run(owner, null, Migrations).GetAwaiter().GetResult();
        AddAppRole(owner).GetAwaiter().GetResult();
        return owner;
    });
    /// <summary>The role that owns the tables. Row-Level Security does not apply to it.</summary>
    public static string Owner => Shared.Value;
    /// <summary>The restricted role from db/app-role.sql.</summary>
    public static string App => new NpgsqlConnectionStringBuilder(Shared.Value) { Username = "hcm_app", Password = AppPassword }.ConnectionString;

    /// <summary>A new, empty database.</summary>
    public static async Task<string> Create()
    {
        var name = $"hcm_test_{Guid.NewGuid():N}";
        await Execute(Server!, $"CREATE DATABASE {name}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            NpgsqlConnection.ClearAllPools();
            try { Execute(Server!, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)").GetAwaiter().GetResult(); } catch (NpgsqlException) { }
        };
        return new NpgsqlConnectionStringBuilder(Server!) { Database = name }.ConnectionString;
    }

    /// <summary>Runs the real db/app-role.sql. A role belongs to the whole server, so it may exist from an earlier run.</summary>
    private static async Task AddAppRole(string owner)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(Migrations, "..", "app-role.sql"));
        sql = Regex.Replace(sql, @"^CREATE ROLE hcm_app (.*?);", $"""
            SELECT pg_advisory_lock(7);
            DO $role$ BEGIN
              IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'hcm_app') THEN CREATE ROLE hcm_app $1; ELSE ALTER ROLE hcm_app $1; END IF;
            END $role$;
            SELECT pg_advisory_unlock(7);
            """, RegexOptions.Multiline).Replace(":app_password", $"'{AppPassword}'");
        await Execute(owner, sql);
    }

    public static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
    public static async Task<object?> Scalar(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}

/// <summary>Runs a store test once for each store: always in memory, and on Postgres when it is available.</summary>
public sealed class StoresAttribute : Xunit.Sdk.DataAttribute
{
    public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo testMethod) =>
        TestDatabase.Available ? [["memory"], ["postgres"]] : [["memory"]];
}

public static class Stores
{
    private static readonly Lazy<PostgresHcmStore> Postgres = new(() => new PostgresHcmStore(NpgsqlDataSource.Create(TestDatabase.App)));
    public static IHcmStore Open(string kind) => kind == "postgres" ? Postgres.Value : new InMemoryHcmStore();
}

/// <summary>A workspace with every service, for tests of business rules without HTTP.</summary>
public sealed class World
{
    public readonly InMemoryHcmStore Store = new();
    public readonly AesSecretBox Secrets = new(TestDatabase.DataKey);
    public readonly Pbkdf2PasswordHasher Hasher = new();
    public readonly Tenant Tenant = new(Guid.NewGuid(), "Acme", "acme", "Trial", DateTimeOffset.UtcNow);
    public Guid Id => Tenant.Id;
    public PayrollService Payroll { get; }
    public PayrollFlow Flow { get; }
    public ChangeService Changes { get; }
    public ComplianceService Compliance { get; }
    public TimeService Time { get; }
    public ExpenseService Expenses { get; }
    public AuthService Auth { get; }
    public UserService Users { get; }

    public World()
    {
        Store.AddTenant(Tenant).Wait();
        var notifier = new Notifier(Store);
        Payroll = new(Store, Store, Store, Store);
        Flow = new(Payroll, Store, Store, Store, Store, Store, notifier);
        Changes = new(Store, Store, Store, Store, Store, Secrets, Payroll, notifier);
        Compliance = new(Store, Store, Store, Secrets);
        Time = new(Store, Store, Store, Payroll, Store, notifier);
        Expenses = new(Store, Store, Store, notifier);
        Auth = new(Store, Store, Store, Hasher, Secrets);
        Users = new(Store, Store, Store, Hasher, Auth);
    }

    public async Task<Actor> User(string role, string? employeeCode = null)
    {
        var user = new User(Guid.NewGuid(), Id, $"{role} {employeeCode}".Trim(), $"{Guid.NewGuid():N}@acme.example", "x", [role], DateTimeOffset.UtcNow, employeeCode);
        await Store.AddUser(user);
        return Actor.For(user);
    }

    public async Task<Employee> Person(string code, decimal pay = 50000, DateOnly? joined = null, DateOnly? left = null, string state = "Karnataka", bool bank = true, string? manager = null, string regime = "New")
    {
        var e = new Employee(Guid.NewGuid(), Id, code, $"Person {code}", $"{code.ToLowerInvariant()}@acme.example", "Engineering", "Engineer", joined ?? new(2024, 4, 1),
            ManagerEmployeeCode: manager, Status: left is null ? "Active" : "Exited") { ExitDate = left };
        await Store.AddEmployee(e);
        if (pay > 0) await Salary(code, pay, e.JoiningDate, state, regime);
        if (bank) await Bank(code, $"501000{Math.Abs(code.GetHashCode()) % 100000000:D8}");
        return e;
    }

    public Task Salary(string code, decimal pay, DateOnly from, string state = "Karnataka", string regime = "New")
    {
        var (basic, hra, allowances) = SalaryRules.Split(pay);
        return Store.AddSalary(new(Guid.NewGuid(), Id, code, basic, hra, allowances, state, regime, 0) { EffectiveFrom = from, CreatedAt = DateTimeOffset.UtcNow });
    }

    public Task Bank(string code, string account) => Store.SavePayDetails(new(Guid.NewGuid(), Id, code)
    {
        BankName = "HDFC Bank", Ifsc = "HDFC0001234", AccountCipher = Secrets.Protect(account), AccountLast4 = account[^4..], AccountFingerprint = Secrets.Fingerprint("HDFC0001234" + account),
        PanCipher = Secrets.Protect("ABCDE1234F"), PanLast4 = "234F", UanCipher = Secrets.Protect("100012345678"), UanLast4 = "5678",
    });

    /// <summary>A preview for a month, without the date limits that apply to people.</summary>
    public async Task<(PayrollRun Run, IReadOnlyDictionary<string, Payslip> Slips)> Run(string month, IReadOnlyDictionary<string, string>? decisions = null)
    {
        var run = await Payroll.Prepare(Id, month, Guid.NewGuid(), "Preparer", decisions);
        return (run, (await Store.ListPayslips(Id, run.Id)).ToDictionary(s => s.EmployeeCode));
    }

    /// <summary>Runs a month and marks it as paid.</summary>
    public async Task<PayrollRun> Paid(string month)
    {
        var (run, slips) = await Run(month);
        var claims = slips.Values.SelectMany(s => s.Detail.ReimbursedClaims).ToList();
        foreach (var (from, to) in new[] { (PayrollStatus.Preview, PayrollStatus.PendingApproval), (PayrollStatus.PendingApproval, PayrollStatus.Approved), (PayrollStatus.Approved, PayrollStatus.Paid) })
            Assert.True(await Store.MovePayrollRun(run = run with { Status = to }, from, new(new AuditEntry(Guid.NewGuid(), Id, Guid.Empty, "test", "x", "x", DateTimeOffset.UtcNow), Claims: to == PayrollStatus.Approved ? null : claims)));
        return run;
    }
}

public abstract class IntegrationBase : IClassFixture<HcmFactory>
{
    protected readonly HttpClient Client;
    protected readonly HcmFactory Factory;
    private string? _token;
    private string? _slug;
    private readonly SemaphoreSlim _gate = new(1, 1);

    protected IntegrationBase(HcmFactory factory) => (Factory, Client) = (factory, factory.CreateClient(new() { AllowAutoRedirect = false }));

    public const string Password = "Correct-Horse-9";
    protected static DateOnly Today => IndiaTime.Today();
    protected static string ThisMonth => PayMonth.Of(Today);
    /// <summary>The first Monday to Friday week that starts at least this many days from today, in one month and without a national holiday.</summary>
    protected static DateOnly WorkingMonday(int daysAhead = 1) => Enumerable.Range(daysAhead, 60).Select(Today.AddDays)
        .First(d => d.DayOfWeek == DayOfWeek.Monday && d.Month == d.AddDays(4).Month && d.Year == Today.AddDays(daysAhead).Year | daysAhead > 0
            && IndiaHolidays.ForYear(d.Year).All(h => h.Date < d || h.Date > d.AddDays(4)));

    /// <summary>One fresh workspace per test; tests use unique codes inside it.</summary>
    protected async Task<string> AdminToken()
    {
        if (_token is not null) return _token;
        await _gate.WaitAsync();
        try
        {
            if (_token is not null) return _token;
            (_token, _slug) = await Signup();
            return _token;
        }
        finally { _gate.Release(); }
    }

    protected async Task<(string Token, string Slug)> Signup(string? company = null, string email = "admin@test.example")
    {
        var json = await Json(await Client.PostAsJsonAsync("/api/v1/tenants/signup", new { companyName = company ?? $"TestCo {Guid.NewGuid():N}", adminName = "Admin", email, password = Password }));
        return (json.GetProperty("token").GetString()!, json.GetProperty("tenant").GetProperty("slug").GetString()!);
    }

    protected string Slug => _slug ?? throw new InvalidOperationException("Call AdminToken first.");
    protected static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    protected async Task<HttpResponseMessage> Send(HttpMethod method, string url, object? body = null, string? token = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? await AdminToken());
        if (body is not null) req.Content = JsonContent.Create(body);
        return await Client.SendAsync(req);
    }
    protected async Task<JsonElement> Get(string url, string? token = null) => await Json(await Send(HttpMethod.Get, url, token: token));
    protected async Task<JsonElement> Post(string url, object? body = null, string? token = null) => await Json(await Send(HttpMethod.Post, url, body, token));
    protected async Task<JsonElement> Put(string url, object? body = null, string? token = null) => await Json(await Send(HttpMethod.Put, url, body, token));

    /// <summary>Sends a request that must fail, and returns the message people would see.</summary>
    protected async Task<string> Fails(HttpStatusCode expected, HttpMethod method, string url, object? body = null, string? token = null)
    {
        var res = await Send(method, url, body, token);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{method} {url} gave {(int)res.StatusCode} instead of {(int)expected}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("error").GetString()!;
    }

    protected static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{res.RequestMessage?.Method} {res.RequestMessage?.RequestUri?.PathAndQuery} gave {(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    protected async Task<string> CreateEmployee(string code, string department = "Engineering", string? manager = null, string joiningDate = "2026-01-05", string? token = null) =>
        (await Post("/api/v1/employees", new
        {
            employeeCode = code, fullName = $"Emp {code}", email = $"{code.ToLowerInvariant()}@test.example", department, designation = "Engineer", joiningDate,
            phone = "9999999999", location = "Coimbatore", managerEmployeeCode = manager, grade = "L3",
        }, token)).GetProperty("id").GetString()!;

    /// <summary>An employee who is ready to be paid.</summary>
    protected async Task<string> CreatePaidEmployee(string code, decimal pay = 80000, string? manager = null)
    {
        var id = await CreateEmployee(code, manager: manager);
        await Post("/api/v1/payroll/salaries", new { employeeCode = code, monthlyPay = pay, state = "Karnataka", regime = "New" });
        await Put($"/api/v1/employees/{id}/pay-details", new { bankName = "HDFC Bank", ifsc = "HDFC0001234", accountNumber = $"5010{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}", pan = "ABCDE1234F", uan = "100012345678" });
        return id;
    }

    /// <summary>Invites someone, accepts the invitation as them, and returns their token.</summary>
    protected async Task<string> SignInAs(string role, string? employeeCode = null)
    {
        var email = $"{Guid.NewGuid():N}@test.example";
        var invited = await Post("/api/v1/users/invite", new { fullName = $"{role} person", email, role, employeeCode });
        var url = invited.GetProperty("link").GetProperty("url").GetString()!;
        var accepted = await Json(await Client.PostAsJsonAsync("/api/v1/auth/accept-invite", new { token = url.Split("#token=")[1], password = Password }));
        return accepted.GetProperty("token").GetString()!;
    }
}
