using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ArchTeck.AppKit.Updates;
using Xunit;

namespace ArchTeck.AppKit.Tests;

public class UpdateSecurityTests
{
    [Theory(DisplayName = "Only the app's own GitHub release downloads are trusted")]
    [InlineData("https://github.com/archteck/CollectorUI/releases/download/v3.12.0/CollectorUI-linux-x64.zip", true)]
    [InlineData("https://GITHUB.com/ArchTeck/collectorui/releases/download/v3.12.0/a.zip", true)]
    [InlineData("http://github.com/archteck/CollectorUI/releases/download/v3.12.0/a.zip", false)]
    [InlineData("https://github.com/someone/CollectorUI/releases/download/v3.12.0/a.zip", false)]
    [InlineData("https://github.com/archteck/CollectorUI-fork/releases/download/v1/a.zip", false)]
    [InlineData("https://github.com.evil.example/archteck/CollectorUI/releases/download/v1/a.zip", false)]
    [InlineData("https://user@github.com/archteck/CollectorUI/releases/download/v1/a.zip", false)]
    [InlineData("https://github.com:8443/archteck/CollectorUI/releases/download/v1/a.zip", false)]
    [InlineData("https://example.com/a.zip", false)]
    [InlineData("file:///tmp/a.zip", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsTrustedAssetUrl_AllowsOnlyOwnReleases(string? url, bool expected)
        => Assert.Equal(expected, UpdateSecurity.IsTrustedAssetUrl(url, "archteck", "CollectorUI"));

    [Theory(DisplayName = "GitHub digests parse to lowercase SHA-256 hex")]
    [InlineData("sha256:7EB4684B9C55EEF1C9BB8D61BB81D100A942E9EA74A741139377279E34D8DA50",
        "7eb4684b9c55eef1c9bb8d61bb81d100a942e9ea74a741139377279e34d8da50")]
    [InlineData("sha1:abc", null)]
    [InlineData("sha256:not-hex", null)]
    [InlineData("sha256:abcd", null)]
    [InlineData(null, null)]
    public void ParseSha256Digest_ReadsOnlySha256(string? digest, string? expected)
        => Assert.Equal(expected, UpdateSecurity.ParseSha256Digest(digest));

    [Theory(DisplayName = "Version labels can't leave the app folder")]
    [InlineData("v3.12.0", "v3.12.0")]
    [InlineData("../../etc", "etc")]
    [InlineData("..", null)]
    [InlineData("a/b\\c", "abc")]
    [InlineData("  ", null)]
    public void SafeFolderName_StripsPathCharacters(string label, string? expected)
        => Assert.Equal(expected, UpdateSecurity.SafeFolderName(label));

    [Fact(DisplayName = "Assets hosted anywhere else are ignored when reading a release")]
    public void ParseRelease_IgnoresForeignAssets()
    {
        using var json = JsonDocument.Parse(
            """
            { "tag_name": "v9.0.0", "assets": [
              { "name": "App-linux-x64.zip", "browser_download_url": "https://evil.example/App-linux-x64.zip", "digest": "sha256:7eb4684b9c55eef1c9bb8d61bb81d100a942e9ea74a741139377279e34d8da50" }
            ] }
            """);

        Assert.Null(GitHubReleaseUpdater.ParseRelease(json.RootElement, OSPlatform.Linux, ReleaseParsingTests.Options));
    }
}

public sealed class SecureDownloadTests : IDisposable
{
    private const string Url = "https://github.com/archteck/CollectorUI/releases/download/v3.12.0/CollectorUI-linux-x64.zip";
    private static readonly byte[] s_payload = "the real package"u8.ToArray();
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("appkit-dl-");

    public void Dispose() => _root.Delete(recursive: true);

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static GitHubReleaseUpdater Updater(byte[] body) =>
        new(ReleaseParsingTests.Options, new HttpClient(new StubHandler(body)));

    [Fact(DisplayName = "A download that matches the published SHA-256 is kept")]
    public async Task Download_MatchingDigest_Succeeds()
    {
        var file = await Updater(s_payload).DownloadAssetToAsync(_root.FullName, Url, Sha(s_payload), null,
            TestContext.Current.CancellationToken);

        Assert.Equal(s_payload, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(file + ".part"));
    }

    [Fact(DisplayName = "A tampered download is rejected and deleted")]
    public async Task Download_WrongDigest_Throws()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Updater("tampered"u8.ToArray()).DownloadAssetToAsync(_root.FullName, Url, Sha(s_payload), null,
                TestContext.Current.CancellationToken));

        Assert.Contains("doesn't match", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_root.GetFiles());
    }

    [Fact(DisplayName = "Without a published checksum nothing is downloaded")]
    public async Task Download_NoDigest_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Updater(s_payload).DownloadAssetToAsync(_root.FullName, Url, null, null,
                TestContext.Current.CancellationToken));
        Assert.Empty(_root.GetFiles());
    }

    [Fact(DisplayName = "URLs outside the app's releases are refused")]
    public async Task Download_ForeignUrl_Throws()
        => await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Updater(s_payload).DownloadAssetToAsync(_root.FullName, "https://evil.example/x.zip", Sha(s_payload),
                null, TestContext.Current.CancellationToken));

    [Fact(DisplayName = "A zip entry pointing outside the folder is refused and nothing is left behind")]
    public void Extract_ZipSlip_Throws()
    {
        var zip = Path.Combine(_root.FullName, "evil.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("../../outside.txt").Open());
            writer.Write("x");
        }

        var parent = Directory.CreateDirectory(Path.Combine(_root.FullName, "app")).FullName;
        Assert.ThrowsAny<IOException>(() => GitHubReleaseUpdater.ExtractToNewFolder(zip, parent, "v1.0.0"));
        Assert.False(Directory.Exists(Path.Combine(parent, "v1.0.0")));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "outside.txt")));
    }

    [Fact(DisplayName = "Extraction stays inside the app folder and starts from an empty folder")]
    public void Extract_UsesSafeFolder()
    {
        var zip = Path.Combine(_root.FullName, "ok.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("App.dll").Open());
            writer.Write("new");
        }

        var parent = Directory.CreateDirectory(Path.Combine(_root.FullName, "app")).FullName;
        var stale = Directory.CreateDirectory(Path.Combine(parent, "etc"));
        File.WriteAllText(Path.Combine(stale.FullName, "stale.txt"), "old");

        var target = GitHubReleaseUpdater.ExtractToNewFolder(zip, parent, "../../etc");

        Assert.Equal(Path.Combine(parent, "etc"), target);
        Assert.True(File.Exists(Path.Combine(target, "App.dll")));
        Assert.False(File.Exists(Path.Combine(target, "stale.txt")));
        Assert.False(File.Exists(zip));
    }

    private sealed class StubHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body),
                RequestMessage = request
            });
    }
}
