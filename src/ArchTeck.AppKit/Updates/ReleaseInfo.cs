namespace ArchTeck.AppKit.Updates;

/// <summary>The newest GitHub release and the asset picked for this platform.</summary>
public sealed record ReleaseInfo(string TagName, string Name, Version Version, string AssetName, string AssetDownloadUrl)
{
    /// <summary>SHA-256 of the asset (lowercase hex) as GitHub reports it; the download is checked against it.</summary>
    public string? AssetSha256 { get; init; }
}

/// <summary>One downloadable file of a release.</summary>
public sealed record ReleaseAsset(string Name, string DownloadUrl, string? Sha256 = null);
