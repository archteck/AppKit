using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ArchTeck.AppKit.Updates;

/// <summary>
/// Checks the app's GitHub releases, downloads and extracts the package for this platform and
/// hands over to the updater executable. Anonymous GitHub API calls only: no token, no account.
/// </summary>
public sealed class GitHubReleaseUpdater
{
    private const string GitHubJson = "application/vnd.github+json";
    private readonly HttpClient _http;
    private readonly UpdateOptions _options;

    public GitHubReleaseUpdater(UpdateOptions options, HttpClient? http = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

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
    /// The latest release and its asset for this platform, or null when it has no .zip asset.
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
            return ParseRelease(document.RootElement, ReleaseAssetSelector.CurrentPlatform());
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

    /// <summary>Downloads the asset into <see cref="GetUpdatesRoot"/>, reporting progress from 0 to 1.</summary>
    public async Task<string> DownloadAssetAsync(string url, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var uri = new Uri(url);
        var file = Path.Combine(GetUpdatesRoot(), Path.GetFileName(uri.AbsolutePath));
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? -1L;

        var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (input.ConfigureAwait(false))
        {
            var output = File.Create(file);
            await using (output.ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    read += n;
                    if (total > 0)
                    {
                        progress?.Report((double)read / total);
                    }
                }
            }
        }

        return file;
    }

    /// <summary>
    /// Extracts the package next to the app folder (in a folder named after the version, or a timestamp)
    /// and deletes the .zip.
    /// </summary>
    public static string ExtractToNewFolder(string zipPath, string? versionLabel = null)
    {
        var parent = Path.GetDirectoryName(AppContext.BaseDirectory) ?? AppContext.BaseDirectory;
        var target = Path.Combine(parent,
            versionLabel ?? DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(target);
        ZipFile.ExtractToDirectory(zipPath, target, overwriteFiles: true);
        File.Delete(zipPath);
        return target;
    }

    /// <summary>
    /// Moves the updater from the extracted package into the app folder and starts it. The caller then
    /// shuts the app down so the updater can replace its files and relaunch it.
    /// </summary>
    public UpdaterLaunchResult StartUpdater(string extractedDir)
    {
        var updaterFile = UpdaterFileName(_options.UpdaterName);
        var updaterSource = Path.Combine(extractedDir, updaterFile);
        if (!File.Exists(updaterSource))
        {
            return new UpdaterLaunchResult(false, "Updater executable was not found in the extracted package.");
        }

        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var currentExe = Environment.ProcessPath
                         ?? Path.Combine(appDir, UpdaterFileName(_options.MainExecutableName));
        var updaterTarget = Path.Combine(appDir, updaterFile);
        File.Move(updaterSource, updaterTarget, overwrite: true);

        var start = new ProcessStartInfo
        {
            FileName = updaterTarget,
            WorkingDirectory = appDir,
            UseShellExecute = true,
            Arguments = $"\"{extractedDir}\" \"{appDir}\" \"{currentExe}\" {Environment.ProcessId}"
        };
        using var process = Process.Start(start);
        return new UpdaterLaunchResult(true, "Updater launched.");
    }

    internal static ReleaseInfo? ParseRelease(JsonElement root, OSPlatform platform)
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
                if (!string.IsNullOrEmpty(assetName) && !string.IsNullOrEmpty(download))
                {
                    assets.Add(new ReleaseAsset(assetName, download));
                }
            }
        }

        var chosen = ReleaseAssetSelector.Select(assets, platform);
        if (chosen is null)
        {
            return null;
        }

        var version = AppVersion.Parse(tag) ?? new Version(0, 0, 0, 0);
        return new ReleaseInfo(tag, string.IsNullOrEmpty(name) ? tag : name, version, chosen.Name, chosen.DownloadUrl);
    }

    private static string UpdaterFileName(string baseName) =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? baseName + ".exe" : baseName;

    private static string SafeToken(string value)
    {
        var token = new string(value.Where(char.IsAsciiLetterOrDigit).ToArray());
        return token.Length == 0 ? "App" : token;
    }
}

/// <summary>Whether the updater was started, and why not.</summary>
public sealed record UpdaterLaunchResult(bool Started, string Message);
