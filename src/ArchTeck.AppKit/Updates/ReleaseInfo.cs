namespace ArchTeck.AppKit.Updates;

/// <summary>The newest GitHub release and the asset picked for this platform.</summary>
public sealed record ReleaseInfo(string TagName, string Name, Version Version, string AssetName, string AssetDownloadUrl);

/// <summary>One downloadable file of a release.</summary>
public sealed record ReleaseAsset(string Name, string DownloadUrl);
