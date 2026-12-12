using System.Runtime.InteropServices;

namespace ArchTeck.AppKit.Updates;

/// <summary>Picks the release asset (a .zip) for an operating system.</summary>
public static class ReleaseAssetSelector
{
    /// <summary>
    /// The first .zip whose name names the platform ("win", "osx"/"mac", "linux"); otherwise the first .zip.
    /// </summary>
    public static ReleaseAsset? Select(IEnumerable<ReleaseAsset> assets, OSPlatform platform)
    {
        var zips = assets.Where(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
        return zips.FirstOrDefault(a => NamesPlatform(a.Name, platform)) ?? zips.FirstOrDefault();
    }

    /// <summary>The platform this process runs on.</summary>
    public static OSPlatform CurrentPlatform()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return OSPlatform.Windows;
        }

        return RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? OSPlatform.OSX : OSPlatform.Linux;
    }

    private static bool NamesPlatform(string name, OSPlatform platform)
    {
        if (platform == OSPlatform.Windows)
        {
            // "darwin" contains "win": don't take a macOS build for Windows.
            return name.Contains("win", StringComparison.OrdinalIgnoreCase)
                   && !name.Contains("darwin", StringComparison.OrdinalIgnoreCase);
        }

        if (platform == OSPlatform.OSX)
        {
            return name.Contains("osx", StringComparison.OrdinalIgnoreCase)
                   || name.Contains("mac", StringComparison.OrdinalIgnoreCase)
                   || name.Contains("darwin", StringComparison.OrdinalIgnoreCase);
        }

        return name.Contains("linux", StringComparison.OrdinalIgnoreCase);
    }
}
