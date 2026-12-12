# AppKit

Shared building blocks for ArchTeck's Avalonia desktop apps ([KiotaUiClient](https://github.com/archteck/KiotaUiClient), [CollectorUI](https://github.com/archteck/CollectorUI)). Plain .NET 11, no UI framework and no package dependencies.

It is consumed as a **git submodule**: no NuGet feed, no package publishing, no tokens.

## What's inside

| Namespace | What it does |
|---|---|
| `ArchTeck.AppKit.Updates` | `GitHubReleaseUpdater`: reads the latest GitHub release (anonymous API call), picks the `.zip` for this OS, downloads it with progress, extracts it next to the app and starts the updater. `AppVersion` reads and compares versions (`v3.12.0`, `3.12.0-beta+sha`, …). |
| `ArchTeck.AppKit.Updater` | `UpdaterRunner`: the whole body of an app's updater executable. It waits for the app to exit, copies the new files over it, removes the update folder and starts the app again. |

## Using it in an app

```bash
git submodule add https://github.com/archteck/AppKit.git external/AppKit
```

Add `external/AppKit/src/ArchTeck.AppKit/ArchTeck.AppKit.csproj` to the solution and reference it from the app and from its updater project:

```csharp
// App
var updater = new GitHubReleaseUpdater(new UpdateOptions(
    RepoOwner: "archteck", RepoName: "CollectorUI", AppName: "CollectorUI",
    UpdaterName: "CollectorUIUpdater", MainExecutableName: "CollectorUI"));

var latest = await updater.GetLatestReleaseAsync();
if (latest is not null && GitHubReleaseUpdater.IsUpdateAvailable(latest.Version))
{
    var zip = await updater.DownloadAssetAsync(latest.AssetDownloadUrl, progress);
    var folder = GitHubReleaseUpdater.ExtractToNewFolder(zip, latest.TagName);
    if (updater.StartUpdater(folder).Started)
    {
        // shut the app down
    }
}

// Updater's Program.cs
return UpdaterRunner.Run(args, "CollectorUIUpdater");
```

In GitHub Actions, check out with submodules:

```yaml
- uses: actions/checkout@v7
  with:
    submodules: true
```

After cloning an app: `git clone --recurse-submodules …`, or `git submodule update --init` in an existing clone. To move an app to a newer AppKit: `git submodule update --remote external/AppKit` and commit.

## Build and test

```bash
dotnet test
```

## License

MIT, see [LICENSE](LICENSE).
