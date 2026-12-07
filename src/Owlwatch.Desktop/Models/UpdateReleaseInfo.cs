using System.Text.Json.Serialization;

namespace Owlwatch.Desktop.Models;

public sealed class UpdateReleaseInfo
{
    [JsonPropertyName("updateAvailable")]
    public bool UpdateAvailable { get; set; }

    [JsonPropertyName("currentVersion")]
    public string CurrentVersion { get; set; } = "1.0.0";

    [JsonPropertyName("latestVersion")]
    public string LatestVersion { get; set; } = "1.0.0";

    [JsonPropertyName("tagName")]
    public string TagName { get; set; } = "";

    [JsonPropertyName("assetName")]
    public string AssetName { get; set; } = "";

    [JsonPropertyName("downloadUrl")]
    public string DownloadUrl { get; set; } = "";

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = "";

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; set; }

    [JsonPropertyName("releaseNotes")]
    public string ReleaseNotes { get; set; } = "";
}
