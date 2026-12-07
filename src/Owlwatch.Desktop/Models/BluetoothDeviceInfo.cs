using System.Text.Json.Serialization;

namespace Owlwatch.Desktop.Models;

public sealed class BluetoothDeviceInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("address")]
    public string Address { get; set; } = "";

    [JsonPropertyName("connected")]
    public bool Connected { get; set; }

    [JsonPropertyName("authenticated")]
    public bool Authenticated { get; set; }
}
