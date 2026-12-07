using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Owlwatch.Desktop.Models;
using Owlwatch.Desktop.Security;

namespace Owlwatch.Desktop.Services;

public sealed class SettingsService
{
    public const long MaxBackgroundDataUrlBytes = 4L * 1024L * 1024L;
    private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "OwlwatchDesktop";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsPath;
    private readonly object _sync = new();
    private AppSettings _current;

    public SettingsService(string? customSettingsPath = null)
    {
        _settingsPath = string.IsNullOrWhiteSpace(customSettingsPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Owlwatch",
                "settings.json")
            : customSettingsPath;

        _current = LoadInternal();
    }

    public AppSettings Get()
    {
        lock (_sync)
        {
            return _current.Sanitize();
        }
    }

    public AppSettings Save(AppSettings incoming)
    {
        AppSettings sanitized = incoming.Sanitize();
        if (!HostAllowlistValidator.IsAllowedHttpsUrl(sanitized.TieneDiagaOrigin))
        {
            sanitized.TieneDiagaOrigin = "https://projecttienediagadv.net.tr";
        }

        lock (_sync)
        {
            _current = sanitized;
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(sanitized, JsonOptions));
        }

        ApplyStartupRegistry(sanitized.LaunchAtStartup);
        return sanitized;
    }

    public AppSettings SetTieneDiagaUnlocked(bool unlocked)
    {
        AppSettings current = Get();
        current.TieneDiagaUnlocked = unlocked;
        return Save(current);
    }

    public List<ConnectionHistoryEntry> ListHistory(string? modeFilter = null)
    {
        AppSettings current = Get();
        if (string.IsNullOrWhiteSpace(modeFilter))
        {
            return current.ConnectionHistory;
        }

        string norm = NormalizeHistoryMode(modeFilter);
        return current.ConnectionHistory
            .Where(h => string.Equals(h.Mode, norm, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public List<ConnectionHistoryEntry> UpsertHistory(ConnectionHistoryEntry incoming)
    {
        ConnectionHistoryEntry clean = incoming.Sanitize();
        clean.LastUsedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        AppSettings current = Get();
        List<ConnectionHistoryEntry> list = current.ConnectionHistory;

        string matchKey = clean.Mode == "bluetooth"
            ? (!string.IsNullOrWhiteSpace(clean.BtAddress) ? clean.BtAddress : clean.BtName)
            : clean.Endpoint;

        if (!string.IsNullOrWhiteSpace(matchKey))
        {
            list.RemoveAll(existing =>
            {
                if (!string.Equals(existing.Mode, clean.Mode, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                string existingKey = existing.Mode == "bluetooth"
                    ? (!string.IsNullOrWhiteSpace(existing.BtAddress) ? existing.BtAddress : existing.BtName)
                    : existing.Endpoint;
                return string.Equals(existingKey, matchKey, StringComparison.OrdinalIgnoreCase);
            });
        }

        list.Insert(0, clean);

        // Enforce max 10 entries per mode, then max 30 total.
        var perModeCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var trimmed = new List<ConnectionHistoryEntry>(AppSettings.MaxConnectionHistoryEntries);
        foreach (ConnectionHistoryEntry item in list)
        {
            int count = perModeCount.TryGetValue(item.Mode, out int c) ? c : 0;
            if (count >= AppSettings.MaxConnectionHistoryPerMode)
            {
                continue;
            }
            perModeCount[item.Mode] = count + 1;
            trimmed.Add(item);
            if (trimmed.Count >= AppSettings.MaxConnectionHistoryEntries)
            {
                break;
            }
        }

        current.ConnectionHistory = trimmed;
        AppSettings saved = Save(current);
        return saved.ConnectionHistory;
    }

    public List<ConnectionHistoryEntry> RemoveHistory(string id)
    {
        AppSettings current = Get();
        if (!string.IsNullOrWhiteSpace(id))
        {
            current.ConnectionHistory.RemoveAll(h => string.Equals(h.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        AppSettings saved = Save(current);
        return saved.ConnectionHistory;
    }

    public List<ConnectionHistoryEntry> ClearHistory(string? modeFilter = null)
    {
        AppSettings current = Get();
        if (string.IsNullOrWhiteSpace(modeFilter))
        {
            current.ConnectionHistory.Clear();
        }
        else
        {
            string norm = NormalizeHistoryMode(modeFilter);
            current.ConnectionHistory.RemoveAll(h => string.Equals(h.Mode, norm, StringComparison.OrdinalIgnoreCase));
        }
        AppSettings saved = Save(current);
        return saved.ConnectionHistory;
    }

    private static string NormalizeHistoryMode(string raw)
    {
        string m = raw.Trim().ToLowerInvariant();
        return m == "local" ? "lan" : m;
    }

    public string SetCustomBackgroundPath(string savedFilePath)
    {
        AppSettings updated = Get();
        updated.CustomBackgroundPath = savedFilePath;
        Save(updated);
        return ReadCustomBackgroundDataUrl(savedFilePath);
    }

    public void ResetCustomBackground()
    {
        AppSettings current = Get();
        string oldPath = current.CustomBackgroundPath;
        current.CustomBackgroundPath = "";
        Save(current);

        try
        {
            string appDir = Path.GetFullPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Owlwatch"));
            if (!string.IsNullOrWhiteSpace(oldPath) && File.Exists(oldPath))
            {
                string fullOld = Path.GetFullPath(oldPath);
                if (fullOld.StartsWith(appDir, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(fullOld);
                }
            }
        }
        catch
        {
            // Ignore file cleanup race.
        }
    }

    public static string ReadCustomBackgroundDataUrl(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return "";
        }

        try
        {
            var info = new FileInfo(filePath);
            if (info.Length is <= 0 or > MaxBackgroundDataUrlBytes)
            {
                return "";
            }

            string ext = info.Extension.ToLowerInvariant();
            string? mime = ext switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => null
            };
            if (mime is null)
            {
                return "";
            }

            byte[] bytes = File.ReadAllBytes(filePath);
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch
        {
            return "";
        }
    }

    private AppSettings LoadInternal()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (parsed is not null)
                {
                    return parsed.Sanitize();
                }
            }
        }
        catch
        {
            // Fall back to safe defaults on corrupt settings file.
        }

        return new AppSettings();
    }

    private static void ApplyStartupRegistry(bool enable)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, writable: true);
            if (key is null)
            {
                return;
            }

            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(RunValueName, $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Non-fatal if policy restricts HKCU Run key.
        }
    }
}
