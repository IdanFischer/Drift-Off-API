using System.Security.Cryptography;
using System.Text;

namespace Drift.Api.Auth;

/// <summary>Creates session tokens and the hashes stored for them.</summary>
public static class SessionTokens
{
    /// <summary>How long a sign-in lasts before the person has to log in again.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    /// <summary>256 random bits, URL-safe so it can live in a cookie or header as is.</summary>
    public static string NewToken() => Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// The token is already random and long, so a plain SHA-256 (no salt, no slow hash) is enough
    /// and lets each request find its session with one indexed lookup.
    /// </summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
