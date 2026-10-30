using System.Security.Cryptography;
using System.Text;

namespace Julekalender.Domain;

public static class TokenService
{
    private const string ClaimAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string CreateDeviceToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes);
    }

    public static string HashToken(string token)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Production claim codes: JUL- + 10 chars from unambiguous alphabet (~50 bits).
    /// </summary>
    public static string CreateClaimCode()
    {
        Span<char> chars = stackalloc char[10];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = ClaimAlphabet[RandomNumberGenerator.GetInt32(ClaimAlphabet.Length)];
        }

        return "JUL-" + new string(chars);
    }

    public static string HashClaimCode(string claimCode) => HashToken(claimCode.Trim().ToUpperInvariant());
}
