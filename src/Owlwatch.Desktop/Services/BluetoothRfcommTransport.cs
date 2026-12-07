using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Owlwatch.Desktop.Services;

public sealed record OwbtFrame(byte Type, byte[] Payload);

/// <summary>
/// Android Owlwatch ile tam uyumlu Winsock AF_BTH RFCOMM (SPP UUID 00001101-...) istemci ve sunucu katmanı.
/// İkili çerçeve biçimi: [4B "OWBT"][1B type][3B big-endian uint24 length (<= 512KB)][payload].
/// </summary>
public sealed class BluetoothRfcommTransport : IDisposable
{
    public static readonly Guid SppServiceClassId = new("00001101-0000-1000-8000-00805F9B34FB");
    public static readonly byte[] FrameMagic = "OWBT"u8.ToArray();

    public const byte FrameTypeJpeg = 0x01;
    public const byte FrameTypeTelemetryJson = 0x02;
    public const byte FrameTypeCommandJson = 0x03;
    public const int MaxFramePayloadBytes = 512 * 1024;

    private const int AfBth = 32;
    private const int SockStream = 1;
    private const int BthProtoRfcomm = 3;
    private const uint BtPortAny = 0xFFFFFFFFu;
    private static readonly IntPtr InvalidSocket = new(-1);

    private static readonly object WsaSync = new();
    private static bool _wsaInitialized;

    private readonly object _clientSync = new();
    private readonly object _serverSync = new();
    private readonly List<IntPtr> _connectedPeers = [];

    private CancellationTokenSource? _clientCts;
    private IntPtr _clientSocket = InvalidSocket;
    private volatile bool _isViewerConnected;

    private CancellationTokenSource? _serverCts;
    private IntPtr _serverSocket = InvalidSocket;
    private volatile bool _isServerRunning;
    private long _lastTelemetrySentMs;

    public bool IsViewerConnected => _isViewerConnected;
    public bool IsServerRunning => _isServerRunning;

    public event Action<ViewerFrameEvent>? FrameReceived;
    public event Action<string, string>? CommandReceived;
    public event Action<int, IReadOnlyList<string>>? ViewersChanged;
    public event Action<string>? ErrorOccurred;

    public static byte[] EncodeFrame(byte type, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length > MaxFramePayloadBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                $"OWBT çerçeve boyutu {MaxFramePayloadBytes} baytı aşamaz.");
        }

        byte[] frame = new byte[8 + payload.Length];
        frame[0] = FrameMagic[0];
        frame[1] = FrameMagic[1];
        frame[2] = FrameMagic[2];
        frame[3] = FrameMagic[3];
        frame[4] = type;
        frame[5] = (byte)((payload.Length >> 16) & 0xFF);
        frame[6] = (byte)((payload.Length >> 8) & 0xFF);
        frame[7] = (byte)(payload.Length & 0xFF);

        if (payload.Length > 0)
        {
            Buffer.BlockCopy(payload, 0, frame, 8, payload.Length);
        }

        return frame;
    }

    public static async Task<OwbtFrame?> TryReadFrameAsync(Stream stream, CancellationToken ct = default)
    {
        byte[] header = new byte[8];
        if (!await ReadExactAsync(stream, header, 0, 8, ct).ConfigureAwait(false))
        {
            return null;
        }

        if (header[0] != FrameMagic[0] ||
            header[1] != FrameMagic[1] ||
            header[2] != FrameMagic[2] ||
            header[3] != FrameMagic[3])
        {
            return null;
        }

        byte frameType = header[4];
        int length = (header[5] << 16) | (header[6] << 8) | header[7];
        if (length < 0 || length > MaxFramePayloadBytes)
        {
            return null;
        }

        byte[] payload = new byte[length];
        if (length > 0 && !await ReadExactAsync(stream, payload, 0, length, ct).ConfigureAwait(false))
        {
            return null;
        }

        return new OwbtFrame(frameType, payload);
    }

    public static int GetSockAddrBthSize() => Marshal.SizeOf<SOCKADDR_BTH>();

    public void Connect(string macAddress)
    {
        DisconnectViewer();

        if (!BluetoothInteropService.ParseBluetoothAddress(macAddress, out ulong bthAddr))
        {
            throw new ArgumentException("Geçersiz Bluetooth MAC adresi.");
        }

        var cts = new CancellationTokenSource();
        lock (_clientSync)
        {
            _clientCts = cts;
        }

        _ = Task.Run(() => RunClientLoopAsync(bthAddr, macAddress.Trim(), cts.Token), cts.Token);
    }

    public void DisconnectViewer()
    {
        lock (_clientSync)
        {
            _isViewerConnected = false;
            try { _clientCts?.Cancel(); } catch { }
            _clientCts?.Dispose();
            _clientCts = null;

            if (_clientSocket != InvalidSocket)
            {
                SafeCloseSocket(_clientSocket);
                _clientSocket = InvalidSocket;
            }
        }
    }

    public void StartServer()
    {
        StopServer();

        var cts = new CancellationTokenSource();
        lock (_serverSync)
        {
            _serverCts = cts;
        }

        _ = Task.Run(() => RunServerLoopAsync(cts.Token), cts.Token);
    }

    public void StopServer()
    {
        List<IntPtr> toClose;
        lock (_serverSync)
        {
            _isServerRunning = false;
            try { _serverCts?.Cancel(); } catch { }
            _serverCts?.Dispose();
            _serverCts = null;

            if (_serverSocket != InvalidSocket)
            {
                SafeCloseSocket(_serverSocket);
                _serverSocket = InvalidSocket;
            }

            toClose = [.. _connectedPeers];
            _connectedPeers.Clear();
        }

        foreach (IntPtr peer in toClose)
        {
            SafeCloseSocket(peer);
        }

        ViewersChanged?.Invoke(0, Array.Empty<string>());
    }

    public void PublishFrame(byte[] jpeg, int battery, bool charging, double? tempC, bool flashOn, string mode)
    {
        if (!_isServerRunning || jpeg.Length == 0 || jpeg.Length > MaxFramePayloadBytes)
        {
            return;
        }

        List<IntPtr> snapshot;
        lock (_serverSync)
        {
            if (_connectedPeers.Count == 0)
            {
                return;
            }
            snapshot = [.. _connectedPeers];
        }

        byte[]? telemetryFrame = null;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (nowMs - _lastTelemetrySentMs >= 1000)
        {
            _lastTelemetrySentMs = nowMs;
            string telJson = JsonSerializer.Serialize(new
            {
                battery,
                charging,
                tempC,
                flashOn,
                mode
            });
            telemetryFrame = EncodeFrame(FrameTypeTelemetryJson, Encoding.UTF8.GetBytes(telJson));
        }

        byte[] jpegFrame = EncodeFrame(FrameTypeJpeg, jpeg);
        var deadPeers = new List<IntPtr>();

        foreach (IntPtr peer in snapshot)
        {
            if (telemetryFrame is not null && !SendAll(peer, telemetryFrame))
            {
                deadPeers.Add(peer);
                continue;
            }
            if (!SendAll(peer, jpegFrame))
            {
                deadPeers.Add(peer);
            }
        }

        if (deadPeers.Count > 0)
        {
            RemovePeers(deadPeers);
        }
    }

    public Task SendCommandAsync(object cmd, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            IntPtr sock;
            lock (_clientSync)
            {
                sock = _clientSocket;
            }

            if (!_isViewerConnected || sock == InvalidSocket)
            {
                throw new InvalidOperationException("Aktif Bluetooth RFCOMM izleyici bağlantısı yok.");
            }

            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(cmd));
            byte[] frame = EncodeFrame(FrameTypeCommandJson, payload);
            if (!SendAll(sock, frame))
            {
                throw new IOException("Bluetooth RFCOMM komutu gönderilemedi.");
            }
        }, ct);
    }

    private async Task RunClientLoopAsync(ulong bthAddr, string displayMac, CancellationToken ct)
    {
        IntPtr sock = InvalidSocket;
        try
        {
            if (!EnsureWinsockInitialized())
            {
                ErrorOccurred?.Invoke("Windows Bluetooth soket katmanı (Winsock) başlatılamadı.");
                return;
            }

            sock = WinsockSocket(AfBth, SockStream, BthProtoRfcomm);
            if (sock == InvalidSocket)
            {
                int err = WSAGetLastError();
                ErrorOccurred?.Invoke(DescribeWinsockError("Bluetooth soketi açılamadı", err));
                return;
            }

            lock (_clientSync)
            {
                if (ct.IsCancellationRequested)
                {
                    SafeCloseSocket(sock);
                    return;
                }
                _clientSocket = sock;
            }

            var remote = new SOCKADDR_BTH
            {
                addressFamily = AfBth,
                btAddr = bthAddr,
                serviceClassId = SppServiceClassId,
                port = 0 // 0 + SppServiceClassId triggers Windows SDP lookup for SPP RFCOMM channel.
            };

            int rc = WinsockConnect(sock, ref remote, Marshal.SizeOf<SOCKADDR_BTH>());
            if (rc != 0)
            {
                int err = WSAGetLastError();
                ErrorOccurred?.Invoke(DescribeWinsockError($"Bluetooth cihazına ({displayMac}) bağlanılamadı", err));
                return;
            }

            _isViewerConnected = true;

            int lastBattery = -1;
            bool lastCharging = false;
            double? lastTempC = null;
            bool lastFlashOn = false;
            string lastMode = "sd";
            long seq = 0;
            var frameTimes = new Queue<long>();

            using var stream = new WinsockBthStream(sock);
            while (!ct.IsCancellationRequested)
            {
                OwbtFrame? frame = await TryReadFrameAsync(stream, ct).ConfigureAwait(false);
                if (frame is null)
                {
                    break;
                }

                if (frame.Type == FrameTypeTelemetryJson)
                {
                    try
                    {
                        using JsonDocument doc = JsonDocument.Parse(frame.Payload);
                        JsonElement r = doc.RootElement;
                        if (r.TryGetProperty("battery", out JsonElement bEl) && bEl.TryGetInt32(out int bVal))
                            lastBattery = bVal;
                        if (r.TryGetProperty("charging", out JsonElement cEl) && cEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            lastCharging = cEl.GetBoolean();
                        if (r.TryGetProperty("tempC", out JsonElement tEl) && tEl.TryGetDouble(out double tVal))
                            lastTempC = tVal;
                        if (r.TryGetProperty("flashOn", out JsonElement fEl) && fEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            lastFlashOn = fEl.GetBoolean();
                        if (r.TryGetProperty("mode", out JsonElement mEl) && mEl.ValueKind == JsonValueKind.String)
                            lastMode = mEl.GetString() ?? lastMode;
                    }
                    catch
                    {
                        // Ignore malformed telemetry frame.
                    }
                }
                else if (frame.Type == FrameTypeJpeg && frame.Payload.Length >= 4)
                {
                    seq++;
                    long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    frameTimes.Enqueue(nowMs);
                    while (frameTimes.Count > 0 && nowMs - frameTimes.Peek() > 3000)
                    {
                        frameTimes.Dequeue();
                    }

                    double fps = frameTimes.Count >= 2
                        ? Math.Round((frameTimes.Count - 1) / Math.Max(0.25, (nowMs - frameTimes.Peek()) / 1000.0), 1)
                        : 1.0;

                    string dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(frame.Payload);
                    FrameReceived?.Invoke(new ViewerFrameEvent(
                        dataUrl,
                        seq,
                        lastBattery,
                        lastCharging,
                        lastTempC,
                        lastFlashOn,
                        lastMode,
                        fps));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on disconnect.
        }
        catch (DllNotFoundException)
        {
            ErrorOccurred?.Invoke("Bluetooth RFCOMM yalnızca Windows üzerinde desteklenir.");
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                ErrorOccurred?.Invoke($"Bluetooth bağlantı hatası: {ex.Message}");
            }
        }
        finally
        {
            _isViewerConnected = false;
            lock (_clientSync)
            {
                if (_clientSocket == sock && sock != InvalidSocket)
                {
                    SafeCloseSocket(sock);
                    _clientSocket = InvalidSocket;
                }
            }
        }
    }

    private async Task RunServerLoopAsync(CancellationToken ct)
    {
        IntPtr listenSock = InvalidSocket;
        try
        {
            if (!EnsureWinsockInitialized())
            {
                ErrorOccurred?.Invoke("Windows Bluetooth soket katmanı (Winsock) başlatılamadı.");
                return;
            }

            listenSock = WinsockSocket(AfBth, SockStream, BthProtoRfcomm);
            if (listenSock == InvalidSocket)
            {
                int err = WSAGetLastError();
                ErrorOccurred?.Invoke(DescribeWinsockError("Bluetooth RFCOMM sunucu soketi açılamadı", err));
                return;
            }

            lock (_serverSync)
            {
                if (ct.IsCancellationRequested)
                {
                    SafeCloseSocket(listenSock);
                    return;
                }
                _serverSocket = listenSock;
            }

            var local = new SOCKADDR_BTH
            {
                addressFamily = AfBth,
                btAddr = 0,
                serviceClassId = Guid.Empty,
                port = BtPortAny
            };

            if (WinsockBind(listenSock, ref local, Marshal.SizeOf<SOCKADDR_BTH>()) != 0)
            {
                int err = WSAGetLastError();
                ErrorOccurred?.Invoke(DescribeWinsockError("Bluetooth RFCOMM sunucusu bağlanamadı", err));
                return;
            }

            if (WinsockListen(listenSock, 4) != 0)
            {
                int err = WSAGetLastError();
                ErrorOccurred?.Invoke(DescribeWinsockError("Bluetooth RFCOMM dinleme başlatılamadı", err));
                return;
            }

            _isServerRunning = true;

            while (!ct.IsCancellationRequested)
            {
                var remoteAddr = new SOCKADDR_BTH();
                int addrLen = Marshal.SizeOf<SOCKADDR_BTH>();
                IntPtr clientSock = WinsockAccept(listenSock, ref remoteAddr, ref addrLen);
                if (clientSock == InvalidSocket)
                {
                    if (ct.IsCancellationRequested) break;
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    continue;
                }

                string peerMac = BluetoothInteropService.FormatBluetoothAddress(remoteAddr.btAddr);
                lock (_serverSync)
                {
                    _connectedPeers.Add(clientSock);
                }
                NotifyViewersChanged();

                _ = Task.Run(() => HandleServerPeerReadLoopAsync(clientSock, peerMac, ct), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on stop.
        }
        catch (DllNotFoundException)
        {
            ErrorOccurred?.Invoke("Bluetooth RFCOMM sunucusu yalnızca Windows üzerinde desteklenir.");
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                ErrorOccurred?.Invoke($"Bluetooth yayın sunucusu hatası: {ex.Message}");
            }
        }
        finally
        {
            _isServerRunning = false;
            lock (_serverSync)
            {
                if (_serverSocket == listenSock && listenSock != InvalidSocket)
                {
                    SafeCloseSocket(listenSock);
                    _serverSocket = InvalidSocket;
                }
            }
        }
    }

    private async Task HandleServerPeerReadLoopAsync(IntPtr peerSock, string peerMac, CancellationToken ct)
    {
        try
        {
            using var stream = new WinsockBthStream(peerSock);
            while (!ct.IsCancellationRequested)
            {
                OwbtFrame? frame = await TryReadFrameAsync(stream, ct).ConfigureAwait(false);
                if (frame is null)
                {
                    break;
                }

                if (frame.Type == FrameTypeCommandJson)
                {
                    string rawJson = Encoding.UTF8.GetString(frame.Payload);
                    try
                    {
                        using JsonDocument doc = JsonDocument.Parse(rawJson);
                        string cmdType = doc.RootElement.TryGetProperty("type", out JsonElement tEl)
                            ? (tEl.GetString() ?? "").Trim().ToLowerInvariant()
                            : "";
                        if (!string.IsNullOrEmpty(cmdType))
                        {
                            CommandReceived?.Invoke(cmdType, rawJson);
                        }
                    }
                    catch
                    {
                        // Ignore malformed command JSON.
                    }
                }
            }
        }
        catch
        {
            // Peer disconnected.
        }
        finally
        {
            RemovePeers([peerSock]);
        }
    }

    private void RemovePeers(List<IntPtr> deadPeers)
    {
        lock (_serverSync)
        {
            foreach (IntPtr p in deadPeers)
            {
                _connectedPeers.Remove(p);
                SafeCloseSocket(p);
            }
        }
        NotifyViewersChanged();
    }

    private void NotifyViewersChanged()
    {
        int count;
        lock (_serverSync)
        {
            count = _connectedPeers.Count;
        }
        var labels = Enumerable.Range(1, count).Select(i => $"Bluetooth İzleyici #{i}").ToList();
        ViewersChanged?.Invoke(count, labels);
    }

    private static bool SendAll(IntPtr sock, byte[] data)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            int sent = WinsockSend(sock, data, offset, data.Length - offset, 0);
            if (sent <= 0)
            {
                return false;
            }
            offset += sent;
        }
        return true;
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
    {
        int total = 0;
        while (total < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset + total, count - total), ct).ConfigureAwait(false);
            if (read <= 0)
            {
                return false;
            }
            total += read;
        }
        return true;
    }

    private static bool EnsureWinsockInitialized()
    {
        lock (WsaSync)
        {
            if (_wsaInitialized) return true;
            try
            {
                int rc = WSAStartup(0x0202, out _);
                _wsaInitialized = rc == 0;
                return _wsaInitialized;
            }
            catch
            {
                return false;
            }
        }
    }

    private static string DescribeWinsockError(string prefix, int wsaErr)
    {
        return wsaErr switch
        {
            10047 => $"{prefix}: Bilgisayarda Bluetooth radyosu kapalı veya kullanılamıyor.",
            10060 => $"{prefix}: Zaman aşımı. Karşı cihazda Owlwatch Bluetooth yayını açık mı?",
            10061 => $"{prefix}: Karşı cihaz Bluetooth yayını dinlemiyor.",
            10064 or 10065 => $"{prefix}: Cihaza ulaşılamıyor; Bluetooth açık ve kapsama alanında olduğundan emin olun.",
            _ => $"{prefix} (Winsock kodu: {wsaErr})."
        };
    }

    private static void SafeCloseSocket(IntPtr sock)
    {
        if (sock == InvalidSocket || sock == IntPtr.Zero) return;
        try { WinsockCloseSocket(sock); } catch { }
    }

    public void Dispose()
    {
        StopServer();
        DisconnectViewer();
    }

    private sealed class WinsockBthStream(IntPtr socket) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count <= 0) return 0;
            byte[] tmp = offset == 0 ? buffer : new byte[count];
            int n = WinsockRecv(socket, tmp, count, 0);
            if (n <= 0) return 0;
            if (offset != 0)
            {
                Buffer.BlockCopy(tmp, 0, buffer, offset, n);
            }
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return Task.Run(() => Read(buffer, offset, count), cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return new ValueTask<int>(Task.Run(() =>
            {
                byte[] tmp = new byte[buffer.Length];
                int n = Read(tmp, 0, tmp.Length);
                if (n > 0)
                {
                    tmp.AsSpan(0, n).CopyTo(buffer.Span);
                }
                return n;
            }, cancellationToken));
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            byte[] slice = offset == 0 && count == buffer.Length ? buffer : buffer[offset..(offset + count)];
            if (!SendAll(socket, slice))
            {
                throw new IOException("Bluetooth RFCOMM yazma hatası.");
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SOCKADDR_BTH
    {
        public ushort addressFamily;
        public ulong btAddr;
        public Guid serviceClassId;
        public uint port;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WSAData
    {
        public ushort wVersion;
        public ushort wHighVersion;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 257)] public byte[] szDescription;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 129)] public byte[] szSystemStatus;
        public ushort iMaxSockets;
        public ushort iMaxUdpDg;
        public IntPtr lpVendorInfo;
    }

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int WSAStartup(ushort wVersionRequested, out WSAData lpWSAData);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int WSAGetLastError();

    [DllImport("ws2_32.dll", EntryPoint = "socket", SetLastError = true)]
    private static extern IntPtr WinsockSocket(int af, int type, int protocol);

    [DllImport("ws2_32.dll", EntryPoint = "connect", SetLastError = true)]
    private static extern int WinsockConnect(IntPtr s, ref SOCKADDR_BTH name, int namelen);

    [DllImport("ws2_32.dll", EntryPoint = "bind", SetLastError = true)]
    private static extern int WinsockBind(IntPtr s, ref SOCKADDR_BTH name, int namelen);

    [DllImport("ws2_32.dll", EntryPoint = "listen", SetLastError = true)]
    private static extern int WinsockListen(IntPtr s, int backlog);

    [DllImport("ws2_32.dll", EntryPoint = "accept", SetLastError = true)]
    private static extern IntPtr WinsockAccept(IntPtr s, ref SOCKADDR_BTH addr, ref int addrlen);

    [DllImport("ws2_32.dll", EntryPoint = "recv", SetLastError = true)]
    private static extern int WinsockRecv(IntPtr s, [Out] byte[] buf, int len, int flags);

    [DllImport("ws2_32.dll", EntryPoint = "send", SetLastError = true)]
    private static extern int WinsockSend(IntPtr s, byte[] buf, int len, int flags);

    private static int WinsockSend(IntPtr s, byte[] buf, int offset, int len, int flags)
    {
        if (offset == 0)
        {
            return WinsockSend(s, buf, len, flags);
        }
        byte[] slice = new byte[len];
        Buffer.BlockCopy(buf, offset, slice, 0, len);
        return WinsockSend(s, slice, len, flags);
    }

    [DllImport("ws2_32.dll", EntryPoint = "closesocket", SetLastError = true)]
    private static extern int WinsockCloseSocket(IntPtr s);
}
