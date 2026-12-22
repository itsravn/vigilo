using Vigilo.Core.Platform;

namespace Vigilo.Tests.Platform;

public sealed class UpdateCheckTests
{
    [Theory]
    [InlineData("v1.2.3", 1, 2, 3, "v1.2.3")]
    [InlineData("1.2.0", 1, 2, 0, "v1.2.0")]
    [InlineData("https://github.com/itsravn/vigilo/releases/tag/v1.4.2", 1, 4, 2, "v1.4.2")]
    [InlineData("https://github.com/itsravn/vigilo/releases/tag/v2.0", 2, 0, 0, "v2.0.0")]
    public void Parses_valid_release_tags_and_urls(string input, int major, int minor, int build, string expectedTag)
    {
        Assert.True(UpdateCheck.TryParseTag(input, out var version, out var tag));
        Assert.Equal(new Version(major, minor, build), version);
        Assert.Equal(expectedTag, tag);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1.2.3-beta.1")]
    [InlineData("https://github.com/itsravn/vigilo/releases")]
    [InlineData("not-a-version")]
    public void Rejects_invalid_or_prerelease_tags(string? input)
    {
        Assert.False(UpdateCheck.TryParseTag(input, out _, out _));
    }

    [Fact]
    public void BuildIfNewer_returns_info_only_when_latest_is_newer()
    {
        var current = new Version(1, 0, 0, 0);
        Assert.Null(UpdateCheck.BuildIfNewer(current, "https://github.com/itsravn/vigilo/releases/tag/v1.0.0"));
        Assert.Null(UpdateCheck.BuildIfNewer(current, "v0.9.9"));

        var update = UpdateCheck.BuildIfNewer(current, "https://github.com/itsravn/vigilo/releases/tag/v1.1.0");
        Assert.NotNull(update);
        Assert.Equal("v1.1.0", update.Tag);
        Assert.Equal("Vigilo-1.1.0-kurulum.exe", update.InstallerFileName);
        Assert.Equal("https://github.com/itsravn/vigilo/releases/download/v1.1.0/Vigilo-1.1.0-kurulum.exe", update.InstallerUrl.ToString());
        Assert.Equal("https://github.com/itsravn/vigilo/releases/download/v1.1.0/SHA256SUMS.txt", update.ChecksumsUrl.ToString());
    }

    [Theory]
    [InlineData("https://github.com/itsravn/vigilo/releases/download/v1.1.0/Vigilo-1.1.0-kurulum.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/foo", true)]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/foo", true)]
    [InlineData("http://github.com/itsravn/vigilo/releases/download/v1.1.0/Vigilo-1.1.0-kurulum.exe", false)]
    [InlineData("https://evil.example/Vigilo-1.1.0-kurulum.exe", false)]
    public void Only_official_GitHub_https_hosts_are_allowed(string url, bool allowed) =>
        Assert.Equal(allowed, UpdateCheck.IsAllowedDownloadUri(new Uri(url)));

    [Fact]
    public void Parses_sha256sums_lines_for_installer_file()
    {
        string hashA = new('a', 64);
        string hashB = new('B', 64);
        string text = $"""
            # checksums
            {hashA}  Vigilo-1.1.0-tasinabilir.zip
            {hashB} *artifacts/installer/Vigilo-1.1.0-kurulum.exe
            """;

        Assert.Equal(new string('b', 64), UpdateCheck.FindExpectedHash(text, "Vigilo-1.1.0-kurulum.exe"));
        Assert.Equal(hashA, UpdateCheck.FindExpectedHash(text, "Vigilo-1.1.0-tasinabilir.zip"));
        Assert.Null(UpdateCheck.FindExpectedHash(text, "missing.exe"));
        Assert.Null(UpdateCheck.FindExpectedHash("short  Vigilo-1.1.0-kurulum.exe", "Vigilo-1.1.0-kurulum.exe"));
    }

    [Fact]
    public void Auto_check_respects_enabled_fullscreen_and_daily_interval()
    {
        long now = 1_800_000_000;
        Assert.True(UpdateCheck.ShouldAutoCheck(enabled: true, lastCheckUnix: 0, nowUnix: now, fullScreen: false));
        Assert.False(UpdateCheck.ShouldAutoCheck(enabled: false, lastCheckUnix: 0, nowUnix: now, fullScreen: false));
        Assert.False(UpdateCheck.ShouldAutoCheck(enabled: true, lastCheckUnix: 0, nowUnix: now, fullScreen: true));
        Assert.False(UpdateCheck.ShouldAutoCheck(enabled: true, lastCheckUnix: now - 3600, nowUnix: now, fullScreen: false));
        Assert.True(UpdateCheck.ShouldAutoCheck(enabled: true, lastCheckUnix: now - 86_400, nowUnix: now, fullScreen: false));
    }
}
