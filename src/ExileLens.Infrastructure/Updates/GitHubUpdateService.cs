using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ExileLens.Application.Storage;
using ExileLens.Application.Updates;
using Microsoft.Extensions.Logging;

namespace ExileLens.Infrastructure.Updates;

/// <summary>
/// Checks GitHub Releases for a newer semantic version with an asset for this OS/architecture, downloads it
/// to the cache folder and verifies the SHA-256 published in the release's SHA256SUMS.txt. The checksum file must be
/// signed (SHA256SUMS.txt.sig) with the release key whose public half is built into this assembly
/// (see <see cref="UpdateSignature"/>); otherwise the update is offered only as a manual download. Installation is
/// only started after explicit user confirmation (handled by the UI). User data lives outside the install
/// folder, so settings and profiles survive updates.
/// </summary>
public sealed class GitHubUpdateService(HttpClient http, IAppPaths paths, ILogger<GitHubUpdateService> logger) : IUpdateService
{
    public const string Repository = "IgorBabayan/exile-lens";

    public const string RateLimitedMessage = "GitHub's request limit was reached, please try again later.";

    private const string ReleaseTagPathMarker = "/releases/tag/";

    /// <summary>AssemblyMetadata key that carries the release public key (set by CI from the UPDATE_PUBLIC_KEY variable).</summary>
    public const string PublicKeyMetadata = "UpdatePublicKey";

    /// <summary>Release public key built into this assembly; null for local builds without -p:UpdatePublicKey.</summary>
    public static string? EmbeddedPublicKey { get; } = ReadEmbeddedPublicKey();

    public SemanticVersion CurrentVersion { get; } = ReadCurrentVersion();

    /// <summary>Key that release checksum files must be signed with. Overridable for tests only.</summary>
    internal string? PublicKey { get; init; } = EmbeddedPublicKey;

    public async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken)
    {
        // github.com/<repo>/releases/latest redirects to .../releases/tag/<tag>. Unlike api.github.com it has no
        // 60 requests/hour limit, so the usual "nothing new" answer costs one HEAD request and no API quota
        var latestTag = await FindLatestTagAsync(cancellationToken).ConfigureAwait(false);
        if (latestTag is null || !SemanticVersion.TryParse(latestTag, out var latest) || latest <= CurrentVersion)
        {
            return null;
        }

        // Only a real update needs the asset list (names, sizes, download URLs) from the API
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/{Repository}/releases/tags/{Uri.EscapeDataString(latestTag)}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        ThrowIfRateLimited(response);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogInformation("Update check returned {Status}", (int)response.StatusCode);
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var release = ParseRelease(doc.RootElement, out var checksumUrl, out var signatureUrl);
        if (release is null || release.Value.Version <= CurrentVersion)
        {
            return null;
        }

        var (version, tag, name, notes, htmlUrl, assets) = release.Value;
        var asset = PlatformAssetMatcher.Select(assets, PlatformAssetMatcher.CurrentRid(), PlatformAssetMatcher.PreferredSuffixes());
        if (asset is null)
        {
            return null;
        }

        // Without a key nothing can be trusted, so skip both downloads; the signature is fetched only next to a checksum file.
        byte[]? sums = null;
        byte[]? signature = null;
        if (!string.IsNullOrWhiteSpace(PublicKey) && checksumUrl is not null)
        {
            sums = await GetSmallAsync(checksumUrl, UpdateSignature.MaxChecksumBytes, cancellationToken).ConfigureAwait(false);
            if (sums is not null && signatureUrl is not null)
            {
                signature = await GetSmallAsync(signatureUrl, UpdateSignature.MaxSignatureBytes, cancellationToken).ConfigureAwait(false);
            }
        }

        var (sha, verification) = UpdateSignature.VerifyChecksums(sums, signature, PublicKey, asset.Name);
        if (verification != UpdateVerification.Verified)
        {
            logger.LogWarning("Update {Version} cannot be installed automatically: {Verification}", version, verification);
        }

        return new UpdateInfo(version, tag, name, notes, htmlUrl, asset, sha, verification);
    }

    /// <summary>The tag /releases/latest redirects to, or null when nothing is published.</summary>
    private async Task<string?> FindLatestTagAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{Repository}/releases/latest");
        // The shared client asks for JSON by default, and for JSON github.com answers here without redirecting
        request.Headers.Accept.ParseAdd("text/html");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        ThrowIfRateLimited(response);
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            return ParseReleaseTag(response.Headers.Location);
        }

        response.EnsureSuccessStatusCode();

        // A client that follows redirects ends on the tag page itself (or on /releases when nothing is published)
        return ParseReleaseTag(response.RequestMessage?.RequestUri);
    }

    /// <summary>"https://github.com/o/r/releases/tag/v1.0.87" → "v1.0.87"; anything else (e.g. ".../releases") → null.</summary>
    internal static string? ParseReleaseTag(Uri? location)
    {
        if (location is null)
        {
            return null;
        }

        var path = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
        var index = path.LastIndexOf(ReleaseTagPathMarker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        var tag = Uri.UnescapeDataString(path[(index + ReleaseTagPathMarker.Length)..].TrimEnd('/'));
        return tag.Length == 0 || tag.Contains('/') ? null : tag;
    }

    private static void ThrowIfRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new HttpRequestException(RateLimitedMessage, null, response.StatusCode);
        }
    }

    /// <summary>Downloads a small release file as exact bytes (what was signed); null when missing or over <paramref name="maxBytes"/>.</summary>
    private async Task<byte[]?> GetSmallAsync(string url, int maxBytes, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[Math.Min(maxBytes + 1, 8192)];
        int n;
        while ((n = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + n > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, n);
        }

        return buffer.ToArray();
    }

    public async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!update.CanInstall)
        {
            throw new InvalidOperationException(
                $"The release could not be verified ({update.Verification}); refusing to install an unverified download.");
        }

        var dir = Path.Combine(paths.CacheDirectory, "updates");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, update.Asset.Name);
        var temp = target + ".part";

        using (var response = await http.GetAsync(update.Asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? update.Asset.Size;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer, 0, n);
                await file.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                read += n;
                if (total > 0)
                {
                    progress?.Report((double)read / total);
                }
            }

            var actual = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (!string.Equals(actual, update.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                file.Close();
                File.Delete(temp);
                throw new InvalidDataException("Downloaded update failed checksum verification.");
            }
        }

        File.Move(temp, target, overwrite: true);
        return target;
    }

    public bool Install(string downloadedPath)
    {
        ProcessStartInfo psi;
        var restarts = false;
        if (OperatingSystem.IsWindows() && downloadedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            // Silent in-place upgrade that starts the new version: an update started from Exile Lens itself always
            // restarts it. App Launcher installs with /RELAUNCH=0 and decides on its own whether to start the app.
            var logPath = Path.Combine(Path.GetDirectoryName(downloadedPath)!, "install.log");
            psi = new ProcessStartInfo(downloadedPath)
            {
                UseShellExecute = true,
                Arguments = BuildWindowsInstallerArguments(logPath),
            };
            restarts = true;
        }
        else if (OperatingSystem.IsMacOS())
        {
            psi = new ProcessStartInfo("open", [downloadedPath]);
        }
        else if (OperatingSystem.IsLinux())
        {
            // AppImage/tarball: reveal the file; the user replaces the old AppImage.
            psi = new ProcessStartInfo("xdg-open", [Path.GetDirectoryName(downloadedPath)!]);
        }
        else
        {
            psi = new ProcessStartInfo(Path.GetDirectoryName(downloadedPath)!) { UseShellExecute = true };
        }

        Process.Start(psi)?.Dispose();
        return restarts;
    }

    /// <summary>Command line of the silent self-update installer (see build/windows/installer.iss).</summary>
    /// <remarks>
    /// /VERYSILENT              no wizard and no progress window
    /// /CLOSEAPPLICATIONS       close Exile Lens if it is still running when files are replaced
    /// /NORESTARTAPPLICATIONS   do not let Restart Manager start it again...
    /// /RELAUNCH=1              ...because the installer script starts it itself after installation
    /// </remarks>
    internal static string BuildWindowsInstallerArguments(string logPath) =>
        $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /RELAUNCH=1 /LOG=\"{logPath}\"";

    internal static (SemanticVersion Version, string Tag, string Name, string Notes, string HtmlUrl, List<UpdateAsset> Assets)? ParseRelease(
        JsonElement root, out string? checksumUrl, out string? signatureUrl)
    {
        checksumUrl = null;
        signatureUrl = null;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean())
        {
            return null;
        }

        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        if (!SemanticVersion.TryParse(tag, out var version))
        {
            return null;
        }

        var assets = new List<UpdateAsset>();
        if (root.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in arr.EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? string.Empty;
                var url = a.GetProperty("browser_download_url").GetString() ?? string.Empty;
                var size = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                if (name == UpdateSignature.ChecksumAsset)
                {
                    checksumUrl = url;
                }
                else if (name == UpdateSignature.SignatureAsset)
                {
                    signatureUrl = url;
                }
                else
                {
                    assets.Add(new UpdateAsset(name, url, size));
                }
            }
        }

        return (version, tag!,
            root.TryGetProperty("name", out var n) ? n.GetString() ?? tag! : tag!,
            root.TryGetProperty("body", out var b) ? b.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("html_url", out var h) ? h.GetString() ?? string.Empty : string.Empty,
            assets);
    }

    private static string? ReadEmbeddedPublicKey()
    {
        foreach (var meta in typeof(GitHubUpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (meta.Key == PublicKeyMetadata && !string.IsNullOrWhiteSpace(meta.Value))
            {
                return meta.Value.Trim();
            }
        }

        return null;
    }

    private static SemanticVersion ReadCurrentVersion()
    {
        var info = typeof(GitHubUpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return SemanticVersion.TryParse(info, out var v) ? v : new SemanticVersion(0, 0, 0, null);
    }
}
