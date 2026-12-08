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
/// Kapalı Devre LAN veya doğrudan IP:Port uç noktasına PIN ile bağlanıp kareleri çeken istemci.
/// </summary>
public sealed class LanStreamClient : IDisposable
{
    private static readonly Regex HostPortExtractRegex = new(
        @"([0-9a-zA-Z._-]+:\d{2,5})",
        RegexOptions.Compiled);
    private static readonly byte[] WakeProbeBytes = Encoding.UTF8.GetBytes(LanDiscoveryService.AndroidProbePayload);

    private readonly HttpClient _http;
    private CancellationTokenSource? _cts;
    private string? _baseUrl;
    private string? _pin;
    private string? _viewerId;

    public event Action<ViewerFrameEvent>? FrameReceived;
    public event Action<string>? ErrorOccurred;

    public LanStreamClient()
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(4),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
    }

    public void Connect(string ipOrHostPort, int defaultPort, string pin)
    {
        Disconnect(sendDisconnectCommand: true);
        string validPin = PinValidator.RequireValidPin(pin);
        string endpoint = NormalizeEndpoint(ipOrHostPort, defaultPort);
        string viewerId = Guid.NewGuid().ToString("N");

        _baseUrl = $"http://{endpoint}";
        _pin = validPin;
        _viewerId = viewerId;
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        _ = Task.Run(() => PollLoopAsync(_baseUrl, validPin, viewerId, ct), ct);
    }

    public async Task SendCommandAsync(object commandPayload, CancellationToken ct = default)
    {
        string? baseUrl = _baseUrl;
        string? pin = _pin;
        string? viewerId = _viewerId;

        if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(pin))
        {
            throw new InvalidOperationException("Aktif LAN izleme bağlantısı yok.");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/command");
        req.Headers.TryAddWithoutValidation("X-Owl-Pin", pin);
        if (!string.IsNullOrEmpty(viewerId))
        {
            req.Headers.TryAddWithoutValidation("X-Owl-Viewer-Id", viewerId);
        }
        req.Content = new StringContent(JsonSerializer.Serialize(commandPayload), Encoding.UTF8, "application/json");
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public void Disconnect(bool sendDisconnectCommand = true)
    {
        string? prevUrl = _baseUrl;
        string? prevPin = _pin;
        string? prevViewerId = _viewerId;

        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _baseUrl = null;
        _pin = null;
        _viewerId = null;

        if (sendDisconnectCommand && !string.IsNullOrEmpty(prevUrl) && !string.IsNullOrEmpty(prevPin))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var quickCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"{prevUrl}/command");
                    req.Headers.TryAddWithoutValidation("X-Owl-Pin", prevPin);
                    if (!string.IsNullOrEmpty(prevViewerId))
                    {
                        req.Headers.TryAddWithoutValidation("X-Owl-Viewer-Id", prevViewerId);
                    }
                    req.Content = new StringContent("{\"type\":\"disconnect\"}", Encoding.UTF8, "application/json");
                    using HttpResponseMessage _ = await _http.SendAsync(req, quickCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort disconnect notification; ignore network errors on teardown.
                }
            });
        }
    }

    private async Task PollLoopAsync(string baseUrl, string pin, string viewerId, CancellationToken ct)
    {
        long afterSeq = 0;
        bool initialErrorReported = false;
        var frameTimes = new Queue<long>();
        string wakeHost = Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? parsedUri) ? parsedUri.Host : "";

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/frame?afterSeq={afterSeq}&wait=1");
                req.Headers.TryAddWithoutValidation("X-Owl-Pin", pin);
                req.Headers.TryAddWithoutValidation("X-Owl-Viewer-Id", viewerId);

                using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                {
                    ErrorOccurred?.Invoke("PIN kodu hatalı veya reddedildi.");
                    Disconnect(sendDisconnectCommand: false);
                    return;
                }

                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    ErrorOccurred?.Invoke("Maksimum 5 izleyici sınırına ulaşıldı.");
                    Disconnect(sendDisconnectCommand: false);
                    return;
                }

                if (resp.StatusCode == HttpStatusCode.NoContent)
                {
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    if (afterSeq == 0 && !initialErrorReported)
                    {
                        initialErrorReported = true;
                        ErrorOccurred?.Invoke($"Yayıncı bağlantı hatası: HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase ?? "Yanıt yok"}).");
                    }
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if (bytes.Length < 4)
                {
                    continue;
                }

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

                double fps = frameTimes.Count >= 2
                    ? Math.Round((frameTimes.Count - 1) / Math.Max(0.25, (nowMs - frameTimes.Peek()) / 1000.0), 1)
                    : 1.0;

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
                FrameReceived?.Invoke(new ViewerFrameEvent(dataUrl, afterSeq, battery, charging, tempC, flashOn, mode, fps));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (afterSeq == 0 && !initialErrorReported)
                {
                    initialErrorReported = true;
                }
                ErrorOccurred?.Invoke($"LAN bağlantı hatası: {ex.Message}");
                SendBestEffortWakePing(wakeHost);
                try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch { break; }
            }
            catch (Exception ex)
            {
                if (afterSeq == 0 && !initialErrorReported)
                {
                    initialErrorReported = true;
                }
                ErrorOccurred?.Invoke($"LAN bağlantı hatası: {ex.Message}");
                try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch { break; }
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
