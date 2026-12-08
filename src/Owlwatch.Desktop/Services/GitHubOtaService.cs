using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Owlwatch.Desktop.Models;
using Owlwatch.Desktop.Security;

namespace Owlwatch.Desktop.Services;

public sealed record ReleaseAssetCandidate(string Name, string DownloadUrl, long SizeBytes);

/// <summary>
/// Doğrudan GitHub Releases API (`v1ENIAC/owlwatch-windows`) üzerinden SemVer kontrolü ve
/// akış SHA-256 doğrulamalı OTA güncelleyici.
/// </summary>
public sealed class GitHubOtaService : IDisposable
{
    public const string DefaultReleasesLatestUrl = "https://api.github.com/repos/v1ENIAC/owlwatch-windows/releases/latest";
    public const string PreferredInstallerAssetName = "Owlwatch-Setup-x64.exe";
    public const string PortableAssetName = "Owlwatch-Windows-x64.exe";
    public const long MaxExeBytes = 250L * 1024L * 1024L;
    private static readonly TimeSpan MetadataRequestTimeout = TimeSpan.FromSeconds(20);
    private static readonly Regex VersionTokenRegex = new(@"v?(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _releasesUrl;
    private string? _lastEtag;
    private UpdateReleaseInfo? _lastReleaseInfo;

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
            Timeout = TimeSpan.FromMinutes(10)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Owlwatch-Windows-Desktop/1.7");
    }

    public static string GetCurrentVersionString()
    {
        Version? v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? "1.7.5" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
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

    public static ReleaseAssetCandidate? SelectPreferredExeAsset(IEnumerable<ReleaseAssetCandidate> candidates)
    {
        ReleaseAssetCandidate? setup = null;
        ReleaseAssetCandidate? portable = null;
        ReleaseAssetCandidate? fallbackExe = null;

        foreach (ReleaseAssetCandidate item in candidates)
        {
            if (string.IsNullOrWhiteSpace(item.Name) ||
                !item.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (item.Name.Equals(PreferredInstallerAssetName, StringComparison.OrdinalIgnoreCase))
            {
                setup = item;
            }
            else if (item.Name.Equals(PortableAssetName, StringComparison.OrdinalIgnoreCase))
            {
                portable = item;
            }
            else
            {
                fallbackExe ??= item;
            }
        }

        return setup ?? portable ?? fallbackExe;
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
                if (file.Equals(assetName, StringComparison.OrdinalIgnoreCase) && IsValidSha256Hex(hash))
                {
                    return hash;
                }
            }
        }
        return null;
    }

    public static string? ParseManifestSha256ForAsset(string manifestJson, string assetName)
    {
        if (string.IsNullOrWhiteSpace(manifestJson) || string.IsNullOrWhiteSpace(assetName))
        {
            return null;
        }

        try
        {
            using JsonDocument mDoc = JsonDocument.Parse(manifestJson);
            JsonElement root = mDoc.RootElement;

            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in assetsEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    string fName = prop.Value.TryGetProperty("fileName", out JsonElement fnEl)
                        ? (fnEl.GetString() ?? "").Trim()
                        : "";
                    string h = prop.Value.TryGetProperty("sha256", out JsonElement hEl)
                        ? (hEl.GetString() ?? "").Trim().ToLowerInvariant()
                        : "";
                    if (fName.Equals(assetName, StringComparison.OrdinalIgnoreCase) && IsValidSha256Hex(h))
                    {
                        return h;
                    }
                }
            }

            if (assetName.Equals(PreferredInstallerAssetName, StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("installerSha256", out JsonElement instHashEl))
            {
                string instHash = (instHashEl.GetString() ?? "").Trim().ToLowerInvariant();
                if (IsValidSha256Hex(instHash))
                {
                    return instHash;
                }
            }

            string manifestFile = root.TryGetProperty("fileName", out JsonElement fEl)
                ? (fEl.GetString() ?? "").Trim()
                : "";
            if (manifestFile.Equals(assetName, StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("sha256", out JsonElement sEl))
            {
                string topHash = (sEl.GetString() ?? "").Trim().ToLowerInvariant();
                if (IsValidSha256Hex(topHash))
                {
                    return topHash;
                }
            }
        }
        catch
        {
            // Ignore malformed manifest JSON.
        }

        return null;
    }

    public async Task<UpdateReleaseInfo> CheckForUpdateAsync(CancellationToken ct = default)
    {
        string current = GetCurrentVersionString();
        using var releaseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        releaseCts.CancelAfter(MetadataRequestTimeout);

        using HttpResponseMessage resp = await GetWithSafeRedirectsAsync(
            _releasesUrl,
            "application/vnd.github+json",
            _lastEtag,
            releaseCts.Token).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.NotModified)
        {
            if (_lastReleaseInfo is not null)
            {
                bool cachedNewer = IsNewerVersion(current, _lastReleaseInfo.LatestVersion) &&
                                   !string.IsNullOrEmpty(_lastReleaseInfo.DownloadUrl);
                return new UpdateReleaseInfo
                {
                    UpdateAvailable = cachedNewer,
                    CurrentVersion = current,
                    LatestVersion = _lastReleaseInfo.LatestVersion,
                    TagName = _lastReleaseInfo.TagName,
                    AssetName = _lastReleaseInfo.AssetName,
                    DownloadUrl = _lastReleaseInfo.DownloadUrl,
                    Sha256 = _lastReleaseInfo.Sha256,
                    SizeBytes = _lastReleaseInfo.SizeBytes,
                    ReleaseNotes = _lastReleaseInfo.ReleaseNotes
                };
            }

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

        string json = await resp.Content.ReadAsStringAsync(releaseCts.Token).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(json);
        string tagName = doc.RootElement.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() ?? "" : "";
        string notes = doc.RootElement.TryGetProperty("body", out JsonElement bodyEl) ? bodyEl.GetString() ?? "" : "";
        string latestVer = tagName.TrimStart('v', 'V');

        var exeCandidates = new List<ReleaseAssetCandidate>();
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
                    long szVal = asset.TryGetProperty("size", out JsonElement sz) && sz.TryGetInt64(out long l) ? l : 0;
                    exeCandidates.Add(new ReleaseAssetCandidate(name, dlUrl, szVal));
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

        ReleaseAssetCandidate? selectedExe = SelectPreferredExeAsset(exeCandidates);
        string? exeName = selectedExe?.Name;
        string? exeUrl = selectedExe?.DownloadUrl;
        long exeSize = selectedExe?.SizeBytes ?? 0;

        string sha256 = "";
        if (!string.IsNullOrEmpty(shaSumsUrl) && !string.IsNullOrEmpty(exeName))
        {
            using var sumsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sumsCts.CancelAfter(MetadataRequestTimeout);
            using HttpResponseMessage sResp = await GetWithSafeRedirectsAsync(shaSumsUrl, "text/plain", null, sumsCts.Token).ConfigureAwait(false);
            if (sResp.IsSuccessStatusCode)
            {
                string sums = await sResp.Content.ReadAsStringAsync(sumsCts.Token).ConfigureAwait(false);
                sha256 = ParseSha256ForAsset(sums, exeName) ?? "";
            }
        }

        if (string.IsNullOrEmpty(sha256) && !string.IsNullOrEmpty(manifestUrl) && !string.IsNullOrEmpty(exeName))
        {
            using var manCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            manCts.CancelAfter(MetadataRequestTimeout);
            using HttpResponseMessage mResp = await GetWithSafeRedirectsAsync(manifestUrl, "application/json", null, manCts.Token).ConfigureAwait(false);
            if (mResp.IsSuccessStatusCode)
            {
                string mJson = await mResp.Content.ReadAsStringAsync(manCts.Token).ConfigureAwait(false);
                sha256 = ParseManifestSha256ForAsset(mJson, exeName) ?? "";
            }
        }

        bool newer = IsNewerVersion(current, latestVer) && !string.IsNullOrEmpty(exeUrl);
        var info = new UpdateReleaseInfo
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

        _lastReleaseInfo = info;
        return info;
    }

    public async Task<string> DownloadAndVerifyAsync(
        string downloadUrl,
        string expectedSha256Hex,
        string? assetName = null,
        CancellationToken ct = default)
    {
        HostAllowlistValidator.RequireAllowedHttpsUri(downloadUrl);
        string expected = expectedSha256Hex.Trim().ToLowerInvariant();
        if (!IsValidSha256Hex(expected))
        {
            throw new InvalidOperationException("Geçerli SHA-256 doğrulama özeti bulunamadı; indirme reddedildi.");
        }

        string updateDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Owlwatch",
            "updates");
        Directory.CreateDirectory(updateDir);

        CleanupOldUpdateFiles(updateDir);

        string safeBaseName = Path.GetFileNameWithoutExtension(ResolveSafeUpdateFileName(assetName, downloadUrl));
        string safeVersion = ResolveSafeVersionToken(_lastReleaseInfo?.LatestVersion, downloadUrl);
        long unixTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string finalFileName = $"{safeBaseName}-v{safeVersion}-{unixTs}.exe";
        string partPath = Path.Combine(updateDir, finalFileName + ".part");
        string finalPath = Path.Combine(updateDir, finalFileName);

        using HttpResponseMessage resp = await GetWithSafeRedirectsAsync(downloadUrl, "application/octet-stream", null, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        try
        {
            await using Stream input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            bool ok = await StreamAndVerifySha256Async(input, partPath, expected, MaxExeBytes, ct).ConfigureAwait(false);
            if (!ok)
            {
                throw new InvalidOperationException("İndirilen dosyanın SHA-256 özeti uyuşmadı; dosya güvenlik gereği silindi.");
            }

            File.Move(partPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    private static void CleanupOldUpdateFiles(string updateDir)
    {
        try
        {
            foreach (string pattern in new[] { "*.exe", "*.part" })
            {
                foreach (string file in Directory.GetFiles(updateDir, pattern))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // Ignore files locked by a previous installer process.
                    }
                }
            }
        }
        catch
        {
            // Ignore directory enumeration race.
        }
    }

    private static string ResolveSafeVersionToken(string? cachedVersion, string downloadUrl)
    {
        string raw = (cachedVersion ?? "").Trim().TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(raw))
        {
            Match m = VersionTokenRegex.Match(downloadUrl ?? "");
            if (m.Success)
            {
                raw = m.Groups[1].Value;
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return "latest";
        }

        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '_' or '-')
            {
                sb.Append(c);
            }
        }
        return sb.Length > 0 ? sb.ToString() : "latest";
    }

    public static string ResolveSafeUpdateFileName(string? assetName, string downloadUrl)
    {
        string candidate = Path.GetFileName((assetName ?? "").Trim());
        if (!string.IsNullOrWhiteSpace(candidate) &&
            candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            !candidate.Contains("..", StringComparison.Ordinal) &&
            candidate.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
        {
            return candidate;
        }

        return downloadUrl.Contains(PreferredInstallerAssetName, StringComparison.OrdinalIgnoreCase)
            ? PreferredInstallerAssetName
            : "Owlwatch-Windows-x64-update.exe";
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
            if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            }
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

    private static bool IsValidSha256Hex(string hex)
    {
        return hex.Length == 64 && hex.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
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
