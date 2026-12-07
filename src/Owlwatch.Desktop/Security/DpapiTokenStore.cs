using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Owlwatch.Desktop.Security;

public sealed record StoredDeviceCredentials(
    [property: JsonPropertyName("deviceId")] string DeviceId,
    [property: JsonPropertyName("deviceName")] string DeviceName,
    [property: JsonPropertyName("token")] string Token
);

/// <summary>
/// Windows DPAPI (CurrentUser) ile şifreli cihaz kimlik bilgisi deposu.
/// Ham `token` asla WebView2 JavaScript katmanına döndürülmez.
/// </summary>
public sealed class DpapiTokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Owlwatch.Desktop.DPAPI.v1");
    private readonly string _tokenFilePath;
    private readonly object _sync = new();

    public DpapiTokenStore(string? customFilePath = null)
    {
        _tokenFilePath = string.IsNullOrWhiteSpace(customFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Owlwatch",
                "token.dat")
            : customFilePath;
    }

    public void Save(StoredDeviceCredentials credentials)
    {
        if (string.IsNullOrWhiteSpace(credentials.DeviceId) || string.IsNullOrWhiteSpace(credentials.Token))
        {
            throw new ArgumentException("DeviceId ve Token boş olamaz.");
        }

        byte[] plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(credentials));
        try
        {
            byte[] encrypted = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            lock (_sync)
            {
                string? dir = Path.GetDirectoryName(_tokenFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllBytes(_tokenFilePath, encrypted);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public StoredDeviceCredentials? Load()
    {
        lock (_sync)
        {
            if (!File.Exists(_tokenFilePath))
            {
                return null;
            }

            try
            {
                byte[] encrypted = File.ReadAllBytes(_tokenFilePath);
                byte[] plainBytes = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                try
                {
                    var creds = JsonSerializer.Deserialize<StoredDeviceCredentials>(plainBytes);
                    if (creds is null || string.IsNullOrWhiteSpace(creds.DeviceId) || string.IsNullOrWhiteSpace(creds.Token))
                    {
                        return null;
                    }
                    return creds;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plainBytes);
                }
            }
            catch
            {
                return null;
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(_tokenFilePath))
                {
                    File.Delete(_tokenFilePath);
                }
            }
            catch
            {
                // Ignore deletion race.
            }
        }
    }
}
