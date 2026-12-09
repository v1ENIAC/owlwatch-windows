using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Owlwatch.Desktop.Security;

namespace Owlwatch.Desktop.Services;

public sealed record ViewerFrameEvent(
    string DataUrl,
    long Seq,
    int Battery,
    bool Charging,
    double? TempC,
    bool FlashOn,
    string Mode,
    double Fps
);

/// <summary>
/// Android `HttpStreamViewerClient.kt` ile 1-1 eşleşen, proxy'siz (`UseProxy = false`),
/// HTTP/1.1 Keep-Alive ve otomatik resync destekli LAN/IP:Port izleme istemcisi.
/// </summary>
public sealed class LanStreamClient : IDisposable
{
    private const int ReadTimeoutMs = 8_000;
    private const int LanReadTimeoutMs = 5_000;
    private static readonly Regex HostPortExtractRegex = new(
        @"([0-9a-zA-Z._-]+:\d{2,5})",
        RegexOptions.Compiled);
    private static readonly byte[] WakeProbeBytes = Encoding.UTF8.GetBytes(LanDiscoveryService.AndroidProbePayload);

    private sealed class ViewerSession(Func<string?> resolveEndpoint, string pin, string? broadcastId)
    {
        public readonly Func<string?> ResolveEndpoint = resolveEndpoint;
        public readonly string Pin = pin;
        public readonly string? BroadcastId = broadcastId;
        public readonly string ViewerId = Guid.NewGuid().ToString("N");
        public readonly CancellationTokenSource Cancellation = new();
        public volatile string? Endpoint;
    }

    private readonly HttpClient _http;
    private ViewerSession? _session;

    public event Action<ViewerFrameEvent>? FrameReceived;
    public event Action<string>? ErrorOccurred;

    public LanStreamClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(4),
            PooledConnectionLifetime = TimeSpan.FromSeconds(30),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(8),
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None
        };

        _http = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public void Connect(string ipOrHostPort, int defaultPort, string pin)
    {
        string validPin = PinValidator.RequireValidPin(pin);
        string endpoint = NormalizeEndpoint(ipOrHostPort, defaultPort);
        StartSession(new ViewerSession(() => endpoint, validPin, null));
    }

    public void ConnectById(string broadcastId, string password, Func<string?> resolveEndpoint)
    {
        if (!LanBroadcastIdentity.IsValidId(broadcastId))
            throw new ArgumentException("Yayın kimliği 5 haneli olmalıdır.");
        StartSession(new ViewerSession(resolveEndpoint, LanBroadcastIdentity.RequirePassword(password), broadcastId));
    }

    private void StartSession(ViewerSession session)
    {
        CancellationToken ct = session.Cancellation.Token;
        var previous = Interlocked.Exchange(ref _session, session);
        if (previous is not null) StopSession(previous, sendDisconnectCommand: true);
        _ = Task.Run(() => PollLoopAsync(session, ct), ct);
    }

    public async Task SendCommandAsync(object commandPayload, CancellationToken ct = default)
    {
        ViewerSession? session = Volatile.Read(ref _session);
        if (session?.Endpoint is not string endpoint)
            throw new InvalidOperationException("Aktif LAN izleme bağlantısı yok.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReadTimeoutMs);
        using var req = CreateRequest(HttpMethod.Post, endpoint, "/command", session);
        req.Content = new StringContent(JsonSerializer.Serialize(commandPayload), Encoding.UTF8, "application/json");
        using HttpResponseMessage resp = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public void Disconnect(bool sendDisconnectCommand = true)
    {
        var session = Interlocked.Exchange(ref _session, null);
        if (session is not null) StopSession(session, sendDisconnectCommand);
    }

    private void StopSession(ViewerSession session, bool sendDisconnectCommand)
    {
        string? endpoint = session.Endpoint;
        session.Cancellation.Cancel();
        session.Cancellation.Dispose();

        if (sendDisconnectCommand && endpoint is not null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                    using var req = CreateRequest(HttpMethod.Post, endpoint, "/command", session);
                    req.Content = new StringContent("{\"type\":\"disconnect\"}", Encoding.UTF8, "application/json");
                    using HttpResponseMessage response = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
            });
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string endpoint, string path, ViewerSession session)
    {
        var request = new HttpRequestMessage(method, $"http://{endpoint}{path}") { Version = HttpVersion.Version11 };
        if (session.BroadcastId is string id)
        {
            request.Headers.TryAddWithoutValidation(LanBroadcastIdentity.IdHeader, id);
            request.Headers.TryAddWithoutValidation(LanBroadcastIdentity.PasswordHeader, LanBroadcastIdentity.EncodePassword(session.Pin));
        }
        else
        {
            request.Headers.TryAddWithoutValidation("X-Owl-Pin", session.Pin);
        }
        request.Headers.TryAddWithoutValidation("X-Owl-Viewer-Id", session.ViewerId);
        return request;
    }

    private void FailSession(ViewerSession session, string message)
    {
        if (Interlocked.CompareExchange(ref _session, null, session) != session) return;
        StopSession(session, sendDisconnectCommand: false);
        ErrorOccurred?.Invoke(message);
    }

    private async Task PollLoopAsync(ViewerSession session, CancellationToken ct)
    {
        long afterSeq = 0;
        int consecutiveErrors = 0;
        bool hadFrame = false;
        var frameTimes = new Queue<long>();
        string? endpoint = null;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                string? discoveredEndpoint = session.ResolveEndpoint();
                if (discoveredEndpoint is not null && discoveredEndpoint != endpoint)
                {
                    afterSeq = 0;
                    endpoint = discoveredEndpoint;
                    session.Endpoint = null;
                }
                if (endpoint is null)
                {
                    if (consecutiveErrors++ == 0)
                        ErrorOccurred?.Invoke($"Yerel ağda {session.BroadcastId} kimlikli yayın aranıyor…");
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(session.BroadcastId is null ? ReadTimeoutMs : LanReadTimeoutMs);
                using var req = CreateRequest(HttpMethod.Get, endpoint, $"/frame?afterSeq={afterSeq}&wait=1", session);
                using HttpResponseMessage resp = await _http.SendAsync(
                    req,
                    HttpCompletionOption.ResponseContentRead,
                    reqCts.Token).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                session.Endpoint = endpoint;

                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                {
                    FailSession(session, "Yayın şifresi hatalı veya reddedildi.");
                    return;
                }
                if (resp.StatusCode == HttpStatusCode.Conflict && session.BroadcastId is not null)
                {
                    string? updatedEndpoint = session.ResolveEndpoint();
                    if (updatedEndpoint is not null && updatedEndpoint != endpoint)
                    {
                        afterSeq = 0;
                        endpoint = updatedEndpoint;
                        continue;
                    }
                    FailSession(session, "Yayın kimliği değişti. Yeni kimlikle bağlanın.");
                    return;
                }
                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    FailSession(session, "Maksimum 5 izleyici sınırına ulaşıldı.");
                    return;
                }

                if (resp.StatusCode == HttpStatusCode.NoContent)
                {
                    consecutiveErrors = 0;
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    consecutiveErrors++;
                    afterSeq = 0;
                    endpoint = null;
                    if (consecutiveErrors == 1)
                        ErrorOccurred?.Invoke($"Bağlantı bekleniyor: HTTP {(int)resp.StatusCode}");
                    int errDelay = hadFrame && consecutiveErrors < 3 ? 200 : 500;
                    await Task.Delay(errDelay, ct).ConfigureAwait(false);
                    continue;
                }

                byte[] bytes = await resp.Content.ReadAsByteArrayAsync(reqCts.Token).ConfigureAwait(false);
                if (bytes.Length < 4)
                {
                    continue;
                }

                consecutiveErrors = 0;
                hadFrame = true;

                if (TryGetHeaderLong(resp, "X-Owl-Seq", out long seq))
                {
                    afterSeq = seq;
                }
                else
                {
                    afterSeq++;
                }

                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                frameTimes.Enqueue(nowMs);
                while (frameTimes.Count > 0 && nowMs - frameTimes.Peek() > 3000)
                {
                    frameTimes.Dequeue();
                }

                double rollingFps = frameTimes.Count >= 2
                    ? Math.Round((frameTimes.Count - 1) / Math.Max(0.25, (nowMs - frameTimes.Peek()) / 1000.0), 1)
                    : 1.0;

                double fps = TryGetHeaderDouble(resp, "X-Owl-Fps", out double serverFps) && serverFps > 0
                    ? Math.Round(serverFps, 1)
                    : rollingFps;

                int battery = TryGetHeaderInt(resp, "X-Owl-Battery", out int parsedBat) && parsedBat is >= 0 and <= 100
                    ? parsedBat
                    : -1;
                bool charging = TryGetHeaderBool(resp, "X-Owl-Charging");
                double? tempC = TryGetHeaderDouble(resp, "X-Owl-Temp", out double parsedTemp)
                    ? parsedTemp
                    : null;

                bool flashOn = TryGetHeaderBool(resp, "X-Owl-Flash");
                string mode = TryGetHeaderString(resp, "X-Owl-Mode") ?? "hd";

                string dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(bytes);
                if (!ct.IsCancellationRequested)
                    FrameReceived?.Invoke(new ViewerFrameEvent(dataUrl, afterSeq, battery, charging, tempC, flashOn, mode, fps));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                consecutiveErrors++;
                afterSeq = 0;
                if (session.BroadcastId is null &&
                    Uri.TryCreate($"http://{endpoint}", UriKind.Absolute, out Uri? uri))
                    SendBestEffortWakePing(uri.Host);
                else
                    endpoint = null;
                if (!ct.IsCancellationRequested && consecutiveErrors == 1)
                    ErrorOccurred?.Invoke($"Bağlantı bekleniyor: {ex.Message}");

                int delayMs = hadFrame && consecutiveErrors < 3 ? 200 : 500;
                try { await Task.Delay(delayMs, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private static void SendBestEffortWakePing(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return;
        }

        try
        {
            using var udp = new UdpClient();
            udp.Send(WakeProbeBytes, WakeProbeBytes.Length, host, LanDiscoveryService.AndroidDiscoveryPort);
        }
        catch
        {
            // Best-effort ARP/Wi-Fi wake ping; ignore transient socket errors.
        }
    }

    public static string NormalizeEndpoint(string raw, int defaultPort)
    {
        string trimmed = (raw ?? "").Trim();
        if (trimmed.StartsWith("Owlwatch:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["Owlwatch:".Length..].Trim();
        }

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["http://".Length..];
        }
        else if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["https://".Length..];
        }

        Match hostPortMatch = HostPortExtractRegex.Match(trimmed);
        if (hostPortMatch.Success)
        {
            return hostPortMatch.Groups[1].Value.Trim();
        }

        trimmed = trimmed.Trim().Trim('/');
        int slashIdx = trimmed.IndexOf('/');
        if (slashIdx >= 0)
        {
            trimmed = trimmed[..slashIdx].Trim();
        }

        if (string.IsNullOrEmpty(trimmed))
        {
            throw new ArgumentException("IP adresi boş olamaz.");
        }

        if (trimmed.Contains(':', StringComparison.Ordinal))
        {
            return trimmed;
        }

        return $"{trimmed}:{defaultPort}";
    }

    private static string? TryGetHeaderString(HttpResponseMessage resp, string name)
    {
        if (resp.Headers.TryGetValues(name, out var vals))
        {
            return vals.FirstOrDefault()?.Trim();
        }
        if (resp.Content.Headers.TryGetValues(name, out var contentVals))
        {
            return contentVals.FirstOrDefault()?.Trim();
        }
        return null;
    }

    private static bool TryGetHeaderLong(HttpResponseMessage resp, string name, out long value)
    {
        value = 0;
        string? raw = TryGetHeaderString(resp, name);
        return !string.IsNullOrEmpty(raw) && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetHeaderInt(HttpResponseMessage resp, string name, out int value)
    {
        value = -1;
        string? raw = TryGetHeaderString(resp, name);
        return !string.IsNullOrEmpty(raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetHeaderDouble(HttpResponseMessage resp, string name, out double value)
    {
        value = 0;
        string? raw = TryGetHeaderString(resp, name);
        return !string.IsNullOrEmpty(raw) && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetHeaderBool(HttpResponseMessage resp, string name)
    {
        string? raw = TryGetHeaderString(resp, name);
        return string.Equals(raw, "1", StringComparison.Ordinal) ||
               string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        Disconnect(sendDisconnectCommand: true);
        _http.Dispose();
    }
}
