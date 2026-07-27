using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KoopTakip;

/// <summary>PBKDF2 şifre saklama + HMAC imzalı basit token (JWT benzeri).</summary>
public static class Auth
{
    private static byte[] _secret = Encoding.UTF8.GetBytes("default-secret");

    public static void SetSecret(string secret) => _secret = Encoding.UTF8.GetBytes(secret);

    // ---- Şifre ----
    public static (string hash, string salt) HashPassword(string password)
    {
        var saltBytes = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, saltBytes, 120_000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(hash), Convert.ToBase64String(saltBytes));
    }

    public static bool VerifyPassword(string password, string hash, string salt)
    {
        try
        {
            var computed = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(salt), 120_000, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(computed, Convert.FromBase64String(hash));
        }
        catch { return false; }
    }

    // ---- Token ----
    private static string B64Url(byte[] b) =>
        Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromB64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4) { case 2: s += "=="; break; case 3: s += "="; break; }
        return Convert.FromBase64String(s);
    }

    public static string CreateToken(long userId, bool isAdmin)
    {
        var exp = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        var payload = JsonSerializer.Serialize(new { uid = userId, adm = isAdmin, exp });
        var p = B64Url(Encoding.UTF8.GetBytes(payload));
        var sig = B64Url(HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes(p)));
        return $"{p}.{sig}";
    }

    public record Principal(long UserId, bool IsAdmin);

    public static Principal? Validate(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        if (token.StartsWith("Bearer ")) token = token["Bearer ".Length..].Trim();
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        var expectedSig = B64Url(HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes(parts[0])));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedSig), Encoding.UTF8.GetBytes(parts[1])))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(FromB64Url(parts[0])));
            var root = doc.RootElement;
            var exp = root.GetProperty("exp").GetInt64();
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) return null;
            return new Principal(root.GetProperty("uid").GetInt64(), root.GetProperty("adm").GetBoolean());
        }
        catch { return null; }
    }
}
