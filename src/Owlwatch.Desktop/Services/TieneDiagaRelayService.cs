using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Owlwatch.Desktop.Security;

namespace Owlwatch.Desktop.Services;

public sealed record RelayCommandDto(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("enabled")] bool? Enabled,
    [property: JsonPropertyName("preset")] string? Preset,
    [property: JsonPropertyName("ts")] long? Ts
);

public sealed record RelayFramePushResult(
    long Seq,
    IReadOnlyList<RelayCommandDto> Commands,
    long RttMs
);

/// <summary>
/// TieneDiaga bulut rölesi istemcisi:
/// - `POST /api/owlwatch/pair/claim` (6 haneli kod -> DPAPI şifreli `owd_` jetonu)
/// - Keep-Alive `POST /api/owlwatch/stream/frame` (`X-Owl-Token` + `Authorization: Bearer` + `X-Owl-Client-Seq`)
/// - `GET /api/owlwatch/stream/frame?wait=1` sıfır gecikmeli long-poll izleyici.
/// </summary>
public sealed class TieneDiagaRelayService : IDisposable
{
    public const int MaxFrameBytes = 512 * 1024;

    private readonly HttpClient _http;
    private readonly DpapiTokenStore _tokenStore;
    private long _clientSeq;

    public TieneDiagaRelayService(DpapiTokenStore tokenStore, HttpMessageHandler? customHandler = null)
    {
        _tokenStore = tokenStore;
        HttpMessageHandler handler = customHandler ?? new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            MaxConnectionsPerServer = 6,
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = false
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    public object GetSafePairingStatus()
    {
        StoredDeviceCredentials? creds = _tokenStore.Load();
        if (creds is null)
        {
            return new { paired = false, deviceId = "", deviceName = "" };
        }
        return new { paired = true, deviceId = creds.DeviceId, deviceName = creds.DeviceName };
    }

    public void Unpair()
    {
        _tokenStore.Clear();
        Interlocked.Exchange(ref _clientSeq, 0);
    }

    public async Task<object> ClaimPairCodeAsync(string origin, string code, string deviceName, CancellationToken ct = default)
    {
        string cleanCode = code.Replace(" ", "", StringComparison.Ordinal).Trim();
        if (cleanCode.Length != 6 || !cleanCode.All(char.IsDigit))
        {
            throw new ArgumentException("Eşleştirme kodu 6 haneli rakam olmalıdır.");
        }

        Uri endpoint = HostAllowlistValidator.RequireAllowedHttpsUri($"{origin.TrimEnd('/')}/api/owlwatch/pair/claim");
        string safeName = string.IsNullOrWhiteSpace(deviceName) ? Environment.MachineName : deviceName.Trim();
        if (safeName.Length > 64) safeName = safeName[..64];

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { code = cleanCode, deviceName = safeName }),
                Encoding.UTF8,
                "application/json")
        };

        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Eşleştirme başarısız (HTTP {(int)resp.StatusCode}): {ExtractError(body)}");
        }

        using JsonDocument doc = JsonDocument.Parse(body);
        string deviceId = doc.RootElement.GetProperty("deviceId").GetString() ?? "";
        string returnedName = doc.RootElement.TryGetProperty("deviceName", out JsonElement dn)
            ? dn.GetString() ?? safeName
            : safeName;
        string token = doc.RootElement.GetProperty("token").GetString() ?? "";

        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Sunucu eksik eşleştirme verisi döndü.");
        }

        _tokenStore.Save(new StoredDeviceCredentials(deviceId, returnedName, token));
        Interlocked.Exchange(ref _clientSeq, 0);

        // Ham token JS'ye ASLA döndürülmez.
        return new { paired = true, deviceId, deviceName = returnedName };
    }

    public async Task<RelayFramePushResult> PushFrameAsync(
        string origin,
        byte[] jpegBytes,
        int battery = -1,
        bool charging = false,
        double? tempC = null,
        bool flashOn = false,
        string mode = "hd",
        CancellationToken ct = default)
    {
        StoredDeviceCredentials creds = _tokenStore.Load()
            ?? throw new InvalidOperationException("Cihaz TieneDiaga paneli ile eşleştirilmemiş.");

        if (jpegBytes.Length is < 4 or > MaxFrameBytes ||
            jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8 || jpegBytes[2] != 0xFF)
        {
            throw new ArgumentException("Geçersiz JPEG karesi veya 512 KB sınırı aşıldı.");
        }

        Uri endpoint = HostAllowlistValidator.RequireAllowedHttpsUri($"{origin.TrimEnd('/')}/api/owlwatch/stream/frame");
        long seq = Interlocked.Increment(ref _clientSeq);

        using var req = BuildFramePushRequest(endpoint, creds.Token, jpegBytes, seq, battery, charging, tempC, flashOn, mode);
        long started = Environment.TickCount64;
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        long rttMs = Math.Max(1, Environment.TickCount64 - started);

        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new UnauthorizedAccessException($"Cihaz jetonu reddedildi (HTTP {(int)resp.StatusCode}: {ExtractError(body)}).");
        }

        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Kare gönderilemedi (HTTP {(int)resp.StatusCode}).");
        }

        return ParseFramePushResponse(body, rttMs);
    }

    public static HttpRequestMessage BuildFramePushRequest(
        Uri endpoint,
        string token,
        byte[] jpegBytes,
        long clientSeq,
        int battery,
        bool charging,
        double? tempC,
        bool flashOn,
        string mode)
    {
        string cleanToken = token.Trim();
        var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Headers.TryAddWithoutValidation("X-Owl-Token", cleanToken);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cleanToken);
        req.Headers.TryAddWithoutValidation("X-Owl-Client-Seq", clientSeq.ToString(CultureInfo.InvariantCulture));
        req.Headers.TryAddWithoutValidation("X-Owl-Battery", Math.Clamp(battery, -1, 100).ToString(CultureInfo.InvariantCulture));
        req.Headers.TryAddWithoutValidation("X-Owl-Charging", charging ? "1" : "0");
        if (tempC.HasValue && double.IsFinite(tempC.Value))
        {
            req.Headers.TryAddWithoutValidation("X-Owl-Temp", tempC.Value.ToString("0.0", CultureInfo.InvariantCulture));
        }
        req.Headers.TryAddWithoutValidation("X-Owl-Flash", flashOn ? "1" : "0");
        req.Headers.TryAddWithoutValidation("X-Owl-Mode", (mode ?? "hd").Trim().ToLowerInvariant());

        var content = new ByteArrayContent(jpegBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        req.Content = content;
        return req;
    }

    public static RelayFramePushResult ParseFramePushResponse(string jsonBody, long rttMs)
    {
        using JsonDocument doc = JsonDocument.Parse(jsonBody);
        long seq = doc.RootElement.TryGetProperty("seq", out JsonElement seqEl) && seqEl.TryGetInt64(out long s) ? s : 0;
        var commands = new List<RelayCommandDto>();
        if (doc.RootElement.TryGetProperty("commands", out JsonElement cmdArr) && cmdArr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in cmdArr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string type = item.TryGetProperty("type", out JsonElement t) ? t.GetString() ?? "" : "";
                if (type is not ("flash" or "disconnect" or "quality")) continue;
                bool? enabled = item.TryGetProperty("enabled", out JsonElement en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? en.GetBoolean()
                    : null;
                string? preset = item.TryGetProperty("preset", out JsonElement pr) ? pr.GetString() : null;
                long? ts = item.TryGetProperty("ts", out JsonElement tsEl) && tsEl.TryGetInt64(out long tsVal) ? tsVal : null;
                commands.Add(new RelayCommandDto(type, enabled, preset, ts));
            }
        }
        return new RelayFramePushResult(seq, commands, rttMs);
    }

    private static string ExtractError(string body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out JsonElement err))
            {
                return err.GetString() ?? "unknown_error";
            }
        }
        catch
        {
            // Ignore non-JSON error body.
        }
        return "unknown_error";
    }

    public void Dispose() => _http.Dispose();
}
