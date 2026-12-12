using System.Diagnostics;

namespace ArchTeck.AppKit.Updater;

/// <summary>
/// The body of an app's updater executable: waits for the app to exit, copies the new files over it,
/// removes the update folder and starts the app again. An updater's Main is one line:
/// <c>return UpdaterRunner.Run(args, "MyAppUpdater");</c>
/// </summary>
public static class UpdaterRunner
{
    /// <summary>Exit code when the arguments are missing.</summary>
    public const int UsageError = 2;

    /// <summary>Exit code when the update failed.</summary>
    public const int Failed = 1;

    /// <summary>
    /// args: &lt;sourceUpdateDir&gt; &lt;targetAppDir&gt; &lt;mainExePath&gt; [parentPid]
    /// </summary>
    public static int Run(string[] args, string updaterName, TextWriter? error = null,
        Func<string, Process?>? launch = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        error ??= Console.Error;
        if (args.Length < 3)
        {
            error.WriteLine($"Usage: {updaterName} <sourceUpdateDir> <targetAppDir> <mainExePath> [parentPid]");
            return UsageError;
        }

        var source = Path.GetFullPath(args[0]);
        var target = Path.GetFullPath(args[1]);
        var mainExe = args[2];
        if (string.Equals(source.TrimEnd(Path.DirectorySeparatorChar), target.TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.Ordinal))
        {
            error.WriteLine("The update folder and the app folder must be different.");
            return UsageError;
        }

        try
        {
            if (args.Length >= 4 && int.TryParse(args[3], out var parentPid) && parentPid > 0)
            {
                WaitForExit(parentPid, TimeSpan.FromSeconds(30));
            }

            CopyDirectory(source, target);
            TryDeleteDirectory(source);

            launch ??= path => Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = false });
            using var started = launch(mainExe);
            return 0;
        }
#pragma warning disable CA1031 // The updater reports any failure and exits; there is no caller to rethrow to.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            error.WriteLine(ex);
            return Failed;
        }
    }

    /// <summary>Copies every file under <paramref name="sourceDir"/> to <paramref name="destDir"/>, overwriting.</summary>
    public static void CopyDirectory(string sourceDir, string destDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            throw new DirectoryNotFoundException(sourceDir);
        }

        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(destDir, Path.GetRelativePath(sourceDir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            try
            {
                File.Copy(file, dest, overwrite: true);
            }
            catch (IOException)
            {
                // The app may still hold a file for a moment after exiting.
                Thread.Sleep(200);
                File.Copy(file, dest, overwrite: true);
            }
        }
    }

    private static void WaitForExit(int pid, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited)
            {
                process.WaitForExit(timeout);
            }
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Cleanup only.
        }
        catch (UnauthorizedAccessException)
        {
            // Cleanup only.
        }
    }
}
