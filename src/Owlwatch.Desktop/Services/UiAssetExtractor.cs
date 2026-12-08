using System.IO;
using System.Reflection;

namespace Owlwatch.Desktop.Services;

/// <summary>
/// Tek dosya (PublishSingleFile) çalışma modunda gömülü `wwwroot` varlıklarını
/// `%LOCALAPPDATA%\Owlwatch\ui\v{version}\` klasörüne güvenli biçimde çıkarır.
/// </summary>
public static class UiAssetExtractor
{
    public static string EnsureUiRootPath()
    {
        string localWwwRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (File.Exists(Path.Combine(localWwwRoot, "index.html")))
        {
            return localWwwRoot;
        }

        Assembly assembly = Assembly.GetExecutingAssembly();
        string version = assembly.GetName().Version?.ToString(3) ?? "1.7.6";
        string targetRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Owlwatch",
            "ui",
            $"v{version}");

        Directory.CreateDirectory(targetRoot);
        string canonicalRoot = Path.GetFullPath(targetRoot);
        if (!canonicalRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            canonicalRoot += Path.DirectorySeparatorChar;
        }

        string[] resourceNames = assembly.GetManifestResourceNames();
        foreach (string resName in resourceNames)
        {
            string normalized = resName.Replace('\\', '/');
            if (!normalized.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relative = normalized["wwwroot/".Length..].TrimStart('/');
            if (string.IsNullOrWhiteSpace(relative) || relative.Contains("..", StringComparison.Ordinal))
            {
                continue;
            }

            string destPath = Path.GetFullPath(Path.Combine(targetRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(canonicalRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            using Stream? stream = assembly.GetManifestResourceStream(resName);
            if (stream is null)
            {
                continue;
            }

            using var fileStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            stream.CopyTo(fileStream);
        }

        return targetRoot;
    }
}
