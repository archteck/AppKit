using System.Diagnostics;
using System.Runtime.InteropServices;
using ArchTeck.AppKit.Tools;
using Xunit;

namespace ArchTeck.AppKit.Tests;

public class DotnetToolsTests
{
    private static readonly string s_home = Path.Combine(Path.GetTempPath(), "home");
    private static readonly string s_tools = Path.Combine(s_home, ".dotnet", "tools");

    private static DotnetTools.EnvironmentLookup Env(Dictionary<string, string> vars, HashSet<string> files,
        OSPlatform? os = null)
        => new(name => vars.GetValueOrDefault(name), files.Contains, os ?? OSPlatform.Linux);

    [Fact(DisplayName = "A global tool is found in ~/.dotnet/tools even when PATH lacks it")]
    public void ResolveGlobalTool_UsesToolsFolder()
    {
        var kiota = Path.Combine(s_tools, "kiota");
        var env = Env(new() { ["HOME"] = s_home, ["PATH"] = "/usr/bin" }, [kiota]);

        Assert.Equal(kiota, DotnetTools.ResolveGlobalTool("kiota", env));
    }

    [Fact(DisplayName = "On Windows tools get .exe and live under USERPROFILE")]
    public void ResolveGlobalTool_Windows()
    {
        var exe = Path.Combine(s_tools, "reportgenerator.exe");
        var env = Env(new() { ["USERPROFILE"] = s_home }, [exe], OSPlatform.Windows);

        Assert.Equal(exe, DotnetTools.ResolveGlobalTool("reportgenerator", env));
    }

    [Fact(DisplayName = "DOTNET_CLI_HOME moves the tools folder")]
    public void ResolveGlobalTool_HonoursCliHome()
    {
        var cliHome = Path.Combine(Path.GetTempPath(), "cli");
        var kiota = Path.Combine(cliHome, ".dotnet", "tools", "kiota");
        var env = Env(new() { ["HOME"] = s_home, ["DOTNET_CLI_HOME"] = cliHome }, [kiota]);

        Assert.Equal(kiota, DotnetTools.ResolveGlobalTool("kiota", env));
    }

    [Fact(DisplayName = "An unknown tool or a path is left as given")]
    public void ResolveGlobalTool_FallsBack()
    {
        var env = Env(new() { ["HOME"] = s_home }, []);
        Assert.Equal("kiota", DotnetTools.ResolveGlobalTool("kiota", env));
        Assert.Equal("/opt/x/kiota", DotnetTools.ResolveGlobalTool("/opt/x/kiota", env));
    }

    [Fact(DisplayName = "dotnet on PATH wins; otherwise the usual install folders are tried")]
    public void ResolveDotnet_PathThenKnownFolders()
    {
        var onPath = Env(new() { ["PATH"] = "/custom/bin" }, ["/custom/bin/dotnet", "/usr/local/share/dotnet/dotnet"],
            OSPlatform.OSX);
        Assert.Equal("/custom/bin/dotnet", DotnetTools.ResolveDotnet(onPath));

        // Finder-launched macOS app: PATH is only the system folders.
        var finder = Env(new() { ["PATH"] = "/usr/bin:/bin" }, ["/usr/local/share/dotnet/dotnet"], OSPlatform.OSX);
        Assert.Equal("/usr/local/share/dotnet/dotnet", DotnetTools.ResolveDotnet(finder));

        Assert.Equal("dotnet", DotnetTools.ResolveDotnet(Env(new(), [])));
    }

    [Fact(DisplayName = "The child process gets the real file, PATH entries and DOTNET_ROOT")]
    public void Prepare_SetsFileAndEnvironment()
    {
        var kiota = Path.Combine(s_tools, "kiota");
        var env = Env(new() { ["HOME"] = s_home, ["PATH"] = "/usr/bin" }, [kiota, "/usr/share/dotnet/dotnet"]);
        var start = new ProcessStartInfo("kiota");
        start.Environment["PATH"] = "/usr/bin";

        DotnetTools.Prepare(start, env);

        Assert.Equal(kiota, start.FileName);
        var path = start.Environment["PATH"]!.Split(Path.PathSeparator);
        Assert.Equal("/usr/bin", path[0]);
        Assert.Contains("/usr/share/dotnet", path);
        Assert.Contains(s_tools, path);
        Assert.Equal("/usr/share/dotnet", start.Environment["DOTNET_ROOT"]);
    }

    [Fact(DisplayName = "DOTNET_ROOT is where the real dotnet is when /usr/bin/dotnet is a symlink")]
    public void Prepare_FollowsDotnetSymlink()
    {
        var env = new DotnetTools.EnvironmentLookup(
            name => name == "PATH" ? "/usr/bin" : null,
            file => file == "/usr/bin/dotnet",
            OSPlatform.Linux,
            path => path == "/usr/bin/dotnet" ? "/usr/lib/dotnet/dotnet" : path);
        var start = new ProcessStartInfo("dotnet");

        DotnetTools.Prepare(start, env);

        Assert.Equal("/usr/bin/dotnet", start.FileName);
        Assert.Equal("/usr/lib/dotnet", start.Environment["DOTNET_ROOT"]);
    }
}
