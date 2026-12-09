using System.Text.Json.Serialization;

namespace Owlwatch.Desktop.Models;

public sealed class ConnectionHistoryEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "lan";

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("endpoint")]
    public string Endpoint { get; set; } = "";

    [JsonPropertyName("pin")]
    public string Pin { get; set; } = "";

    [JsonPropertyName("btAddress")]
    public string BtAddress { get; set; } = "";

    [JsonPropertyName("btName")]
    public string BtName { get; set; } = "";

    [JsonPropertyName("lastUsedMs")]
    public long LastUsedMs { get; set; }

    public ConnectionHistoryEntry Sanitize()
    {
        string normalizedMode = (Mode ?? "lan").Trim().ToLowerInvariant();
        if (normalizedMode is "local") normalizedMode = "lan";
        if (normalizedMode is not ("lan" or "remote" or "bluetooth"))
        {
            normalizedMode = "lan";
        }

        string id = string.IsNullOrWhiteSpace(Id)
            ? Guid.NewGuid().ToString("N")[..12]
            : Id.Trim();

        return new ConnectionHistoryEntry
        {
            Id = id,
            Mode = normalizedMode,
            Label = (Label ?? "").Trim(),
            Endpoint = (Endpoint ?? "").Trim(),
            Pin = (Pin ?? "").Trim(),
            BtAddress = (BtAddress ?? "").Trim(),
            BtName = (BtName ?? "").Trim(),
            LastUsedMs = LastUsedMs > 0 ? LastUsedMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
    }
}

public sealed class AppSettings
{
    public const int MaxConnectionHistoryEntries = 30;
    public const int MaxConnectionHistoryPerMode = 10;

    [JsonPropertyName("deviceRole")]
    public string DeviceRole { get; set; } = "both";

    [JsonPropertyName("defaultRole")]
    public string DefaultRole { get; set; } = "both";

    [JsonPropertyName("defaultQuality")]
    public string DefaultQuality { get; set; } = "sd";

    [JsonPropertyName("defaultCameraId")]
    public string DefaultCameraId { get; set; } = "";

    [JsonPropertyName("customBackgroundPath")]
    public string CustomBackgroundPath { get; set; } = "";

    [JsonPropertyName("tieneDiagaUnlocked")]
    public bool TieneDiagaUnlocked { get; set; } = false;

    [JsonPropertyName("fpsLimitUnlocked")]
    public bool FpsLimitUnlocked { get; set; } = false;

    [JsonPropertyName("sdMaxFps")]
    public int SdMaxFps { get; set; } = 15;

    [JsonPropertyName("hdMaxFps")]
    public int HdMaxFps { get; set; } = 20;

    [JsonPropertyName("fhdMaxFps")]
    public int FhdMaxFps { get; set; } = 20;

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

    [JsonPropertyName("localBroadcastId")]
    public string LocalBroadcastId { get; set; } = "";

    [JsonPropertyName("tieneDiagaOrigin")]
    public string TieneDiagaOrigin { get; set; } = "https://projecttienediagadv.net.tr";

    [JsonPropertyName("pinLocalSettings")]
    public bool PinLocalSettings { get; set; } = false;

    [JsonPropertyName("pinnedLocalPin")]
    public string PinnedLocalPin { get; set; } = "";

    [JsonPropertyName("pinRemoteSettings")]
    public bool PinRemoteSettings { get; set; } = false;

    [JsonPropertyName("pinnedRemotePin")]
    public string PinnedRemotePin { get; set; } = "";

    [JsonPropertyName("pinnedRemoteEndpoint")]
    public string PinnedRemoteEndpoint { get; set; } = "";

    [JsonPropertyName("imageEnhancementEnabled")]
    public bool ImageEnhancementEnabled { get; set; } = true;

    [JsonPropertyName("imageEnhancementPreset")]
    public string ImageEnhancementPreset { get; set; } = "balanced";

    [JsonPropertyName("imageEnhancementSharpness")]
    public int ImageEnhancementSharpness { get; set; } = 60;

    [JsonPropertyName("imageEnhancementDenoise")]
    public int ImageEnhancementDenoise { get; set; } = 40;

    [JsonPropertyName("imageEnhancementLowLight")]
    public int ImageEnhancementLowLight { get; set; } = 35;

    [JsonPropertyName("imageEnhancementAllQualities")]
    public bool ImageEnhancementAllQualities { get; set; } = true;

    [JsonPropertyName("connectionHistory")]
    public List<ConnectionHistoryEntry> ConnectionHistory { get; set; } = [];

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

        string quality = DefaultQuality?.Trim().ToLowerInvariant() ?? "sd";
        if (quality is not ("sd" or "hd" or "fhd"))
        {
            quality = "sd";
        }

        int port = LanPort is >= 1024 and <= 65535 ? LanPort : 41890;

        string origin = string.IsNullOrWhiteSpace(TieneDiagaOrigin)
            ? "https://projecttienediagadv.net.tr"
            : TieneDiagaOrigin.Trim().TrimEnd('/');

        string preset = ImageEnhancementPreset?.Trim().ToLowerInvariant() ?? "balanced";
        if (preset is not ("balanced" or "sharp" or "lowlight" or "custom"))
        {
            preset = "balanced";
        }

        var cleanHistory = (ConnectionHistory ?? [])
            .Where(e => e is not null)
            .Select(e => e.Sanitize())
            .OrderByDescending(e => e.LastUsedMs)
            .Take(MaxConnectionHistoryEntries)
            .ToList();

        return new AppSettings
        {
            DeviceRole = role,
            DefaultRole = role,
            DefaultQuality = quality,
            DefaultCameraId = (DefaultCameraId ?? "").Trim(),
            CustomBackgroundPath = (CustomBackgroundPath ?? "").Trim(),
            TieneDiagaUnlocked = TieneDiagaUnlocked,
            FpsLimitUnlocked = FpsLimitUnlocked,
            SdMaxFps = Math.Clamp(SdMaxFps, 1, 30),
            HdMaxFps = Math.Clamp(HdMaxFps, 1, 30),
            FhdMaxFps = Math.Clamp(FhdMaxFps, 1, 30),
            LaunchAtStartup = LaunchAtStartup,
            MinimizeToTray = MinimizeToTray,
            HardwareAcceleration = HardwareAcceleration,
            AutoCheckUpdates = AutoCheckUpdates,
            LanPort = port,
            LocalBroadcastId = LocalBroadcastId ?? "",
            TieneDiagaOrigin = origin,
            PinLocalSettings = PinLocalSettings,
            PinnedLocalPin = (PinnedLocalPin ?? "").Trim(),
            PinRemoteSettings = PinRemoteSettings,
            PinnedRemotePin = (PinnedRemotePin ?? "").Trim(),
            PinnedRemoteEndpoint = (PinnedRemoteEndpoint ?? "").Trim(),
            ImageEnhancementEnabled = ImageEnhancementEnabled,
            ImageEnhancementPreset = preset,
            ImageEnhancementSharpness = Math.Clamp(ImageEnhancementSharpness, 0, 100),
            ImageEnhancementDenoise = Math.Clamp(ImageEnhancementDenoise, 0, 100),
            ImageEnhancementLowLight = Math.Clamp(ImageEnhancementLowLight, 0, 100),
            ImageEnhancementAllQualities = ImageEnhancementAllQualities,
            ConnectionHistory = cleanHistory
        };
    }
}
