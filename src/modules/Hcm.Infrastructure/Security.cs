using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Infrastructure;

/// <summary>PBKDF2-HMAC-SHA256 with a salt for each password.</summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const int Iterations = 210_000;
    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }
    public bool Verify(string password, string hash)
    {
        var parts = hash.Split('$');
        if (parts.Length != 4 || !int.TryParse(parts[1], out var iterations)) return false;
        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

/// <summary>Checks for secrets that come from configuration.</summary>
public static class SecretKeys
{
    // Values that have been published in this repository, so anyone can sign or decrypt with them.
    private static readonly string[] Published = ["dev-only-signing-key-change-me-in-production", "change-me"];

    /// <summary>Returns the key, or throws a message that says how to set it. A weak key must stop startup, not weaken security.</summary>
    public static string Require(string? value, string setting)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{setting} is not set. Generate one with: openssl rand -base64 48");
        if (Published.Any(p => value.Contains(p, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"{setting} is a published example value. Generate one with: openssl rand -base64 48");
        if (Encoding.UTF8.GetByteCount(value) < 32)
            throw new InvalidOperationException($"{setting} must be at least 32 bytes long. Generate one with: openssl rand -base64 48");
        return value;
    }
}

/// <summary>
/// HS256 access tokens. They say who is signed in and for which workspace; roles are read from the
/// store on every request, so removing someone takes effect at once.
/// </summary>
public sealed class JwtTokenService(string signingKey, TimeSpan? lifetime = null) : ITokenService
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(30);
    private readonly byte[] _key = Encoding.UTF8.GetBytes(SecretKeys.Require(signingKey, "Auth:SigningKey"));
    private readonly TimeSpan _lifetime = lifetime ?? DefaultLifetime;

    public string Issue(User user, Tenant tenant)
    {
        var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        var now = DateTimeOffset.UtcNow;
        var payload = B64(JsonSerializer.SerializeToUtf8Bytes(new
        {
            sub = user.Id.ToString(), tenant_id = tenant.Id.ToString(), tenant_slug = tenant.Slug, email = user.Email, roles = user.Roles,
            exp = (now + _lifetime).ToUnixTimeSeconds(), iat = now.ToUnixTimeSeconds(),
        }));
        return $"{header}.{payload}.{Sign($"{header}.{payload}")}";
    }

    public AuthenticatedUser? Validate(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) return null;
        // The signature is always HMAC-SHA256 with our key. The header's "alg" is never consulted.
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Sign($"{parts[0]}.{parts[1]}")), Encoding.UTF8.GetBytes(parts[2]))) return null;
        try
        {
            using var doc = JsonDocument.Parse(UnB64(parts[1]));
            var root = doc.RootElement;
            if (root.GetProperty("exp").GetInt64() < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
            return new AuthenticatedUser(Guid.Parse(root.GetProperty("sub").GetString()!), Guid.Parse(root.GetProperty("tenant_id").GetString()!),
                root.GetProperty("email").GetString()!, root.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToList());
        }
        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private string Sign(string data) => B64(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(data)));
    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] UnB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

/// <summary>AES-256-GCM encryption for PAN, bank and similar numbers. Losing the key loses the numbers, so back it up.</summary>
public sealed class AesSecretBox : ISecretBox
{
    private const string Prefix = "v1:";
    private const int NonceSize = 12, TagSize = 16;
    private readonly byte[] _encrypt, _fingerprint;

    public AesSecretBox(string dataKey)
    {
        var key = Encoding.UTF8.GetBytes(SecretKeys.Require(dataKey, "Security:DataKey"));
        // Separate keys for the two uses, so a fingerprint says nothing about the encryption key.
        _encrypt = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, info: "hcm-encrypt-v1"u8.ToArray());
        _fingerprint = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, info: "hcm-fingerprint-v1"u8.ToArray());
    }

    public string Protect(string plain)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        var result = new byte[NonceSize + TagSize + data.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, NonceSize));
        using var aes = new AesGcm(_encrypt, TagSize);
        aes.Encrypt(result.AsSpan(0, NonceSize), data, result.AsSpan(NonceSize + TagSize), result.AsSpan(NonceSize, TagSize));
        return Prefix + Convert.ToBase64String(result);
    }

    public string Unprotect(string cipher)
    {
        // Two-step sign-in secrets stored before encryption existed have no prefix. They are used as they are.
        if (!cipher.StartsWith(Prefix, StringComparison.Ordinal)) return cipher;
        var bytes = Convert.FromBase64String(cipher[Prefix.Length..]);
        var plain = new byte[bytes.Length - NonceSize - TagSize];
        using var aes = new AesGcm(_encrypt, TagSize);
        aes.Decrypt(bytes.AsSpan(0, NonceSize), bytes.AsSpan(NonceSize + TagSize), bytes.AsSpan(NonceSize, TagSize), plain);
        return Encoding.UTF8.GetString(plain);
    }

    public string Fingerprint(string plain) => Convert.ToHexString(HMACSHA256.HashData(_fingerprint, Encoding.UTF8.GetBytes(plain)));
}
