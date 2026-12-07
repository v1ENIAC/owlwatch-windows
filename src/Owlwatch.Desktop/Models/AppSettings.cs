using System.Text.Json.Serialization;

namespace Owlwatch.Desktop.Models;

public sealed class AppSettings
{
    [JsonPropertyName("deviceRole")]
    public string DeviceRole { get; set; } = "both";

    [JsonPropertyName("defaultRole")]
    public string DefaultRole { get; set; } = "both";

    [JsonPropertyName("defaultQuality")]
    public string DefaultQuality { get; set; } = "hd";

    [JsonPropertyName("defaultCameraId")]
    public string DefaultCameraId { get; set; } = "";

    [JsonPropertyName("customBackgroundPath")]
    public string CustomBackgroundPath { get; set; } = "";

    [JsonPropertyName("tieneDiagaUnlocked")]
    public bool TieneDiagaUnlocked { get; set; } = false;

    [JsonPropertyName("launchAtStartup")]
    public bool LaunchAtStartup { get; set; } = false;

    [JsonPropertyName("minimizeToTray")]
    public bool MinimizeToTray { get; set; } = true;

    [JsonPropertyName("hardwareAcceleration")]
    public bool HardwareAcceleration { get; set; } = true;

    [JsonPropertyName("autoCheckUpdates")]
    public bool AutoCheckUpdates { get; set; } = true;

    [JsonPropertyName("lanPort")]
    public int LanPort { get; set; } = 41890;

    [JsonPropertyName("tieneDiagaOrigin")]
    public string TieneDiagaOrigin { get; set; } = "https://projecttienediagadv.net.tr";

    public AppSettings Sanitize()
    {
        string rawRole = !string.IsNullOrWhiteSpace(DeviceRole)
            ? DeviceRole
            : DefaultRole;
        string role = rawRole?.Trim().ToLowerInvariant() ?? "both";
        if (role is not ("viewer" or "broadcaster" or "both"))
        {
            role = "both";
        }

        string quality = DefaultQuality?.Trim().ToLowerInvariant() ?? "hd";
        if (quality is not ("sd" or "hd" or "fhd"))
        {
            quality = "hd";
        }

        int port = LanPort is >= 1024 and <= 65535 ? LanPort : 41890;

        string origin = string.IsNullOrWhiteSpace(TieneDiagaOrigin)
            ? "https://projecttienediagadv.net.tr"
            : TieneDiagaOrigin.Trim().TrimEnd('/');

        return new AppSettings
        {
            DeviceRole = role,
            DefaultRole = role,
            DefaultQuality = quality,
            DefaultCameraId = (DefaultCameraId ?? "").Trim(),
            CustomBackgroundPath = (CustomBackgroundPath ?? "").Trim(),
            TieneDiagaUnlocked = TieneDiagaUnlocked,
            LaunchAtStartup = LaunchAtStartup,
            MinimizeToTray = MinimizeToTray,
            HardwareAcceleration = HardwareAcceleration,
            AutoCheckUpdates = AutoCheckUpdates,
            LanPort = port,
            TieneDiagaOrigin = origin
        };
    }
}
