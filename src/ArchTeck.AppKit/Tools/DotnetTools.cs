using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ArchTeck.AppKit.Tools;

/// <summary>
/// Finds <c>dotnet</c> and .NET global tools (kiota, reportgenerator, …) even when they aren't on the app's PATH:
/// a desktop app started from Finder, the Start menu or a launcher often gets a shorter PATH than a terminal,
/// and a tool the app installs itself is only on PATH for processes started after the install.
/// </summary>
public static class DotnetTools
{
    /// <summary>
    /// Points <paramref name="start"/> at the real executable and gives the child process a PATH and DOTNET_ROOT
    /// that include the .NET install and the global tools folder.
    /// </summary>
    public static void Prepare(ProcessStartInfo start)
    {
        ArgumentNullException.ThrowIfNull(start);
        Prepare(start, Current());
    }

    /// <summary>Full path of <c>dotnet</c>, or "dotnet" when it can't be found.</summary>
    public static string ResolveDotnet() => ResolveDotnet(Current());

    /// <summary>Full path of a global tool command (e.g. "kiota"), or the command itself when it can't be found.</summary>
    public static string ResolveGlobalTool(string command) => ResolveGlobalTool(command, Current());

    internal static void Prepare(ProcessStartInfo start, EnvironmentLookup env)
    {
        start.FileName = IsDotnet(start.FileName) ? ResolveDotnet(env) : ResolveGlobalTool(start.FileName, env);

        var dotnet = ResolveDotnet(env);
        // Linux packages put a symlink in /usr/bin (-> /usr/lib/dotnet/dotnet or /usr/share/dotnet/dotnet): the runtime
        // lives next to the real file, so DOTNET_ROOT must point there, or global tools fail with "You must install .NET".
        var dotnetDir = Path.IsPathRooted(dotnet) ? Path.GetDirectoryName(env.RealPath(dotnet)) : null;
        var extra = new List<string>();
        if (dotnetDir is not null)
        {
            extra.Add(dotnetDir);
        }

        extra.Add(GlobalToolsDirectory(env));

        var currentPath = start.Environment.TryGetValue("PATH", out var p) ? p ?? string.Empty : string.Empty;
        var parts = currentPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var dir in extra.Where(d => !parts.Contains(d, env.PathComparer)))
        {
            parts.Add(dir);
        }

        start.Environment["PATH"] = string.Join(Path.PathSeparator, parts);

        // Global tools are apphosts: they find the runtime through DOTNET_ROOT when it isn't in the default place.
        if (dotnetDir is not null && string.IsNullOrEmpty(env.Get("DOTNET_ROOT")))
        {
            start.Environment["DOTNET_ROOT"] = dotnetDir;
        }
    }

    internal static string ResolveDotnet(EnvironmentLookup env)
    {
        var name = env.Os == OSPlatform.Windows ? "dotnet.exe" : "dotnet";
        var fromPath = FindOnPath(name, env);
        if (fromPath is not null)
        {
            return fromPath;
        }

        var candidates = new List<string>();
        var root = env.Get("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(root))
        {
            candidates.Add(Path.Combine(root, name));
        }

        if (env.Os == OSPlatform.Windows)
        {
            var programFiles = env.Get("ProgramFiles");
            if (!string.IsNullOrEmpty(programFiles))
            {
                candidates.Add(Path.Combine(programFiles, "dotnet", name));
            }
        }
        else if (env.Os == OSPlatform.OSX)
        {
            candidates.AddRange(["/usr/local/share/dotnet/dotnet", "/opt/homebrew/bin/dotnet", "/usr/local/bin/dotnet"]);
        }
        else
        {
            candidates.AddRange(["/usr/share/dotnet/dotnet", "/usr/lib/dotnet/dotnet", "/usr/bin/dotnet",
                "/snap/bin/dotnet"]);
        }

        var home = Home(env);
        if (!string.IsNullOrEmpty(home))
        {
            candidates.Add(Path.Combine(home, ".dotnet", name));
        }

        return candidates.FirstOrDefault(env.FileExists) ?? "dotnet";
    }

    internal static string ResolveGlobalTool(string command, EnvironmentLookup env)
    {
        if (string.IsNullOrEmpty(command) || Path.IsPathRooted(command)
            || command.Contains('/', StringComparison.Ordinal) || command.Contains('\\', StringComparison.Ordinal))
        {
            return command;
        }

        var name = env.Os == OSPlatform.Windows && !command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? command + ".exe"
            : command;

        // The tools folder first: that is where `dotnet tool install -g` (run by the apps) puts it.
        var inTools = Path.Combine(GlobalToolsDirectory(env), name);
        if (env.FileExists(inTools))
        {
            return inTools;
        }

        return FindOnPath(name, env) ?? command;
    }

    internal static string GlobalToolsDirectory(EnvironmentLookup env)
    {
        // DOTNET_CLI_HOME moves the whole ".dotnet" folder.
        var cliHome = env.Get("DOTNET_CLI_HOME");
        var home = string.IsNullOrEmpty(cliHome) ? Home(env) : cliHome;
        return Path.Combine(home ?? string.Empty, ".dotnet", "tools");
    }

    private static string? FindOnPath(string name, EnvironmentLookup env)
    {
        var path = env.Get("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), name);
            if (env.FileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? Home(EnvironmentLookup env) =>
        env.Os == OSPlatform.Windows ? env.Get("USERPROFILE") : env.Get("HOME");

    private static bool IsDotnet(string fileName) =>
        string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase)
        || string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase);

    private static EnvironmentLookup Current()
    {
        var os = OperatingSystem.IsWindows() ? OSPlatform.Windows
            : OperatingSystem.IsMacOS() ? OSPlatform.OSX
            : OSPlatform.Linux;
        return new EnvironmentLookup(Environment.GetEnvironmentVariable, File.Exists, os, FollowLinks);
    }

    private static string FollowLinks(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    internal sealed record EnvironmentLookup(
        Func<string, string?> Get,
        Func<string, bool> FileExists,
        OSPlatform Os,
        Func<string, string>? ResolveLink = null)
    {
        /// <summary>The file a symlink points to (following every link), or the path itself.</summary>
        public string RealPath(string path) => ResolveLink?.Invoke(path) ?? path;

        public StringComparer PathComparer => Os == OSPlatform.Windows
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
    }
}
