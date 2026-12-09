using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Owlwatch.Desktop.Services;

public static partial class LanBroadcastIdentity
{
    public const string IdHeader = "X-Owl-Broadcast-Id";
    public const string PasswordHeader = "X-Owl-Lan-Password";
    public const int IdMismatch = 409;

    [GeneratedRegex(@"\AOwlwatch-ID-([0-9]{5})(?: \([0-9]+\))?\z")]
    private static partial Regex ServiceNamePattern();

    public static bool IsValidId(string? id) => id is { Length: 5 } &&
        id.All(c => c is >= '0' and <= '9');

    public static string NewId(string? previous = null)
    {
        string id;
        do
        {
            id = RandomNumberGenerator.GetInt32(10000, 100000).ToString(CultureInfo.InvariantCulture);
        } while (id == previous);
        return id;
    }

    public static string ServiceName(string id) => "Owlwatch-ID-" + id;

    public static string? IdFromServiceName(string name)
    {
        Match match = ServiceNamePattern().Match(name);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static bool IsValidPassword(string? password) => password is { Length: >= 4 and <= 64 } &&
        !password.Any(char.IsControl);

    public static string RequirePassword(string? password)
    {
        string value = (password ?? "").Trim();
        if (!IsValidPassword(value))
            throw new ArgumentException("Yerel yayın şifresi 4 ile 64 karakter arasında olmalıdır.");
        return value;
    }

    public static string EncodePassword(string password) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(password)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string? DecodePassword(string encoded)
    {
        if (encoded.Length > 256) return null;
        string padded = encoded.Replace('-', '+').Replace('_', '/').PadRight(((encoded.Length + 3) / 4) * 4, '=');
        try
        {
            string password = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            return IsValidPassword(password) ? password : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static bool VerifyPassword(string expected, string? supplied) =>
        supplied is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied));
}
