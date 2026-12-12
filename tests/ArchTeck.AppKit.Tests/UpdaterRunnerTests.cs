using ArchTeck.AppKit.Updater;
using Xunit;

namespace ArchTeck.AppKit.Tests;

public sealed class UpdaterRunnerTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("appkit-updater-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact(DisplayName = "Missing arguments print usage")]
    public void Run_WithoutArguments_PrintsUsage()
    {
        using var error = new StringWriter();
        Assert.Equal(UpdaterRunner.UsageError, UpdaterRunner.Run([], "AppUpdater", error));
        Assert.Contains("Usage: AppUpdater", error.ToString(), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "New files replace the old ones, the update folder goes and the app restarts")]
    public void Run_CopiesFilesCleansUpAndRelaunches()
    {
        var source = Path.Combine(_root.FullName, "3.12.0");
        var target = Path.Combine(_root.FullName, "app");
        Directory.CreateDirectory(Path.Combine(source, "Assets"));
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(source, "App.dll"), "new");
        File.WriteAllText(Path.Combine(source, "Assets", "icon.ico"), "icon");
        File.WriteAllText(Path.Combine(target, "App.dll"), "old");
        File.WriteAllText(Path.Combine(target, "settings.json"), "keep");
        string? launched = null;

        var code = UpdaterRunner.Run([source, target, "/app/App"], "AppUpdater", TextWriter.Null,
            path =>
            {
                launched = path;
                return null;
            });

        Assert.Equal(0, code);
        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "App.dll")));
        Assert.Equal("icon", File.ReadAllText(Path.Combine(target, "Assets", "icon.ico")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(target, "settings.json")));
        Assert.False(Directory.Exists(source));
        Assert.Equal("/app/App", launched);
    }

    [Fact(DisplayName = "A missing update folder fails without relaunching")]
    public void Run_MissingSource_Fails()
    {
        var launched = false;
        var code = UpdaterRunner.Run([Path.Combine(_root.FullName, "nope"), _root.FullName, "/app/App"],
            "AppUpdater", TextWriter.Null, _ =>
            {
                launched = true;
                return null;
            });

        Assert.Equal(UpdaterRunner.Failed, code);
        Assert.False(launched);
    }
}
