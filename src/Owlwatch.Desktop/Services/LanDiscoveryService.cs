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
    public const string AndroidProbePayload = "OWLWATCH_DISCOVER_V1";
    public const string AndroidAnnouncePrefix = "OWLWATCH_HERE_V1|";
    public const int DefaultStreamPort = 41890;
    public const int DefaultPort = DefaultStreamPort;
    public const int AndroidDiscoveryPort = 41891;

    private readonly object _sync = new();
    private CancellationTokenSource? _listenCts;
    private CancellationTokenSource? _advertiseCts;
    private readonly List<UdpClient> _listenerClients = [];
    private readonly List<UdpClient> _advertiserClients = [];
    private readonly Dictionary<string, LanPeerInfo> _identifiedPeers = new(StringComparer.Ordinal);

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

    public static List<IPAddress> GetBroadcastAddresses()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { IPAddress.Broadcast.ToString() };
        var result = new List<IPAddress> { IPAddress.Broadcast };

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
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.IsLoopback(addr.Address) ||
                        addr.IPv4Mask is null)
                    {
                        continue;
                    }

                    byte[] ipBytes = addr.Address.GetAddressBytes();
                    byte[] maskBytes = addr.IPv4Mask.GetAddressBytes();
                    if (ipBytes.Length != 4 || maskBytes.Length != 4)
                    {
                        continue;
                    }

                    byte[] bcastBytes = new byte[4];
                    for (int i = 0; i < 4; i++)
                    {
                        bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                    }

                    var bcast = new IPAddress(bcastBytes);
                    if (seen.Add(bcast.ToString()))
                    {
                        result.Add(bcast);
                    }
                }
            }
        }
        catch
        {
            // Fall back to global broadcast 255.255.255.255 only.
        }

        return result;
    }

    public static byte[] SerializeAnnouncement(string id, string name, int port, string mode = "local")
    {
        var packet = new LanDiscoveryPacket(PacketMagic, id, name, port, mode);
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(packet));
    }

    public static byte[] SerializeAndroidAnnounce(string deviceName, int streamPort, string mode = "Kapalı Ağ FHD")
    {
        string safeName = string.IsNullOrWhiteSpace(deviceName)
            ? "Owlwatch Desktop"
            : deviceName.Replace('|', '-').Trim();
        string safeMode = string.IsNullOrWhiteSpace(mode)
            ? "Kapalı Ağ FHD"
            : mode.Replace('|', '-').Trim();
        return Encoding.UTF8.GetBytes($"{AndroidAnnouncePrefix}{safeName}|{streamPort}|{safeMode}");
    }

    public static LanPeerInfo? TryParseAndroidAnnounce(string text, string senderIp, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string trimmed = text.Trim();
        if (!trimmed.StartsWith(AndroidAnnouncePrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = trimmed.Split('|');
        if (parts.Length < 3)
        {
            return null;
        }

        string name = parts[1].Trim();
        if (!int.TryParse(parts[2].Trim(), out int port) || port is < 1024 or > 65535)
        {
            return null;
        }

        string mode = parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3])
            ? parts[3].Trim()
            : "Kapalı Ağ FHD";

        return new LanPeerInfo
        {
            Id = $"android-{senderIp}-{port}",
            BroadcastId = LanBroadcastIdentity.IdFromServiceName(name),
            Name = string.IsNullOrWhiteSpace(name) ? $"Owlwatch ({senderIp})" : name,
            Ip = senderIp,
            Port = port,
            Mode = mode,
            LastSeenMs = nowMs
        };
    }

    public static LanPeerInfo? TryParseAnnouncement(byte[] datagram, string senderIp, long nowMs)
    {
        if (datagram.Length is < 10 or > 1024)
        {
            return null;
        }

        try
        {
            string rawText = Encoding.UTF8.GetString(datagram);
            if (rawText.StartsWith(AndroidAnnouncePrefix, StringComparison.Ordinal))
            {
                return TryParseAndroidAnnounce(rawText, senderIp, nowMs);
            }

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
                BroadcastId = LanBroadcastIdentity.IdFromServiceName(packet.Id.Trim()),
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

    public void StartListening(int udpPort = DefaultStreamPort)
    {
        var cts = new CancellationTokenSource();
        CancellationToken ct = cts.Token;
        lock (_sync)
        {
            if (_listenCts is not null)
            {
                cts.Dispose();
                return;
            }
            _listenCts = cts;
        }
        int jsonPort = udpPort is >= 1024 and <= 65535 ? udpPort : DefaultStreamPort;

        _ = Task.Run(() => RunAndroidDiscoveryListenerAndProberAsync(ct), ct);

        // 2. Windows JSON discovery port (UDP 41890 or configured LanPort, if distinct from 41891).
        if (jsonPort != AndroidDiscoveryPort)
        {
            _ = Task.Run(() => RunPassiveListenerAsync(jsonPort, ct), ct);
        }
    }

    private async Task RunAndroidDiscoveryListenerAndProberAsync(CancellationToken ct)
    {
        try
        {
            using var client = new UdpClient(0) { EnableBroadcast = true };
            lock (_sync)
            {
                if (ct.IsCancellationRequested) return;
                _listenerClients.Add(client);
            }

            byte[] probeBytes = Encoding.UTF8.GetBytes(AndroidProbePayload);

            // Unicast replies return to this viewer's ephemeral port.
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    foreach (IPAddress bcast in GetBroadcastAddresses())
                    {
                        try
                        {
                            await client.SendAsync(probeBytes, probeBytes.Length, new IPEndPoint(bcast, AndroidDiscoveryPort))
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                            // Ignore transient network errors on individual adapters.
                        }
                    }

                    try
                    {
                        await Task.Delay(2000, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }, ct);

            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                HandleIncomingDatagram(result, ct);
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
    }

    private async Task RunPassiveListenerAsync(int port, CancellationToken ct)
    {
        try
        {
            using UdpClient client = CreateReusableUdpClient(port);
            lock (_sync)
            {
                if (ct.IsCancellationRequested) return;
                _listenerClients.Add(client);
            }

            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                HandleIncomingDatagram(result, ct);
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
    }

    private void HandleIncomingDatagram(UdpReceiveResult result, CancellationToken ct)
    {
        string senderIp = result.RemoteEndPoint.Address.ToString();
        LanPeerInfo? peer = TryParseAnnouncement(
            result.Buffer,
            senderIp,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (peer is not null)
        {
            lock (_sync)
            {
                if (ct.IsCancellationRequested) return;
                if (peer.BroadcastId is string id)
                {
                    long cutoff = peer.LastSeenMs - 15_000;
                    foreach (string expired in _identifiedPeers.Where(p => p.Value.LastSeenMs < cutoff).Select(p => p.Key).ToArray())
                    {
                        _identifiedPeers.Remove(expired);
                    }
                    _identifiedPeers[id] = peer;
                }
            }
            PeerFound?.Invoke(peer);
        }
    }

    public string? FindEndpoint(string broadcastId)
    {
        lock (_sync)
        {
            if (!_identifiedPeers.TryGetValue(broadcastId, out LanPeerInfo? peer) ||
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - peer.LastSeenMs > 15_000)
                return null;
            return $"{peer.Ip}:{peer.Port}";
        }
    }

    public void StopListening()
    {
        lock (_sync)
        {
            _listenCts?.Cancel();
            _listenCts?.Dispose();
            _listenCts = null;
            _identifiedPeers.Clear();

            foreach (UdpClient client in _listenerClients)
            {
                try { client.Close(); } catch { }
                try { client.Dispose(); } catch { }
            }
            _listenerClients.Clear();
        }
    }

    public void StartAdvertising(string deviceId, string deviceName, int streamPort, int udpPort = DefaultStreamPort)
    {
        StopAdvertising();
        var cts = new CancellationTokenSource();
        CancellationToken ct = cts.Token;
        lock (_sync)
        {
            _advertiseCts = cts;
        }

        int jsonPort = udpPort is >= 1024 and <= 65535 ? udpPort : DefaultStreamPort;
        byte[] jsonPayload = SerializeAnnouncement(deviceId, deviceName, streamPort);
        byte[] androidReplyPayload = SerializeAndroidAnnounce(
            LanBroadcastIdentity.IdFromServiceName(deviceId) is not null ? deviceId : deviceName, streamPort);

        // 1. Periodic Windows JSON broadcast on UDP 41890 (or configured LanPort).
        _ = Task.Run(async () =>
        {
            using var sender = new UdpClient { EnableBroadcast = true };
            while (!ct.IsCancellationRequested)
            {
                foreach (IPAddress bcast in GetBroadcastAddresses())
                {
                    try
                    {
                        await sender.SendAsync(jsonPayload, jsonPayload.Length, new IPEndPoint(bcast, jsonPort))
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore transient adapter errors.
                    }
                }

                try
                {
                    await Task.Delay(2000, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, ct);

        // 2. Android probe responder on UDP 41891: reply with OWLWATCH_HERE_V1|<name>|<streamPort>|Kapalı Ağ FHD.
        _ = Task.Run(async () =>
        {
            try
            {
                using UdpClient responder = CreateReusableUdpClient(AndroidDiscoveryPort);
                lock (_sync)
                {
                    if (ct.IsCancellationRequested) return;
                    _advertiserClients.Add(responder);
                }

                while (!ct.IsCancellationRequested)
                {
                    UdpReceiveResult result = await responder.ReceiveAsync(ct).ConfigureAwait(false);
                    string incoming = Encoding.UTF8.GetString(result.Buffer).Trim();
                    if (string.Equals(incoming, AndroidProbePayload, StringComparison.Ordinal))
                    {
                        try
                        {
                            await responder.SendAsync(androidReplyPayload, androidReplyPayload.Length, result.RemoteEndPoint)
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                            // Ignore transient reply error.
                        }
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
        }, ct);
    }

    public void StopAdvertising()
    {
        lock (_sync)
        {
            _advertiseCts?.Cancel();
            _advertiseCts?.Dispose();
            _advertiseCts = null;

            foreach (UdpClient client in _advertiserClients)
            {
                try { client.Close(); } catch { }
                try { client.Dispose(); } catch { }
            }
            _advertiserClients.Clear();
        }
    }

    private static UdpClient CreateReusableUdpClient(int port)
    {
        var client = new UdpClient();
        client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        client.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        client.EnableBroadcast = true;
        return client;
    }

    public void Dispose()
    {
        StopAdvertising();
        StopListening();
    }
}
