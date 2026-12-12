namespace ArchTeck.AppKit.Updates;

/// <summary>
/// Where an app's releases live and how its files are named.
/// </summary>
/// <param name="RepoOwner">GitHub owner of the repository with the releases.</param>
/// <param name="RepoName">GitHub repository with the releases.</param>
/// <param name="AppName">Folder name under the local application data folder, also used in the User-Agent.</param>
/// <param name="UpdaterName">File name of the updater executable, without extension.</param>
/// <param name="MainExecutableName">File name of the app executable, without extension; used only when the
/// running process can't report its own path.</param>
public sealed record UpdateOptions(
    string RepoOwner,
    string RepoName,
    string AppName,
    string UpdaterName,
    string MainExecutableName);
