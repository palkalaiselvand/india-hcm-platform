using Hcm.Api;
using Hcm.Api.Endpoints;
using Hcm.Application;
using Hcm.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
await builder.AddHcm();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();
app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers.XFrameOptions = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    headers.CacheControl = "no-store"; // responses hold salaries and personal details
    if (!app.Environment.IsDevelopment()) headers.StrictTransportSecurity = "max-age=31536000; includeSubDomains";
    await next();
});
if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }
app.UseCors();
app.UseAuthentication();
if (!app.Environment.IsEnvironment("Testing")) app.UseRateLimiter(); // tests must not be throttled
app.UseAuthorization();

app.MapHealth();
var api = app.MapGroup("/api/v1");
api.MapAuth();
api.MapMe();
api.MapUsers();
api.MapSettings();
api.MapPeople();
api.MapTime();
api.MapApprovals();
api.MapPayroll();
api.MapTaxRules();
api.MapCompliance();
api.MapExpenses();
api.MapTalent();
api.MapPlatform();
api.MapBilling();
api.MapAssistant();

if (builder.Configuration.GetValue("SeedDemo", app.Environment.IsDevelopment()) && !app.Environment.IsEnvironment("Testing"))
    await DemoSeed.Run(app.Services);

app.Run();

public partial class Program; // for WebApplicationFactory in tests
