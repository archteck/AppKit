using System.Runtime.InteropServices;
using System.Text.Json;
using ArchTeck.AppKit.Updates;
using Xunit;

namespace ArchTeck.AppKit.Tests;

public class AppVersionTests
{
    [Theory(DisplayName = "Release tags and informational versions parse")]
    [InlineData("v3.12.0", "3.12.0")]
    [InlineData("V1.2", "1.2")]
    [InlineData("3.11.0-beta.2", "3.11.0")]
    [InlineData("3.11.0+abc123", "3.11.0")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    public void Parse_ReadsVersions(string text, string expected)
        => Assert.Equal(Version.Parse(expected), AppVersion.Parse(text));

    [Theory(DisplayName = "Text that is not a version gives null")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void Parse_RejectsOtherText(string? text) => Assert.Null(AppVersion.Parse(text));

    [Theory(DisplayName = "Missing version parts count as zero")]
    [InlineData("3.12.0", "3.11.0.0", true)]
    [InlineData("3.11.0", "3.11.0.0", false)]
    [InlineData("3.11", "3.11.0", false)]
    [InlineData("3.11.0.1", "3.11.0", true)]
    [InlineData("2.0.0", "3.11.0", false)]
    public void IsNewer_ComparesNormalised(string latest, string current, bool expected)
        => Assert.Equal(expected, AppVersion.IsNewer(Version.Parse(latest), Version.Parse(current)));
}

public class ReleaseAssetSelectorTests
{
    private static readonly ReleaseAsset[] s_assets =
    [
        new("App-src.tar.gz", "u0"),
        new("App-darwin-arm64.zip", "u1"),
        new("App-win-x64.zip", "u2"),
        new("App-linux-x64.zip", "u3"),
    ];

    public static TheoryData<string, string> Platforms => new()
    {
        { "WINDOWS", "App-win-x64.zip" },
        { "OSX", "App-darwin-arm64.zip" },
        { "LINUX", "App-linux-x64.zip" },
    };

    [Theory(DisplayName = "Each platform gets its own zip")]
    [MemberData(nameof(Platforms))]
    public void Select_PicksPlatformZip(string platform, string expected)
        => Assert.Equal(expected, ReleaseAssetSelector.Select(s_assets, OSPlatform.Create(platform))?.Name);

    [Fact(DisplayName = "Without a platform zip the first zip is used")]
    public void Select_FallsBackToFirstZip()
    {
        ReleaseAsset[] assets = [new("notes.txt", "a"), new("App.zip", "b"), new("Other.zip", "c")];
        Assert.Equal("App.zip", ReleaseAssetSelector.Select(assets, OSPlatform.Linux)?.Name);
    }

    [Fact(DisplayName = "No zip means no asset")]
    public void Select_NoZip_ReturnsNull()
        => Assert.Null(ReleaseAssetSelector.Select([new ReleaseAsset("App.tar.gz", "a")], OSPlatform.Linux));
}

public class ReleaseParsingTests
{
    internal static readonly UpdateOptions Options = new("archteck", "CollectorUI", "App", "AppUpdater", "App");

    [Fact(DisplayName = "GitHub release JSON becomes a ReleaseInfo")]
    public void ParseRelease_ReadsTagNameAndAsset()
    {
        using var json = JsonDocument.Parse(
            """
            {
              "tag_name": "v3.12.0",
              "name": "CollectorUI 3.12.0",
              "assets": [
                { "name": "CollectorUI-win-x64.zip", "browser_download_url": "https://github.com/archteck/CollectorUI/releases/download/v3.12.0/CollectorUI-win-x64.zip" },
                { "name": "CollectorUI-linux-x64.zip", "browser_download_url": "https://github.com/archteck/CollectorUI/releases/download/v3.12.0/CollectorUI-linux-x64.zip", "digest": "sha256:7EB4684B9C55EEF1C9BB8D61BB81D100A942E9EA74A741139377279E34D8DA50" }
              ]
            }
            """);

        var release = GitHubReleaseUpdater.ParseRelease(json.RootElement, OSPlatform.Linux, Options);

        Assert.NotNull(release);
        Assert.Equal(new Version(3, 12, 0), release.Version);
        Assert.Equal("CollectorUI 3.12.0", release.Name);
        Assert.Equal("CollectorUI-linux-x64.zip", release.AssetName);
        Assert.Equal("https://github.com/archteck/CollectorUI/releases/download/v3.12.0/CollectorUI-linux-x64.zip", release.AssetDownloadUrl);
        Assert.Equal("7eb4684b9c55eef1c9bb8d61bb81d100a942e9ea74a741139377279e34d8da50", release.AssetSha256);
    }

    [Fact(DisplayName = "A release without a name uses its tag; without assets there is nothing to install")]
    public void ParseRelease_HandlesMissingFields()
    {
        using var named = JsonDocument.Parse(
            """{ "tag_name": "v1.0.0", "name": null, "assets": [ { "name": "a.zip", "browser_download_url": "https://github.com/archteck/CollectorUI/releases/download/v1.0.0/a.zip" } ] }""");
        Assert.Equal("v1.0.0", GitHubReleaseUpdater.ParseRelease(named.RootElement, OSPlatform.Linux, Options)?.Name);

        using var empty = JsonDocument.Parse("""{ "tag_name": "v1.0.0", "assets": [] }""");
        Assert.Null(GitHubReleaseUpdater.ParseRelease(empty.RootElement, OSPlatform.Linux, Options));
    }

    [Fact(DisplayName = "Starting the updater fails cleanly when the package has none")]
    public void StartUpdater_MissingUpdater_ReportsIt()
    {
        var dir = Directory.CreateTempSubdirectory("appkit-pkg-");
        try
        {
            var updater = new GitHubReleaseUpdater(new UpdateOptions("o", "r", "App", "AppUpdater", "App"),
                new HttpClient());
            var result = updater.StartUpdater(dir.FullName);
            Assert.False(result.Started);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
