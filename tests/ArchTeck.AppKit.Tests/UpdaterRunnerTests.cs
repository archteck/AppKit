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

    [Fact(DisplayName = "A missing update folder fails but the app still starts")]
    public void Run_MissingSource_FailsAndRelaunches()
    {
        var launched = false;
        var code = UpdaterRunner.Run([Path.Combine(_root.FullName, "nope"), _root.FullName, "/app/App"],
            "AppUpdater", TextWriter.Null, _ =>
            {
                launched = true;
                return null;
            });

        Assert.Equal(UpdaterRunner.Failed, code);
        Assert.True(launched);
    }

    [Fact(DisplayName = "A copy that fails halfway puts the old files back")]
    public void CopyDirectory_Failure_RollsBack()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root.FullName, "new")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(_root.FullName, "app")).FullName;
        File.WriteAllText(Path.Combine(source, "a.dll"), "new a");
        File.WriteAllText(Path.Combine(source, "b.dll"), "new b");
        File.WriteAllText(Path.Combine(source, "c.dll"), "new c");
        File.WriteAllText(Path.Combine(target, "a.dll"), "old a");
        // A folder where a file must go makes that copy fail.
        Directory.CreateDirectory(Path.Combine(target, "b.dll"));

        var attempts = UpdaterRunner.CopyAttempts;
        UpdaterRunner.CopyAttempts = 1;
        try
        {
            Assert.ThrowsAny<Exception>(() => UpdaterRunner.CopyDirectory(source, target));
        }
        finally
        {
            UpdaterRunner.CopyAttempts = attempts;
        }

        Assert.Equal("old a", File.ReadAllText(Path.Combine(target, "a.dll")));
        Assert.False(File.Exists(Path.Combine(target, "c.dll")));
    }

    [Fact(DisplayName = "Same folder for update and app is refused")]
    public void Run_SameFolders_IsUsageError()
        => Assert.Equal(UpdaterRunner.UsageError,
            UpdaterRunner.Run([_root.FullName, _root.FullName + Path.DirectorySeparatorChar, "/app/App"], "AppUpdater",
                TextWriter.Null, _ => null));
}
