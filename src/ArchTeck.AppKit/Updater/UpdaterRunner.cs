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

        launch ??= path => Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = false });
        var code = 0;
        try
        {
            if (args.Length >= 4 && int.TryParse(args[3], out var parentPid) && parentPid > 0)
            {
                WaitForExit(parentPid, TimeSpan.FromSeconds(30));
            }

            // All or nothing: a failed copy puts the old files back, so the app is never left half updated.
            CopyDirectory(source, target);
            TryDeleteDirectory(source);
        }
#pragma warning disable CA1031 // The updater reports any failure and exits; there is no caller to rethrow to.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Report(error, updaterName, ex);
            code = Failed;
        }

        // Start the app again either way: updated, or as it was before.
        try
        {
            using var started = launch(mainExe);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Report(error, updaterName, ex);
            code = Failed;
        }

        return code;
    }

    /// <summary>
    /// Copies every file under <paramref name="sourceDir"/> to <paramref name="destDir"/>, overwriting. If any file
    /// can't be written, the files already replaced are restored and the new ones removed before rethrowing.
    /// </summary>
    public static void CopyDirectory(string sourceDir, string destDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            throw new DirectoryNotFoundException(sourceDir);
        }

        Directory.CreateDirectory(destDir);
        var backupDir = Path.Combine(Path.GetTempPath(), "appkit-update-backup-" + Guid.NewGuid().ToString("N"));
        var replaced = new List<(string Dest, string Backup)>();
        var added = new List<string>();
        try
        {
            foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceDir, file);
                var dest = Path.Combine(destDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (File.Exists(dest))
                {
                    var backup = Path.Combine(backupDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(dest, backup, overwrite: true);
                    replaced.Add((dest, backup));
                }
                else
                {
                    added.Add(dest);
                }

                CopyWithRetry(file, dest);
            }
        }
        catch
        {
            foreach (var (dest, backup) in replaced)
            {
                TryRun(() => CopyWithRetry(backup, dest));
            }

            foreach (var dest in added)
            {
                TryRun(() => File.Delete(dest));
            }

            throw;
        }
        finally
        {
            TryDeleteDirectory(backupDir);
        }
    }

    internal static int CopyAttempts { get; set; } = 10;

    private static void CopyWithRetry(string from, string to)
    {
        // The app may hold files for a moment after it exits (antivirus scans do the same on Windows).
        var attempts = CopyAttempts;
        for (var i = 1; ; i++)
        {
            try
            {
                File.Copy(from, to, overwrite: true);
                return;
            }
            catch (IOException) when (i < attempts)
            {
                Thread.Sleep(300);
            }
            catch (UnauthorizedAccessException) when (i < attempts)
            {
                Thread.Sleep(300);
            }
        }
    }

    private static void Report(TextWriter error, string updaterName, Exception ex)
    {
        error.WriteLine(ex);
        // The updater has no window: keep the reason where the user (or a bug report) can find it.
        TryRun(() => File.AppendAllText(Path.Combine(Path.GetTempPath(), updaterName + ".log"),
            $"{DateTime.Now:O} {ex}{Environment.NewLine}"));
    }

    private static void TryRun(Action action)
    {
        try
        {
            action();
        }
        catch (IOException)
        {
            // Best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort.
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
