using System.Security.Cryptography;
using System.Text;

namespace Owlwatch.Desktop.Security;

/// <summary>
/// Gelişmiş TieneDiaga panel kilidini açmak için sabit zamanlı SHA-256 master şifre doğrulayıcı.
/// </summary>
public static class MasterPasswordValidator
{
    public const string TargetSha256Hex = "63b0605b31cfec97ac7eb1526025fad8db81183549ac0d79a36cfdda88a6e3b2";

    public static bool Verify(string? candidate)
    {
        return VerifyAgainstHash(candidate, TargetSha256Hex);
    }

    public static string ComputeSha256Hex(string? input)
    {
        string normalized = (input ?? "").Trim();
        byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    public static bool VerifyAgainstHash(string? candidate, string expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(expectedSha256Hex))
        {
            return false;
        }

        string expected = expectedSha256Hex.Trim().ToLowerInvariant();
        if (expected.Length != 64)
        {
            return false;
        }

        string actual = ComputeSha256Hex(candidate);
        byte[] actualBytes = Encoding.ASCII.GetBytes(actual);
        byte[] expectedBytes = Encoding.ASCII.GetBytes(expected);

        return actualBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }
}
