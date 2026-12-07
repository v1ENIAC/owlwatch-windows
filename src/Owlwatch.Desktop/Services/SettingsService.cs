using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Owlwatch.Desktop.Models;
using Owlwatch.Desktop.Security;

namespace Owlwatch.Desktop.Services;

public sealed class SettingsService
{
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
