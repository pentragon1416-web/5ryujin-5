using System.Security.Cryptography;

namespace Goryujin.Api.Security;

public static class AccessTokens
{
    public static string Create()
    {
        return Convert.ToHexString(
            RandomNumberGenerator.GetBytes(32));
    }

    public static byte[] Hash(string token)
    {
        return SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(token));
    }

    public static bool FixedTimeEquals(string supplied, string expected)
    {
        byte[] suppliedHash = Hash(supplied);
        byte[] expectedHash = Hash(expected);
        return CryptographicOperations.FixedTimeEquals(
            suppliedHash,
            expectedHash);
    }
}
