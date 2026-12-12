using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace ArchTeck.AppKit.Updates;

/// <summary>
/// Checks the app's GitHub releases, downloads and extracts the package for this platform and
/// hands over to the updater executable. Anonymous GitHub API calls only: no token, no account.
/// </summary>
/// <remarks>
/// Safety: only assets under https://github.com/{owner}/{repo}/releases/download/ are accepted, every download
/// must match the SHA-256 that GitHub publishes for the asset, the version label can't leave the app folder,
/// and extraction refuses zip entries that point outside the target folder.
/// </remarks>
public sealed class GitHubReleaseUpdater
{
    private const string GitHubJson = "application/vnd.github+json";
    private readonly HttpClient _http;
    private readonly UpdateOptions _options;

    // Digests of the assets returned by the latest release query, so DownloadAssetAsync(url) can verify them.
    private readonly ConcurrentDictionary<string, string> _knownDigests = new(StringComparer.Ordinal);

    public GitHubReleaseUpdater(UpdateOptions options, HttpClient? http = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            var product = AppVersion.Parse(AppVersion.CurrentString())?.ToString() ?? "0.0.0";
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(SafeToken(options.AppName), product));
        }

        if (!_http.DefaultRequestHeaders.Accept.Any(a => a.MediaType == GitHubJson))
        {
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue(GitHubJson));
        }
    }

    public UpdateOptions Options => _options;

    /// <summary>
    /// The latest release and its asset for this platform, or null when it has no usable .zip asset.
    /// Throws <see cref="HttpRequestException"/> or <see cref="JsonException"/> when GitHub can't be read.
    /// </summary>
    public async Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default)
    {
        var url = new Uri($"https://api.github.com/repos/{_options.RepoOwner}/{_options.RepoName}/releases/latest");
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var release = ParseRelease(document.RootElement, ReleaseAssetSelector.CurrentPlatform(), _options);
            if (release?.AssetSha256 is { } sha)
            {
                _knownDigests[release.AssetDownloadUrl] = sha;
            }

            return release;
        }
    }

    /// <summary>True when <paramref name="latest"/> is newer than the running app.</summary>
    public static bool IsUpdateAvailable(Version latest) => AppVersion.IsNewer(latest, AppVersion.Current());

    /// <summary>Folder for downloaded packages: LocalApplicationData/AppName/updates.</summary>
    public string GetUpdatesRoot()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            _options.AppName, "updates");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Downloads and verifies the release's asset.</summary>
    public Task<string> DownloadAssetAsync(ReleaseInfo release, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        return DownloadAssetAsync(release.AssetDownloadUrl, release.AssetSha256, progress, ct);
    }

    /// <summary>
    /// Downloads an asset returned by <see cref="GetLatestReleaseAsync"/> and checks it against the SHA-256
    /// GitHub published for it.
    /// </summary>
    public Task<string> DownloadAssetAsync(string url, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        _knownDigests.TryGetValue(url, out var sha);
        return DownloadAssetAsync(url, sha, progress, ct);
    }

    /// <summary>
    /// Downloads <paramref name="url"/> into <see cref="GetUpdatesRoot"/>, reporting progress from 0 to 1, and
    /// keeps it only if its SHA-256 equals <paramref name="expectedSha256"/>. Throws
    /// <see cref="InvalidOperationException"/> for an untrusted URL, a missing checksum or a mismatch.
    /// </summary>
    public Task<string> DownloadAssetAsync(string url, string? expectedSha256, IProgress<double>? progress,
        CancellationToken ct) => DownloadAssetToAsync(GetUpdatesRoot(), url, expectedSha256, progress, ct);

    internal async Task<string> DownloadAssetToAsync(string folder, string url, string? expectedSha256,
        IProgress<double>? progress, CancellationToken ct)
    {
        if (!UpdateSecurity.IsTrustedAssetUrl(url, _options.RepoOwner, _options.RepoName))
        {
            throw new InvalidOperationException(
                $"Refusing to download from {url}: not a release of {_options.RepoOwner}/{_options.RepoName}.");
        }

        var expected = UpdateSecurity.ParseSha256Digest("sha256:" + expectedSha256);
        if (expected is null)
        {
            throw new InvalidOperationException(
                "The release doesn't publish a SHA-256 checksum for this file, so it can't be verified.");
        }

        var uri = new Uri(url);
        var fileName = Path.GetFileName(uri.AbsolutePath);
        if (UpdateSecurity.SafeFolderName(fileName) != fileName)
        {
            throw new InvalidOperationException($"Unexpected asset file name: {fileName}");
        }

        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, fileName);
        var partial = file + ".part";

        try
        {
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException("The download was redirected away from HTTPS.");
            }

            var total = response.Content.Headers.ContentLength ?? -1L;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (input.ConfigureAwait(false))
            {
                var output = File.Create(partial);
                await using (output.ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long read = 0;
                    int n;
                    while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                        hash.AppendData(buffer, 0, n);
                        read += n;
                        if (total > 0)
                        {
                            progress?.Report((double)read / total);
                        }
                    }
                }
            }

            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLower(CultureInfo.InvariantCulture);
            if (!CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(actual), System.Text.Encoding.ASCII.GetBytes(expected)))
            {
                throw new InvalidOperationException(
                    $"The downloaded file's SHA-256 ({actual}) doesn't match the release ({expected}). It was deleted.");
            }

            File.Move(partial, file, overwrite: true);
            return file;
        }
        finally
        {
            if (File.Exists(partial))
            {
                File.Delete(partial);
            }
        }
    }

    /// <summary>
    /// Extracts the package into a new folder inside the app folder (named after the version, or a timestamp)
    /// and deletes the .zip.
    /// </summary>
    public static string ExtractToNewFolder(string zipPath, string? versionLabel = null)
    {
        var parent = Path.GetDirectoryName(AppContext.BaseDirectory) ?? AppContext.BaseDirectory;
        return ExtractToNewFolder(zipPath, parent, versionLabel);
    }

    internal static string ExtractToNewFolder(string zipPath, string parent, string? versionLabel)
    {
        var name = UpdateSecurity.SafeFolderName(versionLabel)
                   ?? DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var parentFull = Path.GetFullPath(parent);
        var target = Path.GetFullPath(Path.Combine(parentFull, name));
        if (!string.Equals(Path.GetDirectoryName(target), parentFull.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar), StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Refusing to extract outside {parentFull}.");
        }

        // Start empty: a leftover folder must not mix old files into the update.
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        Directory.CreateDirectory(target);
        try
        {
            // ZipFile throws for entries that resolve outside the target folder ("zip slip").
            ZipFile.ExtractToDirectory(zipPath, target, overwriteFiles: false);
        }
        catch
        {
            Directory.Delete(target, recursive: true);
            throw;
        }

        File.Delete(zipPath);
        return target;
    }

    /// <summary>
    /// Moves the updater from the extracted package into the app folder and starts it. The caller then
    /// shuts the app down so the updater can replace its files and relaunch it.
    /// </summary>
    public UpdaterLaunchResult StartUpdater(string extractedDir)
    {
        var updaterFile = ExecutableFileName(_options.UpdaterName);
        var updaterSource = Path.Combine(extractedDir, updaterFile);
        if (!File.Exists(updaterSource))
        {
            return new UpdaterLaunchResult(false, "Updater executable was not found in the extracted package.");
        }

        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var currentExe = Environment.ProcessPath
                         ?? Path.Combine(appDir, ExecutableFileName(_options.MainExecutableName));
        var updaterTarget = Path.Combine(appDir, updaterFile);
        File.Move(updaterSource, updaterTarget, overwrite: true);

        // Arguments go one by one (no shell, no quoting), so paths with spaces or quotes stay intact.
        var start = new ProcessStartInfo
        {
            FileName = updaterTarget, WorkingDirectory = appDir, UseShellExecute = false, CreateNoWindow = true
        };
        start.ArgumentList.Add(extractedDir);
        start.ArgumentList.Add(appDir);
        start.ArgumentList.Add(currentExe);
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(start);
        return new UpdaterLaunchResult(true, "Updater launched.");
    }

    internal static ReleaseInfo? ParseRelease(JsonElement root, OSPlatform platform, UpdateOptions options)
    {
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() ?? string.Empty : string.Empty;
        var name = root.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
        var assets = new List<ReleaseAsset>();
        if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in list.EnumerateArray())
            {
                var assetName = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                var download = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                var digest = asset.TryGetProperty("digest", out var g) && g.ValueKind == JsonValueKind.String
                    ? UpdateSecurity.ParseSha256Digest(g.GetString())
                    : null;
                if (!string.IsNullOrEmpty(assetName)
                    && UpdateSecurity.IsTrustedAssetUrl(download, options.RepoOwner, options.RepoName))
                {
                    assets.Add(new ReleaseAsset(assetName, download!, digest));
                }
            }
        }

        var chosen = ReleaseAssetSelector.Select(assets, platform);
        if (chosen is null)
        {
            return null;
        }

        var version = AppVersion.Parse(tag) ?? new Version(0, 0, 0, 0);
        return new ReleaseInfo(tag, string.IsNullOrEmpty(name) ? tag : name, version, chosen.Name, chosen.DownloadUrl)
        {
            AssetSha256 = chosen.Sha256
        };
    }

    private static string ExecutableFileName(string baseName) =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? baseName + ".exe" : baseName;

    private static string SafeToken(string value)
    {
        var token = new string(value.Where(char.IsAsciiLetterOrDigit).ToArray());
        return token.Length == 0 ? "App" : token;
    }
}

/// <summary>Whether the updater was started, and why not.</summary>
public sealed record UpdaterLaunchResult(bool Started, string Message);
