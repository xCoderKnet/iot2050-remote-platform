using System.Security.Cryptography;
using System.Text;

namespace IotPlatform.Web.Services;

/// <summary>Rastgele anahtar üretimi ve özetleme. Anahtarların kendisi veritabanında saklanmaz.</summary>
public static class Secrets
{
    public static string NewToken(int bytes = 32) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Yüksek entropili rastgele anahtarlar için SHA-256 yeterlidir (parola değil).</summary>
    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static bool Verify(string value, string? hash) =>
        hash is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(value)), Encoding.ASCII.GetBytes(hash));
}
