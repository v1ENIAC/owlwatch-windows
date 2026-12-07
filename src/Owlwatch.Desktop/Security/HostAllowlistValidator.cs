namespace Owlwatch.Desktop.Security;

public static class HostAllowlistValidator
{
    public static readonly IReadOnlySet<string> AllowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "projecttienediagadv.net.tr",
        "oracle-staging.projecttienediagadv.net.tr",
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    };

    public static Uri RequireAllowedHttpsUri(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            throw new ArgumentException("URL boş olamaz.", nameof(rawUrl));
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidOperationException($"Geçersiz URL biçimi: {rawUrl}");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Yalnızca HTTPS izinli; güvensiz şema reddedildi: {uri.Scheme}");
        }

        if (string.IsNullOrWhiteSpace(uri.Host) || !AllowedHosts.Contains(uri.Host))
        {
            throw new InvalidOperationException($"İzinli olmayan sunucu reddedildi: {uri.Host}");
        }

        return uri;
    }

    public static bool IsAllowedHttpsUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        try
        {
            RequireAllowedHttpsUri(rawUrl);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
