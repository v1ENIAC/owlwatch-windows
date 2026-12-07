using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Owlwatch.Desktop.Models;
using Owlwatch.Desktop.Security;

namespace Owlwatch.Desktop.Services;

/// <summary>
/// Doğrudan GitHub Releases API (`v1ENIAC/owlwatch-windows`) üzerinden SemVer kontrolü ve
/// akış SHA-256 doğrulamalı OTA güncelleyici.
/// </summary>
public sealed class GitHubOtaService : IDisposable
{
    public const string DefaultReleasesLatestUrl = "https://api.github.com/repos/v1ENIAC/owlwatch-windows/releases/latest";
    public const long MaxExeBytes = 250L * 1024L * 1024L;

    private readonly HttpClient _http;
    private readonly string _releasesUrl;
    private string? _lastEtag;

    public GitHubOtaService(string releasesUrl = DefaultReleasesLatestUrl, HttpMessageHandler? customHandler = null)
    {
        HostAllowlistValidator.RequireAllowedHttpsUri(releasesUrl);
        _releasesUrl = releasesUrl;

        HttpMessageHandler handler = customHandler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Owlwatch-Windows-Desktop/1.0");
    }

    public static string GetCurrentVersionString()
    {
        Version? v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public static bool IsNewerVersion(string currentVersion, string candidateVersion)
    {
        if (!TryParseSemVer(currentVersion, out Version cur) || !TryParseSemVer(candidateVersion, out Version cand))
        {
            return false;
        }
        return cand > cur;
    }

    public static bool TryParseSemVer(string raw, out Version version)
    {
        string cleaned = (raw ?? "").Trim().TrimStart('v', 'V');
        int dash = cleaned.IndexOf('-');
        if (dash >= 0) cleaned = cleaned[..dash];
        return Version.TryParse(cleaned, out version!);
    }

    public static string? ParseSha256ForAsset(string sha256SumsText, string assetName)
    {
        if (string.IsNullOrWhiteSpace(sha256SumsText) || string.IsNullOrWhiteSpace(assetName))
        {
            return null;
        }

        foreach (string rawLine in sha256SumsText.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length < 66) continue;
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                string hash = parts[0].Trim().ToLowerInvariant();
                string file = parts[^1].Trim().TrimStart('*');
                if (file.Equals(assetName, StringComparison.OrdinalIgnoreCase) &&
                    hash.Length == 64 &&
                    hash.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
                {
                    return hash;
                }
            }
        }
        return null;
    }

    public async Task<UpdateReleaseInfo> CheckForUpdateAsync(CancellationToken ct = default)
    {
        string current = GetCurrentVersionString();
        using HttpResponseMessage resp = await GetWithSafeRedirectsAsync(_releasesUrl, "application/vnd.github+json", _lastEtag, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotModified)
        {
            return new UpdateReleaseInfo { UpdateAvailable = false, CurrentVersion = current, LatestVersion = current };
        }
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("GitHub deposunda yayın bulunamadı (404). Depo Public olduğundan emin olun.");
        }
        resp.EnsureSuccessStatusCode();

        if (resp.Headers.ETag is not null)
        {
            _lastEtag = resp.Headers.ETag.Tag;
        }

        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(json);
        string tagName = doc.RootElement.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() ?? "" : "";
        string notes = doc.RootElement.TryGetProperty("body", out JsonElement bodyEl) ? bodyEl.GetString() ?? "" : "";
        string latestVer = tagName.TrimStart('v', 'V');

        string? exeUrl = null;
        string? exeName = null;
        long exeSize = 0;
        string? shaSumsUrl = null;
        string? manifestUrl = null;

        if (doc.RootElement.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
                string dlUrl = asset.TryGetProperty("browser_download_url", out JsonElement u) ? u.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(name) || !HostAllowlistValidator.IsAllowedHttpsUrl(dlUrl))
                {
                    continue;
                }

                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    exeName = name;
                    exeUrl = dlUrl;
                    exeSize = asset.TryGetProperty("size", out JsonElement sz) && sz.TryGetInt64(out long l) ? l : 0;
                }
                else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    shaSumsUrl = dlUrl;
                }
                else if (name.Equals("release-manifest-windows.json", StringComparison.OrdinalIgnoreCase))
                {
                    manifestUrl = dlUrl;
                }
            }
        }

        string sha256 = "";
        if (!string.IsNullOrEmpty(manifestUrl))
        {
            using HttpResponseMessage mResp = await GetWithSafeRedirectsAsync(manifestUrl, "application/json", null, ct).ConfigureAwait(false);
            if (mResp.IsSuccessStatusCode)
            {
                string mJson = await mResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using JsonDocument mDoc = JsonDocument.Parse(mJson);
                if (mDoc.RootElement.TryGetProperty("sha256", out JsonElement sEl))
                {
                    sha256 = (sEl.GetString() ?? "").Trim().ToLowerInvariant();
                }
            }
        }
        if (string.IsNullOrEmpty(sha256) && !string.IsNullOrEmpty(shaSumsUrl) && !string.IsNullOrEmpty(exeName))
        {
            using HttpResponseMessage sResp = await GetWithSafeRedirectsAsync(shaSumsUrl, "text/plain", null, ct).ConfigureAwait(false);
            if (sResp.IsSuccessStatusCode)
            {
                string sums = await sResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                sha256 = ParseSha256ForAsset(sums, exeName) ?? "";
            }
        }

        bool newer = IsNewerVersion(current, latestVer) && !string.IsNullOrEmpty(exeUrl);
        return new UpdateReleaseInfo
        {
            UpdateAvailable = newer,
            CurrentVersion = current,
            LatestVersion = string.IsNullOrWhiteSpace(latestVer) ? current : latestVer,
            TagName = tagName,
            AssetName = exeName ?? "",
            DownloadUrl = exeUrl ?? "",
            Sha256 = sha256,
            SizeBytes = exeSize,
            ReleaseNotes = notes
        };
    }

    public async Task<string> DownloadAndVerifyAsync(string downloadUrl, string expectedSha256Hex, CancellationToken ct = default)
    {
        HostAllowlistValidator.RequireAllowedHttpsUri(downloadUrl);
        string expected = expectedSha256Hex.Trim().ToLowerInvariant();
        if (expected.Length != 64 || !expected.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            throw new InvalidOperationException("Geçerli SHA-256 doğrulama özeti bulunamadı; indirme reddedildi.");
        }

        string updateDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Owlwatch",
            "updates");
        Directory.CreateDirectory(updateDir);
        string targetPath = Path.Combine(updateDir, "Owlwatch-Windows-x64-update.exe");

        using HttpResponseMessage resp = await GetWithSafeRedirectsAsync(downloadUrl, "application/octet-stream", null, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        await using Stream input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        bool ok = await StreamAndVerifySha256Async(input, targetPath, expected, MaxExeBytes, ct).ConfigureAwait(false);
        if (!ok)
        {
            throw new InvalidOperationException("İndirilen dosyanın SHA-256 özeti uyuşmadı; dosya güvenlik gereği silindi.");
        }

        return targetPath;
    }

    public static async Task<bool> StreamAndVerifySha256Async(
        Stream input,
        string targetPath,
        string expectedSha256Hex,
        long maxBytes = MaxExeBytes,
        CancellationToken ct = default)
    {
        string expected = expectedSha256Hex.Trim().ToLowerInvariant();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[32 * 1024];
        long total = 0;

        try
        {
            await using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                while (true)
                {
                    int read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    total += read;
                    if (total > maxBytes)
                    {
                        output.Close();
                        TryDelete(targetPath);
                        return false;
                    }
                    sha.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }

            string actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            bool match = CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expected),
                Encoding.ASCII.GetBytes(actual));

            if (!match)
            {
                TryDelete(targetPath);
            }
            return match;
        }
        catch
        {
            TryDelete(targetPath);
            throw;
        }
    }

    private async Task<HttpResponseMessage> GetWithSafeRedirectsAsync(
        string initialUrl,
        string accept,
        string? etag,
        CancellationToken ct)
    {
        string current = initialUrl;
        for (int hop = 0; hop <= 5; hop++)
        {
            Uri uri = HostAllowlistValidator.RequireAllowedHttpsUri(current);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("Accept", accept);
            req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            if (!string.IsNullOrWhiteSpace(etag) && hop == 0)
            {
                req.Headers.TryAddWithoutValidation("If-None-Match", etag);
            }

            HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is not null)
            {
                Uri nextUri = resp.Headers.Location.IsAbsoluteUri
                    ? resp.Headers.Location
                    : new Uri(uri, resp.Headers.Location);
                resp.Dispose();
                HostAllowlistValidator.RequireAllowedHttpsUri(nextUri.AbsoluteUri);
                current = nextUri.AbsoluteUri;
                continue;
            }
            return resp;
        }

        throw new InvalidOperationException("Çok fazla yönlendirme (redirect) tespit edildi.");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    public void Dispose() => _http.Dispose();
}
