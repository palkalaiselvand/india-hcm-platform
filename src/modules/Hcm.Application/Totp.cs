using System.Security.Cryptography;

namespace Hcm.Application;

/// <summary>RFC 6238 TOTP (SHA-1, 30s, 6 digits) for MFA.</summary>
public static class Totp
{
    public static string NewSecret() =>
        Base32(RandomNumberGenerator.GetBytes(20));

    public static bool Verify(string base32Secret, string code, DateTimeOffset? now = null) =>
        MatchStep(base32Secret, code, now) is not null;

    /// <summary>The 30-second step a code belongs to, allowing one step of clock drift, or null.</summary>
    public static long? MatchStep(string base32Secret, string code, DateTimeOffset? now = null)
    {
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) return null;
        var counter = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        for (var drift = -1; drift <= 1; drift++)
            if (CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(Code(base32Secret, counter + drift)),
                    System.Text.Encoding.ASCII.GetBytes(code)))
                return counter + drift;
        return null;
    }

    public static string Code(string base32Secret, long counter)
    {
        var key = FromBase32(base32Secret);
        var msg = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian) Array.Reverse(msg);
        using var hmac = new HMACSHA1(key);
        var hash = hmac.ComputeHash(msg);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16)
            | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private static string Base32(byte[] bytes)
    {
        var result = new System.Text.StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b; bits += 8;
            while (bits >= 5) { result.Append(Alphabet[(buffer >> (bits - 5)) & 31]); bits -= 5; }
        }
        if (bits > 0) result.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return result.ToString();
    }
    private static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>(); int buffer = 0, bits = 0;
        foreach (var c in text.TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(c); bits += 5;
            if (bits >= 8) { bytes.Add((byte)(buffer >> (bits - 8))); bits -= 8; }
        }
        return bytes.ToArray();
    }
}
