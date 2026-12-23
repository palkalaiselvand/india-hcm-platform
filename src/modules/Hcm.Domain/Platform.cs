namespace Hcm.Domain;

public sealed record Notification(Guid Id, Guid TenantId, string RecipientEmail, string Subject,
    string Body, string Channel, string Status, DateTimeOffset CreatedAt) : ITenantOwned
{
    public DateTimeOffset? ReadAt { get; init; }
}

// ---- Marketplace ----
public sealed record MarketplaceApp(string Id, string Name, string Category, string Description, string[] Scopes);
public sealed record TenantAppInstall(Guid Id, Guid TenantId, string AppId, string Status, DateTimeOffset InstalledAt) : ITenantOwned;
public sealed record ApiKeyRecord(Guid Id, Guid TenantId, string Name, string KeyHash, string Prefix,
    IReadOnlyList<string> Scopes, DateTimeOffset CreatedAt, bool Revoked = false) : ITenantOwned
{
    public DateTimeOffset? LastUsedAt { get; init; }
}
public static class ApiKeyScopes
{
    /// <summary>Only scopes an endpoint actually checks. Add one here when a public endpoint needs it.</summary>
    public static readonly string[] All = ["employee.read"];
}
public sealed record WebhookSubscription(Guid Id, Guid TenantId, string Url, IReadOnlyList<string> Events,
    string Secret, bool Active = true) : ITenantOwned;
public static class MarketplaceCatalogue
{
    public static readonly MarketplaceApp[] Apps =
    [
        new("tally", "TallyPrime", "Accounting", "Sends the payroll journal after each run.", ["payroll.read"]),
        new("zoho-books", "Zoho Books", "Accounting", "Syncs salary expenses and TDS payable.", ["payroll.read"]),
        new("biometric-sync", "Biometric devices", "Attendance", "Brings in punches from door devices.", ["attendance.write"]),
        new("bgv", "Background checks", "Hiring", "Checks PAN, education and past jobs.", ["employee.read"]),
        new("bank-payouts", "Bank payouts", "Payments", "Pays salaries by NEFT or IMPS.", ["payroll.read"]),
        new("slack-notify", "Slack", "Messages", "Sends leave and payday updates.", ["leave.read"]),
    ];
}

// ---- Billing ----
public sealed record PricingPlan(string Id, string Name, decimal PricePerEmployeeMonthly,
    string[] Features, int MinEmployees);
public static class PricingPlans
{
    public const decimal GstPercent = 18;
    public static readonly PricingPlan[] All =
    [
        new("starter", "Starter", 49, ["People and org chart", "Leave", "Employee app"], 1),
        new("growth", "Growth", 99, ["Everything in Starter", "Payroll and tax rules", "Compliance", "Integrations"], 10),
        new("enterprise", "Enterprise", 199, ["Everything in Growth", "Single sign-on", "Hiring and reviews", "Priority support"], 50),
    ];
    public static PricingPlan? Find(string? id) =>
        All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}
public sealed record Subscription(Guid Id, Guid TenantId, string PlanId, int EmployeeCount,
    string Status, DateOnly CurrentPeriodEnd) : ITenantOwned;
public sealed record Invoice(Guid Id, Guid TenantId, string Number, string PlanId,
    int EmployeeCount, decimal Subtotal, decimal Gst, decimal Total,
    string Status, DateOnly IssuedOn) : ITenantOwned
{
    /// <summary>Razorpay order raised for this invoice. A webhook must quote the same order to mark it paid.</summary>
    public string? PaymentOrderId { get; init; }
    public string? PaymentId { get; init; }
    public DateTimeOffset? PaidAt { get; init; }
}
