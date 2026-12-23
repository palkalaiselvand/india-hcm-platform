using System.Security.Cryptography;
using System.Text;
using Hcm.Domain;

namespace Hcm.Application;

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

public sealed record AuthenticatedUser(Guid UserId, Guid TenantId, string Email, IReadOnlyList<string> Roles);

public interface ITokenService
{
    string Issue(User user, Tenant tenant);
    AuthenticatedUser? Validate(string token);
}

/// <summary>Encrypts personal numbers such as PAN and bank accounts before they are stored.</summary>
public interface ISecretBox
{
    string Protect(string plain);
    string Unprotect(string cipher);
    /// <summary>Keyed hash of a value, to compare two values without decrypting either.</summary>
    string Fingerprint(string plain);
}

public interface IEmailSender
{
    bool IsConfigured { get; }
    Task Send(string to, string subject, string body, CancellationToken ct = default);
}

/// <summary>Random tokens. Callers get the raw value once and store only its hash.</summary>
public static class SecureToken
{
    public static string New(int bytes = 32) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();
    public static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}

/// <summary>The person making a request, loaded from the store on every call.</summary>
public sealed record Actor(Guid UserId, Guid TenantId, string FullName, string Email, IReadOnlyList<string> Roles,
    string? EmployeeCode)
{
    public static Actor For(User u) => new(u.Id, u.TenantId, u.FullName, u.Email, u.Roles, u.EmployeeCode);
    public bool Can(string permission) => Domain.Roles.Has(Roles, permission);
    public bool Is(string? employeeCode) =>
        employeeCode is not null && string.Equals(EmployeeCode, employeeCode, StringComparison.OrdinalIgnoreCase);

    public AuditEntry Audit(string action, string entity, string entityId, string title, string detail = "") =>
        new(Guid.NewGuid(), TenantId, UserId, action, entity, entityId, DateTimeOffset.UtcNow, title, detail, FullName);
}

/// <summary>Raises payment orders and checks messages that claim to come from the payment provider.</summary>
public interface IPaymentGateway
{
    /// <summary>True only when orders can be raised and their confirmations verified.</summary>
    bool IsConfigured { get; }
    string PublicKey { get; }
    Task<string> CreateOrder(Invoice invoice, CancellationToken ct = default);
    /// <summary>The captured payment in a webhook, or null when the message is genuine but about something else.</summary>
    /// <exception cref="UnauthorizedAccessException">The signature is missing or wrong.</exception>
    CapturedPayment? ReadWebhook(string body, string? signature);
}
public sealed record CapturedPayment(Guid TenantId, Guid InvoiceId, string OrderId, string PaymentId, decimal Amount, string Currency);
