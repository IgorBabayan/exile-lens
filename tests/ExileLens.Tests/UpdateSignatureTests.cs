using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExileLens.Application.Updates;
using ExileLens.Infrastructure.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>
/// Update signing: the app installs an update only when SHA256SUMS.txt is signed (SHA256SUMS.txt.sig, DER ECDSA P-256)
/// by the release key whose public half is built in, and the download matches the signed hash.
/// </summary>
[TestClass]
public sealed class UpdateSignatureTests
{
    private static readonly string Asset =
        $"ExileLens-9.0.0-{PlatformAssetMatcher.CurrentRid()}{PlatformAssetMatcher.PreferredSuffixes()[0]}";

    private static readonly byte[] Package = Encoding.UTF8.GetBytes("exile lens package");

    private static (ECDsa Key, string PublicKey) NewKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static byte[] Sign(ECDsa key, byte[] data) =>
        key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    private static byte[] Sums(string sha) => Encoding.UTF8.GetBytes($"{sha}  {Asset}\n0000  ExileLens-9.0.0-other.zip\n");

    private static string PackageSha => Convert.ToHexStringLower(SHA256.HashData(Package));

    [TestMethod]
    public void PublicKeyFormatMatchesReleaseInstructions()
    {
        // docs/RELEASE.md generates the pair with ExportPkcs8PrivateKey / ExportSubjectPublicKeyInfo.
        var (key, publicKey) = NewKey();
        using (key)
        {
            StringAssert.StartsWith(publicKey, "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE");
            using var reimported = ECDsa.Create();
            reimported.ImportPkcs8PrivateKey(key.ExportPkcs8PrivateKey(), out _);
            var data = Sums("ab");
            Assert.IsTrue(UpdateSignature.Verify(data, Sign(reimported, data), publicKey));
        }
    }

    [TestMethod]
    public void SignedChecksumsVerify()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            var sums = Sums("ABCD");
            var (sha, result) = UpdateSignature.VerifyChecksums(sums, Sign(key, sums), publicKey, Asset);
            Assert.AreEqual(UpdateVerification.Verified, result);
            Assert.AreEqual("abcd", sha);
        }
    }

    [TestMethod]
    public void TamperedChecksumsAreRejected()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            var sums = Sums("abcd");
            var signature = Sign(key, sums);
            var tampered = Sums("ffff");
            var (sha, result) = UpdateSignature.VerifyChecksums(tampered, signature, publicKey, Asset);
            Assert.AreEqual(UpdateVerification.BadSignature, result);
            Assert.IsNull(sha);
        }
    }

    [TestMethod]
    public void TamperedSignatureIsRejected()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            var sums = Sums("abcd");
            var signature = Sign(key, sums);
            signature[^1] ^= 0x01;
            Assert.AreEqual(UpdateVerification.BadSignature, UpdateSignature.VerifyChecksums(sums, signature, publicKey, Asset).Result);
        }
    }

    [TestMethod]
    public void SignatureFromAnotherKeyIsRejected()
    {
        var (key, _) = NewKey();
        var (other, otherPublic) = NewKey();
        using (key)
        using (other)
        {
            var sums = Sums("abcd");
            Assert.AreEqual(UpdateVerification.BadSignature, UpdateSignature.VerifyChecksums(sums, Sign(key, sums), otherPublic, Asset).Result);
        }
    }

    [TestMethod]
    public void MissingPiecesAreReported()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            var sums = Sums("abcd");
            var signature = Sign(key, sums);
            Assert.AreEqual(UpdateVerification.NoPublicKey, UpdateSignature.VerifyChecksums(sums, signature, null, Asset).Result);
            Assert.AreEqual(UpdateVerification.NoPublicKey, UpdateSignature.VerifyChecksums(sums, signature, " ", Asset).Result);
            Assert.AreEqual(UpdateVerification.NoChecksum, UpdateSignature.VerifyChecksums(null, signature, publicKey, Asset).Result);
            Assert.AreEqual(UpdateVerification.NoSignature, UpdateSignature.VerifyChecksums(sums, null, publicKey, Asset).Result);
            Assert.AreEqual(UpdateVerification.NoChecksum, UpdateSignature.VerifyChecksums(sums, signature, publicKey, "not-listed.zip").Result);
        }
    }

    [TestMethod]
    public void MalformedKeysAndSignaturesReturnFalse()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            var sums = Sums("abcd");
            var signature = Sign(key, sums);
            Assert.IsFalse(UpdateSignature.Verify(sums, signature, "not base64!"));
            Assert.IsFalse(UpdateSignature.Verify(sums, signature, Convert.ToBase64String([1, 2, 3])));
            Assert.IsFalse(UpdateSignature.Verify(sums, [], publicKey));
            Assert.IsFalse(UpdateSignature.Verify(sums, [1, 2, 3], publicKey));
            Assert.IsFalse(UpdateSignature.Verify(sums, new byte[UpdateSignature.MaxSignatureBytes + 1], publicKey));
        }
    }

    [TestMethod]
    public void OnlyP256KeysAreAccepted()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var sums = Sums("abcd");
        Assert.IsFalse(UpdateSignature.Verify(sums, Sign(p384, sums), Convert.ToBase64String(p384.ExportSubjectPublicKeyInfo())));
    }

    [TestMethod]
    public void ParseReleaseSeparatesChecksumAndSignature()
    {
        using var doc = JsonDocument.Parse(Release(withSignature: true));
        var release = GitHubUpdateService.ParseRelease(doc.RootElement, out var checksumUrl, out var signatureUrl);
        Assert.IsNotNull(release);
        Assert.AreEqual("https://x/sums", checksumUrl);
        Assert.AreEqual("https://x/sig", signatureUrl);
        CollectionAssert.AreEqual(new[] { Asset }, release.Value.Assets.Select(a => a.Name).ToArray());
    }

    [TestMethod]
    public async Task CheckOffersInstallOnlyForSignedRelease()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            var sums = Sums(PackageSha);
            var github = new FakeGitHub(sums, Sign(key, sums), withSignature: true);
            var update = await Service(github, publicKey).CheckAsync(CancellationToken.None);

            Assert.IsNotNull(update);
            Assert.AreEqual(UpdateVerification.Verified, update.Verification);
            // A local keeps MSTEST0017 from reading the "Expected" property name as the expected argument.
            var signedSha = update.ExpectedSha256;
            Assert.AreEqual(PackageSha, signedSha);
            Assert.IsTrue(update.CanInstall);
        }
    }

    [TestMethod]
    public async Task UnsignedReleaseIsManualOnly()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            var github = new FakeGitHub(Sums(PackageSha), signature: null, withSignature: false);
            var update = await Service(github, publicKey).CheckAsync(CancellationToken.None);

            Assert.IsNotNull(update);
            Assert.AreEqual(UpdateVerification.NoSignature, update.Verification);
            Assert.IsNull(update.ExpectedSha256);
            Assert.IsFalse(update.CanInstall);
        }
    }

    [TestMethod]
    public async Task BadlySignedReleaseIsManualOnly()
    {
        var (key, _) = NewKey();
        var (other, otherPublic) = NewKey();
        using (key)
        using (other)
        {
            var sums = Sums(PackageSha);
            var github = new FakeGitHub(sums, Sign(key, sums), withSignature: true);
            var update = await Service(github, otherPublic).CheckAsync(CancellationToken.None);

            Assert.AreEqual(UpdateVerification.BadSignature, update!.Verification);
            Assert.IsFalse(update.CanInstall);
        }
    }

    [TestMethod]
    public async Task BuildWithoutKeySkipsChecksumDownloads()
    {
        var github = new FakeGitHub(Sums(PackageSha), signature: [1], withSignature: true);
        var update = await Service(github, publicKey: null).CheckAsync(CancellationToken.None);

        Assert.AreEqual(UpdateVerification.NoPublicKey, update!.Verification);
        Assert.IsFalse(update.CanInstall);
        Assert.AreEqual(2, github.Paths.Count, "only the latest tag and the release itself are fetched");
        Assert.AreEqual("HEAD /IgorBabayan/exile-lens/releases/latest", github.Requests[0]);
        Assert.AreEqual("GET /repos/IgorBabayan/exile-lens/releases/tags/v9.0.0", github.Requests[1]);
    }

    [TestMethod]
    public async Task SameVersionUsesOnlyTheRedirectAndNoApiRequest()
    {
        // GitHub's API allows 60 anonymous requests an hour; the usual "nothing new" answer must not spend any
        var probe = Service(new FakeGitHub([], null, withSignature: false), publicKey: null);
        var github = new FakeGitHub([], null, withSignature: false) { LatestTag = $"v{probe.CurrentVersion}" };

        Assert.IsNull(await Service(github, publicKey: null).CheckAsync(CancellationToken.None));
        CollectionAssert.AreEqual(new[] { "HEAD /IgorBabayan/exile-lens/releases/latest" }, github.Requests);
    }

    [TestMethod]
    public async Task ProbeAsksForTheHtmlPage()
    {
        // For Accept: application/json github.com answers /releases/latest with JSON instead of the redirect
        var github = new FakeGitHub([], null, withSignature: false) { LatestTag = "v0.0.0" };
        using var client = new HttpClient(github);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");

        await new GitHubUpdateService(client, null!, NullLogger<GitHubUpdateService>.Instance).CheckAsync(CancellationToken.None);

        Assert.AreEqual("text/html", github.LastAccept);
    }

    [TestMethod]
    public async Task ClientThatFollowsRedirectsReadsTheTagFromTheFinalUrl()
    {
        var github = new FakeGitHub(Sums(PackageSha), null, withSignature: false) { FollowRedirects = true };

        var update = await Service(github, publicKey: null).CheckAsync(CancellationToken.None);

        Assert.AreEqual("v9.0.0", update?.Tag);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.TooManyRequests)]
    public async Task RateLimitedApiThrowsAReadableMessage(HttpStatusCode status)
    {
        var github = new FakeGitHub(Sums(PackageSha), null, withSignature: false) { ApiStatus = status };

        var ex = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => Service(github, publicKey: null).CheckAsync(CancellationToken.None));

        Assert.AreEqual(GitHubUpdateService.RateLimitedMessage, ex.Message);
        Assert.AreEqual(status, ex.StatusCode);
    }

    [TestMethod]
    public async Task NothingPublishedMakesNoApiRequest()
    {
        // Without releases /releases/latest redirects to the plain /releases page
        var github = new FakeGitHub([], null, withSignature: false) { LatestTag = null };

        Assert.IsNull(await Service(github, publicKey: null).CheckAsync(CancellationToken.None));
        Assert.AreEqual(1, github.Requests.Count);
    }

    [TestMethod]
    [DataRow("https://github.com/IgorBabayan/exile-lens/releases/tag/v1.0.87", "v1.0.87")]
    [DataRow("https://github.com/IgorBabayan/exile-lens/releases/tag/v1.0.87/", "v1.0.87")]
    [DataRow("/IgorBabayan/exile-lens/releases/tag/1.2.3", "1.2.3")]
    [DataRow("https://github.com/IgorBabayan/exile-lens/releases", null)]
    [DataRow("https://github.com/IgorBabayan/exile-lens/releases/tag/", null)]
    public void ReleaseTagIsReadFromTheRedirect(string location, string? expected) =>
        Assert.AreEqual(expected, GitHubUpdateService.ParseReleaseTag(new Uri(location, UriKind.RelativeOrAbsolute)));

    [TestMethod]
    public async Task OversizedSignatureIsIgnored()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            var github = new FakeGitHub(Sums(PackageSha), new byte[UpdateSignature.MaxSignatureBytes + 1], withSignature: true);
            var update = await Service(github, publicKey).CheckAsync(CancellationToken.None);
            Assert.AreEqual(UpdateVerification.NoSignature, update!.Verification);
        }
    }

    [TestMethod]
    public async Task DownloadRefusesUnverifiedUpdate()
    {
        using var paths = new TempPaths();
        var github = new FakeGitHub(Sums(PackageSha), signature: null, withSignature: false);
        var service = new GitHubUpdateService(new HttpClient(github), paths, NullLogger<GitHubUpdateService>.Instance);
        var update = new UpdateInfo(new SemanticVersion(9, 0, 0, null), "v9.0.0", "n", "", "", new UpdateAsset(Asset, "https://x/pkg", Package.Length),
            PackageSha, UpdateVerification.NoSignature);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.DownloadAsync(update, null, CancellationToken.None));
        Assert.IsFalse(github.Paths.Contains("/pkg"), "nothing is downloaded for an unverified update");
    }

    [TestMethod]
    public async Task DownloadOfSignedUpdateChecksHash()
    {
        var (key, publicKey) = NewKey();
        using (key)
        {
            using var paths = new TempPaths();
            var sums = Sums(PackageSha);
            var github = new FakeGitHub(sums, Sign(key, sums), withSignature: true);
            var service = new GitHubUpdateService(new HttpClient(github), paths, NullLogger<GitHubUpdateService>.Instance) { PublicKey = publicKey };
            var update = (await service.CheckAsync(CancellationToken.None))!;

            var file = await service.DownloadAsync(update, null, CancellationToken.None);
            CollectionAssert.AreEqual(Package, await File.ReadAllBytesAsync(file));

            github.PackageOverride = Encoding.UTF8.GetBytes("swapped package");
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => service.DownloadAsync(update, null, CancellationToken.None));
        }
    }

    [TestMethod]
    public void ManualOnlyMessagesExplainTheReason()
    {
        Assert.AreEqual(string.Empty, UpdateVerificationText.ManualOnly(UpdateVerification.Verified));
        foreach (var value in Enum.GetValues<UpdateVerification>().Where(v => v != UpdateVerification.Verified))
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(UpdateVerificationText.ManualOnly(value)), value.ToString());
        }

        StringAssert.Contains(UpdateVerificationText.ManualOnly(UpdateVerification.BadSignature), "signature");
        StringAssert.Contains(UpdateVerificationText.ManualOnly(UpdateVerification.NoSignature), "not signed");
    }

    [TestMethod]
    public void LocalBuildsHaveNoEmbeddedKey()
    {
        // Tests are built without -p:UpdatePublicKey; release builds get it from the UPDATE_PUBLIC_KEY variable.
        Assert.IsNull(GitHubUpdateService.EmbeddedPublicKey);
    }

    /// <summary>For checks only: <see cref="GitHubUpdateService.CheckAsync"/> never touches the app folders.</summary>
    private static GitHubUpdateService Service(FakeGitHub github, string? publicKey) =>
        new(new HttpClient(github), null!, NullLogger<GitHubUpdateService>.Instance) { PublicKey = publicKey };

    private static string Release(bool withSignature)
    {
        var signature = withSignature
            ? ",{\"name\":\"SHA256SUMS.txt.sig\",\"browser_download_url\":\"https://x/sig\",\"size\":1}"
            : string.Empty;
        return "{\"tag_name\":\"v9.0.0\",\"name\":\"Exile Lens 9.0.0\",\"body\":\"notes\",\"html_url\":\"https://x/release\",\"assets\":["
            + $"{{\"name\":\"{Asset}\",\"browser_download_url\":\"https://x/pkg\",\"size\":{Package.Length}}},"
            + "{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://x/sums\",\"size\":1}"
            + signature + "]}";
    }

    private sealed class FakeGitHub(byte[] sums, byte[]? signature, bool withSignature) : HttpMessageHandler
    {
        private const string Latest = "/IgorBabayan/exile-lens/releases/latest";

        public List<string> Paths { get; } = [];

        public List<string> Requests { get; } = [];

        public byte[]? PackageOverride { get; set; }

        /// <summary>Where /releases/latest redirects to; null: nothing published (redirect to /releases).</summary>
        public string? LatestTag { get; init; } = "v9.0.0";

        /// <summary>Behave like a client that follows the redirect itself.</summary>
        public bool FollowRedirects { get; init; }

        public HttpStatusCode ApiStatus { get; init; } = HttpStatusCode.OK;

        public string? LastAccept { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            Requests.Add($"{request.Method} {path}");

            if (path == Latest && request.Method == HttpMethod.Head)
            {
                LastAccept = request.Headers.Accept.ToString();
                var target = new Uri(LatestTag is null
                    ? "https://github.com/IgorBabayan/exile-lens/releases"
                    : $"https://github.com/IgorBabayan/exile-lens/releases/tag/{LatestTag}");
                if (FollowRedirects)
                {
                    request.RequestUri = target;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = target } });
            }

            if (path.StartsWith("/repos/IgorBabayan/exile-lens/releases/tags/", StringComparison.Ordinal) && ApiStatus != HttpStatusCode.OK)
            {
                return Task.FromResult(new HttpResponseMessage(ApiStatus));
            }

            byte[]? body = path switch
            {
                "/sums" => sums,
                "/sig" => signature,
                "/pkg" => PackageOverride ?? Package,
                "/repos/IgorBabayan/exile-lens/releases/tags/v9.0.0" => Encoding.UTF8.GetBytes(Release(withSignature)),
                _ => null,
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }
}
