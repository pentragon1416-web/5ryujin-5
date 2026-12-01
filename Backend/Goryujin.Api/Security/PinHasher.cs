using System.Security.Cryptography;

namespace Goryujin.Api.Security;

public static class PinHasher
{
    public const int Iterations = 210_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;

    public static (byte[] Salt, byte[] Hash, int Iterations) Hash(string pin)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            pin,
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            HashSize);

        return (salt, hash, Iterations);
    }

    public static bool Verify(
        string pin,
        byte[] salt,
        byte[] expectedHash,
        int iterations)
    {
        byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
            pin,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            expectedHash.Length);

        return CryptographicOperations.FixedTimeEquals(
            actualHash,
            expectedHash);
    }
}
