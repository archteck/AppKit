using System.Diagnostics;
using System.Reflection;

namespace ArchTeck.AppKit.Updates;

/// <summary>Reads the running app's version and compares release tags with it.</summary>
public static class AppVersion
{
    private static readonly char[] s_suffixStart = ['-', '+'];

    /// <summary>
    /// The version string of the entry assembly: informational version, then file version,
    /// then the executable's product version, then the assembly version.
    /// </summary>
    public static string CurrentString(Assembly? assembly = null)
    {
        var asm = assembly ?? Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            return info;
        }

        var file = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        if (!string.IsNullOrWhiteSpace(file))
        {
            return file;
        }

        var fromExe = TryReadExecutableVersion();
        if (!string.IsNullOrWhiteSpace(fromExe))
        {
            return fromExe;
        }

        return asm.GetName().Version?.ToString() ?? "0.0.0";
    }

    /// <summary>The running app's version, without prerelease or build metadata.</summary>
    public static Version Current(Assembly? assembly = null) => Parse(CurrentString(assembly)) ?? new Version(0, 0, 0);

    /// <summary>
    /// Parses "v1.2.3", "1.2.3-beta+abc" or "1.2.3.4" into a <see cref="Version"/>; null when it isn't one.
    /// </summary>
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim().TrimStart('v', 'V');
        var cut = trimmed.IndexOfAny(s_suffixStart);
        if (cut > 0)
        {
            trimmed = trimmed[..cut];
        }

        return Version.TryParse(trimmed, out var version) ? version : null;
    }

    /// <summary>True when <paramref name="latest"/> is newer than <paramref name="current"/> (missing parts count as 0).</summary>
    public static bool IsNewer(Version latest, Version current) => Normalize(latest) > Normalize(current);

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private static string? TryReadExecutableVersion()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                return null;
            }

            var info = FileVersionInfo.GetVersionInfo(exePath);
            return !string.IsNullOrWhiteSpace(info.ProductVersion) ? info.ProductVersion : info.FileVersion;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
