using System.Security.Cryptography;
using System.Text;

namespace Owlwatch.Desktop.Security;

public static class PinValidator
{
    public static bool IsValidFormat(string? pin)
    {
        if (string.IsNullOrEmpty(pin))
        {
            return false;
        }

        string trimmed = pin.Trim();
        if (trimmed.Length is < 4 or > 6)
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    public static string RequireValidPin(string? pin)
    {
        if (!IsValidFormat(pin))
        {
            throw new ArgumentException("PIN kodu 4 ile 6 hane arasında yalnızca rakamlardan oluşmalıdır.");
        }

        return pin!.Trim();
    }

    public static bool VerifyConstantTime(string? expectedPin, string? providedPin)
    {
        if (!IsValidFormat(expectedPin) || !IsValidFormat(providedPin))
        {
            return false;
        }

        byte[] expectedBytes = Encoding.UTF8.GetBytes(expectedPin!.Trim());
        byte[] providedBytes = Encoding.UTF8.GetBytes(providedPin!.Trim());

        if (expectedBytes.Length != providedBytes.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
