using System.Text.Json.Serialization;

namespace Owlwatch.Desktop.Models;

public sealed class LanPeerInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("broadcastId")]
    public string? BroadcastId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("port")]
    public int Port { get; set; } = 41890;

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "local";

    [JsonPropertyName("lastSeenMs")]
    public long LastSeenMs { get; set; }
}
