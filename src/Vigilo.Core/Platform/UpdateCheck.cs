using System.Globalization;

namespace Vigilo.Core.Platform;

/// <summary>Metadata for an available GitHub release update.</summary>
public sealed record UpdateInfo(
    Version Version,
    string Tag,
    string InstallerFileName,
    Uri InstallerUrl,
    Uri ChecksumsUrl,
    Uri ReleaseUrl);

/// <summary>
/// Pure update-check logic: parses release tags, compares semantic versions, validates GitHub download origins,
/// parses SHA256SUMS.txt, and decides when periodic checks should run.
/// </summary>
public static class UpdateCheck
{
    public const string DefaultRepo = "itsravn/vigilo";
    public const string ChecksumsFileName = "SHA256SUMS.txt";
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    public static Uri LatestReleaseUri(string repo = DefaultRepo) =>
        new($"https://github.com/{repo}/releases/latest");

    /// <summary>
    /// Extracts a semantic version (major.minor.build) and tag ("vX.Y.Z") from a GitHub tag or redirect URL
    /// such as "https://github.com/itsravn/vigilo/releases/tag/v1.2.0" or "v1.2.0".
    /// </summary>
    public static bool TryParseTag(string? tagOrUrl, out Version? version, out string? tag)
    {
        version = null;
        tag = null;
        if (string.IsNullOrWhiteSpace(tagOrUrl))
        {
            return false;
        }

        string raw = tagOrUrl.Trim();
        int marker = raw.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            raw = raw[(marker + "/releases/tag/".Length)..];
            int cut = raw.IndexOfAny(['?', '#', '/']);
            if (cut >= 0)
            {
                raw = raw[..cut];
            }
        }

        string trimmed = raw.StartsWith('v') || raw.StartsWith('V') ? raw[1..] : raw;
        // Ignore pre-release tags such as 1.2.0-beta.1
        if (trimmed.Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = trimmed.Split('.');
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
        {
            return false;
        }

        int build = 0;
        if (parts.Length == 3 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out build))
        {
            return false;
        }

        version = new Version(major, minor, build);
        tag = $"v{major}.{minor}.{build}";
        return true;
    }

    /// <summary>Normalizes a 2/3/4-part assembly version to major.minor.build for comparison.</summary>
    public static Version Normalize(Version? version) =>
        version is null ? new Version(0, 0, 0) : new Version(Math.Max(0, version.Major), Math.Max(0, version.Minor), Math.Max(0, version.Build));

    public static bool IsNewer(Version current, Version latest)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(latest);
        return Normalize(latest) > Normalize(current);
    }

    public static UpdateInfo? BuildIfNewer(Version currentVersion, string? latestTagOrUrl, string repo = DefaultRepo)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        if (!TryParseTag(latestTagOrUrl, out var latest, out var tag) || latest is null || tag is null)
        {
            return null;
        }

        if (!IsNewer(currentVersion, latest))
        {
            return null;
        }

        string ver = $"{latest.Major}.{latest.Minor}.{latest.Build}";
        string installer = $"Vigilo-{ver}-kurulum.exe";
        string downloadBase = $"https://github.com/{repo}/releases/download/{tag}/";
        return new UpdateInfo(
            latest,
            tag,
            installer,
            new Uri(downloadBase + installer),
            new Uri(downloadBase + ChecksumsFileName),
            new Uri($"https://github.com/{repo}/releases/tag/{tag}"));
    }

    /// <summary>Only allows HTTPS downloads from GitHub and its official release CDN hosts.</summary>
    public static bool IsAllowedDownloadUri(Uri? uri)
    {
        if (uri is null || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string host = uri.Host;
        return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses standard sha256sum output ("&lt;64 hex&gt;  filename" or "&lt;64 hex&gt; *filename") and returns
    /// the lowercase 64-character SHA-256 hex digest for <paramref name="fileName"/>, or null if not found.
    /// </summary>
    public static string? FindExpectedHash(string? checksumsText, string fileName)
    {
        if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        foreach (string rawLine in checksumsText.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length < 66 || line.StartsWith('#'))
            {
                continue;
            }

            int space = line.IndexOfAny([' ', '\t']);
            if (space != 64)
            {
                continue;
            }

            string hex = line[..64];
            if (!IsHex64(hex))
            {
                continue;
            }

            string name = line[(space + 1)..].Trim().TrimStart('*');
            // Support optional directory prefix such as "artifacts/installer/Vigilo-1.1.0-kurulum.exe".
            int slash = name.LastIndexOfAny(['/', '\\']);
            if (slash >= 0)
            {
                name = name[(slash + 1)..];
            }

            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return hex.ToLowerInvariant();
            }
        }

        return null;
    }

    public static bool ShouldAutoCheck(bool enabled, long lastCheckUnix, long nowUnix, bool fullScreen) =>
        enabled && !fullScreen && (lastCheckUnix <= 0 || nowUnix - lastCheckUnix >= (long)CheckInterval.TotalSeconds);

    private static bool IsHex64(string text)
    {
        if (text.Length != 64)
        {
            return false;
        }

        foreach (char c in text)
        {
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }
}
