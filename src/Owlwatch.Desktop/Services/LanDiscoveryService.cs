using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Owlwatch.Desktop.Models;

namespace Owlwatch.Desktop.Services;

public sealed record LanDiscoveryPacket(
    [property: JsonPropertyName("magic")] string Magic,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("mode")] string Mode
);

public sealed class LanDiscoveryService : IDisposable
{
    public const string PacketMagic = "OWLWATCH_LAN_V1";
    public const int DefaultPort = 41890;

    private readonly object _sync = new();
    private CancellationTokenSource? _listenCts;
    private CancellationTokenSource? _advertiseCts;
    private UdpClient? _listenerClient;

    public event Action<LanPeerInfo>? PeerFound;

    public static string GetPrimaryLocalIpv4()
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties ipProps = nic.GetIPProperties();
                foreach (UnicastIPAddressInformation addr in ipProps.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(addr.Address))
                    {
                        string ip = addr.Address.ToString();
                        if (!ip.StartsWith("169.254.", StringComparison.Ordinal))
                        {
                            return ip;
                        }
                    }
                }
            }
        }
        catch
        {
            // Fallback below.
        }

        return "127.0.0.1";
    }

    public static byte[] SerializeAnnouncement(string id, string name, int port, string mode = "local")
    {
        var packet = new LanDiscoveryPacket(PacketMagic, id, name, port, mode);
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(packet));
    }

    public static LanPeerInfo? TryParseAnnouncement(byte[] datagram, string senderIp, long nowMs)
    {
        if (datagram.Length is < 10 or > 1024)
        {
            return null;
        }

        try
        {
            var packet = JsonSerializer.Deserialize<LanDiscoveryPacket>(datagram);
            if (packet is null ||
                !string.Equals(packet.Magic, PacketMagic, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(packet.Id) ||
                packet.Port is < 1024 or > 65535)
            {
                return null;
            }

            return new LanPeerInfo
            {
                Id = packet.Id.Trim(),
                Name = string.IsNullOrWhiteSpace(packet.Name) ? $"Owlwatch ({senderIp})" : packet.Name.Trim(),
                Ip = senderIp,
                Port = packet.Port,
                Mode = string.IsNullOrWhiteSpace(packet.Mode) ? "local" : packet.Mode.Trim(),
                LastSeenMs = nowMs
            };
        }
        catch
        {
            return null;
        }
    }

    public void StartListening(int udpPort = DefaultPort)
    {
        StopListening();
        var cts = new CancellationTokenSource();
        lock (_sync)
        {
            _listenCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var client = new UdpClient();
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                client.Client.Bind(new IPEndPoint(IPAddress.Any, udpPort));
                client.EnableBroadcast = true;
                lock (_sync)
                {
                    _listenerClient = client;
                }

                while (!cts.IsCancellationRequested)
                {
                    UdpReceiveResult result = await client.ReceiveAsync(cts.Token).ConfigureAwait(false);
                    string senderIp = result.RemoteEndPoint.Address.ToString();
                    LanPeerInfo? peer = TryParseAnnouncement(
                        result.Buffer,
                        senderIp,
                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    if (peer is not null)
                    {
                        PeerFound?.Invoke(peer);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on stop.
            }
            catch
            {
                // Ignore transient socket errors.
            }
        }, cts.Token);
    }

    public void StopListening()
    {
        lock (_sync)
        {
            _listenCts?.Cancel();
            _listenCts?.Dispose();
            _listenCts = null;
            try { _listenerClient?.Close(); } catch { }
            _listenerClient?.Dispose();
            _listenerClient = null;
        }
    }

    public void StartAdvertising(string deviceId, string deviceName, int streamPort, int udpPort = DefaultPort)
    {
        StopAdvertising();
        var cts = new CancellationTokenSource();
        lock (_sync)
        {
            _advertiseCts = cts;
        }

        byte[] payload = SerializeAnnouncement(deviceId, deviceName, streamPort);

        _ = Task.Run(async () =>
        {
            using var sender = new UdpClient { EnableBroadcast = true };
            var broadcastEp = new IPEndPoint(IPAddress.Broadcast, udpPort);
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    await sender.SendAsync(payload, payload.Length, broadcastEp).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore transient network errors.
                }

                try
                {
                    await Task.Delay(2000, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, cts.Token);
    }

    public void StopAdvertising()
    {
        lock (_sync)
        {
            _advertiseCts?.Cancel();
            _advertiseCts?.Dispose();
            _advertiseCts = null;
        }
    }

    public void Dispose()
    {
        StopAdvertising();
        StopListening();
    }
}
