using System.Globalization;
using System.Security.Cryptography;

namespace ArchTeck.AppKit.Updates;

/// <summary>Checks that keep an update to files the app's own GitHub releases published.</summary>
public static class UpdateSecurity
{
    /// <summary>
    /// True only for https://github.com/{owner}/{repo}/releases/download/… (GitHub then redirects to its own
    /// download host over HTTPS).
    /// </summary>
    public static bool IsTrustedAssetUrl(string? url, string owner, string repo)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var prefix = $"/{owner}/{repo}/releases/download/";
        return uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
               && !uri.AbsolutePath.Contains("/../", StringComparison.Ordinal);
    }

    /// <summary>"sha256:ABC…" (GitHub's asset digest) to lowercase hex; null for anything else.</summary>
    public static string? ParseSha256Digest(string? digest)
    {
        const string prefix = "sha256:";
        if (digest is null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var hex = digest[prefix.Length..].Trim();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex.ToLowerInvariant() : null;
    }

    /// <summary>
    /// A safe folder name for an extracted update ("v3.12.0" stays as is); null when nothing usable is left.
    /// </summary>
    public static string? SafeFolderName(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return null;
        }

        var cleaned = new string(label.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_').ToArray())
            .Trim('.');
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>Lowercase hex SHA-256 of a file.</summary>
    public static string Sha256OfFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLower(CultureInfo.InvariantCulture);
    }
}
