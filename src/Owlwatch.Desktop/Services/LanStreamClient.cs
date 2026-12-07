using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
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
    private readonly HttpClient _http;
    private CancellationTokenSource? _cts;
    private string? _baseUrl;
    private string? _pin;

    public event Action<ViewerFrameEvent>? FrameReceived;
    public event Action<string>? ErrorOccurred;

    public LanStreamClient()
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
    }

    public void Connect(string ipOrHostPort, int defaultPort, string pin)
    {
        Disconnect();
        string validPin = PinValidator.RequireValidPin(pin);
        string endpoint = NormalizeEndpoint(ipOrHostPort, defaultPort);

        _baseUrl = $"http://{endpoint}";
        _pin = validPin;
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        _ = Task.Run(() => PollLoopAsync(_baseUrl, validPin, ct), ct);
    }

    public async Task SendCommandAsync(object commandPayload, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_baseUrl) || string.IsNullOrEmpty(_pin))
        {
            throw new InvalidOperationException("Aktif LAN izleme bağlantısı yok.");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/command");
        req.Headers.TryAddWithoutValidation("X-Owl-Pin", _pin);
        req.Content = new StringContent(JsonSerializer.Serialize(commandPayload), Encoding.UTF8, "application/json");
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public void Disconnect()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _baseUrl = null;
        _pin = null;
    }

    private async Task PollLoopAsync(string baseUrl, string pin, CancellationToken ct)
    {
        long afterSeq = 0;
        var frameTimes = new Queue<long>();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/frame?afterSeq={afterSeq}&wait=1");
                req.Headers.TryAddWithoutValidation("X-Owl-Pin", pin);

                using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                {
                    ErrorOccurred?.Invoke("PIN kodu hatalı veya reddedildi.");
                    Disconnect();
                    return;
                }

                if (resp.StatusCode == HttpStatusCode.NoContent)
                {
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                {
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
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke($"LAN bağlantı hatası: {ex.Message}");
                try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private static string NormalizeEndpoint(string raw, int defaultPort)
    {
        string trimmed = raw.Trim();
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
        Disconnect();
        _http.Dispose();
    }
}
