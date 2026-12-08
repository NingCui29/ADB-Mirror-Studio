using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using AdbMirrorStudio.Application.Updates;
using AdbMirrorStudio.Infrastructure.Updates;

namespace AdbMirrorStudio.UnitTests;

public sealed class GitHubUpdateServiceTests
{
    [Theory]
    [InlineData(true, "V1.0.0-2026.11.23", 1200, true)]
    [InlineData(false, "V1.0.0-2026.11.23", 1200, false)]
    [InlineData(true, "V1.0.0-2026.11.22", 1200, false)]
    [InlineData(true, "V1.0.0-2026.11.23", 123456, false)]
    public async Task CheckAsync_OffersSmallerIncrementalInstallerForExactInstalledBuild(
        bool installed, string current, int patchSize, bool expected)
    {
        const string latest = "V1.2.0-2026.11.24";
        const string delta = "ADB-Mirror-Studio-Update-V1.0.0-2026.11.23-to-" + latest + "-win-x64.exe";
        using var client = ClientFor(latest, incrementalName: delta, incrementalSize: patchSize);
        var service = new GitHubUpdateService(client, current, "owner", "repo", allowIncrementalUpdates: installed);

        var update = await service.CheckAsync();

        Assert.NotNull(update.Installer);
        Assert.Equal(expected ? delta : null, update.IncrementalInstaller?.FileName);
    }

    [Fact]
    public async Task CheckAsync_ReturnsVerifiableInstallerWhenNewerVersionExists()
    {
        using var client = ClientFor("V1.2.0");
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");

        var update = await service.CheckAsync();

        Assert.True(update.IsUpdateAvailable);
        Assert.Equal("V1.2.0", update.LatestVersion);
        Assert.NotNull(update.Installer);
        Assert.Equal("ADB-Mirror-Studio-Setup-V1.2.0-win-x64.exe", update.Installer.FileName);
        Assert.Equal(123456, update.Installer.Size);
        Assert.Equal(new string('A', 64), update.Installer.Sha256);
    }

    [Fact]
    public async Task CheckAsync_DoesNotOfferSameVersion()
    {
        using var client = ClientFor("v1.0.0");
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");

        var update = await service.CheckAsync();

        Assert.False(update.IsUpdateAvailable);
        Assert.Equal("V1.0.0", update.CurrentVersion);
    }

    [Fact]
    public async Task CheckAsync_NormalizesTwoComponentReleaseTag()
    {
        using var client = ClientFor("V1.0");
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");

        var update = await service.CheckAsync();

        Assert.False(update.IsUpdateAvailable);
        Assert.Equal("V1.0.0", update.LatestVersion);
    }

    [Fact]
    public async Task CheckAsync_DoesNotOfferSameVersionWithShortCurrentVersion()
    {
        using var client = ClientFor("V1.0.0");
        var service = new GitHubUpdateService(client, "V1.0", "owner", "repo");

        Assert.False((await service.CheckAsync()).IsUpdateAvailable);
    }

    [Theory]
    [InlineData("V2.0.0-2026.11.23", "V2.0.0-2026.11.24", true)]
    [InlineData("V2.0.0-2026.11.23", "V2.0.0-2026.11.23", false)]
    [InlineData("V2.0.0-2026.11.23", "V2.0.0-2026.11.22", false)]
    [InlineData("V2.0.0-2026.11.23", "V2.0.1-2026.11.22", true)]
    [InlineData("V2.0.1-2026.11.23", "V2.0.0-2026.11.24", false)]
    [InlineData("V2.0.0", "V2.0.0-2026.11.24", true)]
    [InlineData("V2.0.0-2026.11.23", "V2.0.0", false)]
    [InlineData("V1.9.0-2026.11.23", "V2.0.0", true)]
    public async Task CheckAsync_ComparesCoreVersionThenBuildDate(string current, string latest, bool isNewer)
    {
        using var client = ClientFor(latest);
        var service = new GitHubUpdateService(client, current, "owner", "repo");

        var update = await service.CheckAsync();

        Assert.Equal(isNewer, update.IsUpdateAvailable);
        Assert.Equal(current, update.CurrentVersion);
        Assert.Equal(latest, update.LatestVersion);
        Assert.Equal($"ADB-Mirror-Studio-Setup-{latest}-win-x64.exe", update.Installer?.FileName);
    }

    [Theory]
    [InlineData("V2.0.0-2026.11.23", "V2.0.0-2026.02.29")]
    [InlineData("V2.0.0-2026.11.23", "V2.0.0-2026.2.01")]
    [InlineData("V2.0.0-2026.11.23", "V2.0-2026.11.24")]
    [InlineData("V2.0.0-2026.11.23", "V2.0.0.0-2026.11.24")]
    [InlineData("V2.0.0-invalid", "V2.0.0-2026.11.24")]
    public async Task CheckAsync_RejectsInvalidFullVersion(string current, string latest)
    {
        using var client = ClientFor(latest);
        var service = new GitHubUpdateService(client, current, "owner", "repo");

        await Assert.ThrowsAsync<FormatException>(() => service.CheckAsync());
    }

    [Theory]
    [InlineData("V2.0.0")]
    [InlineData("V2.0.0-2026.11.22")]
    public async Task CheckAsync_RejectsDatedReleaseInstallerWithMissingOrDifferentDate(string installerVersion)
    {
        using var client = ClientFor("V2.0.0-2026.11.24", installerTag: installerVersion);
        var service = new GitHubUpdateService(client, "V2.0.0-2026.11.23", "owner", "repo");

        var update = await service.CheckAsync();

        Assert.True(update.IsUpdateAvailable);
        Assert.Null(update.Installer);
    }

    [Fact]
    public async Task CheckAsync_DoesNotOfferDirectInstallWithoutGitHubDigest()
    {
        using var client = ClientFor("V1.2.0", includeDigest: false);
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");

        var update = await service.CheckAsync();

        Assert.True(update.IsUpdateAvailable);
        Assert.Null(update.Installer);
        Assert.Equal("https://example.test/release", update.ReleaseUrl);
    }

    [Fact]
    public async Task CheckAsync_RejectsInstallerWhoseNameDoesNotMatchReleaseVersion()
    {
        using var client = ClientFor("V1.2.0", installerTag: "V1.1.0");
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");

        var update = await service.CheckAsync();

        Assert.True(update.IsUpdateAvailable);
        Assert.Null(update.Installer);
    }

    [Fact]
    public async Task DownloadInstallerAsync_VerifiesAndMovesCompletedPackage()
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        var sha256 = Convert.ToHexString(SHA256.HashData(payload));
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(payload.Length, sha256);
        var directory = NewTemporaryDirectory();
        try
        {
            var progress = new List<UpdateDownloadProgress>();
            var result = await service.DownloadInstallerAsync(
                update,
                directory,
                new Progress<UpdateDownloadProgress>(item => progress.Add(item)));

            Assert.Equal(payload, await File.ReadAllBytesAsync(result));
            Assert.False(File.Exists(result + ".download"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadInstallerAsync_DeletesPackageWhenHashDoesNotMatch()
    {
        var payload = Encoding.UTF8.GetBytes("tampered installer payload");
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(payload.Length, new string('0', 64));
        var directory = NewTemporaryDirectory();
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.DownloadInstallerAsync(update, directory));

            Assert.Empty(Directory.EnumerateFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DatedInstallerWithoutVersionMetadataIsRejectedDespiteMatchingHash()
    {
        var payload = Encoding.UTF8.GetBytes("payload without installer version metadata");
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        }));
        const string latest = "V2.0.0-2026.11.24";
        const string fileName = "ADB-Mirror-Studio-Setup-" + latest + "-win-x64.exe";
        var service = new GitHubUpdateService(client, "V2.0.0-2026.11.23", "owner", "repo");
        var package = new AppUpdatePackage(fileName, $"https://github.com/owner/repo/releases/download/{latest}/{fileName}",
            payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        var update = new AppUpdateInfo("V2.0.0-2026.11.23", latest, true, "https://example.test/release", package, null);
        var directory = NewTemporaryDirectory();
        try
        {
            var downloadError = await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadInstallerAsync(update, directory));
            Assert.Contains(latest, downloadError.Message);
            Assert.Empty(Directory.EnumerateFiles(directory));

            var path = Path.Combine(directory, fileName);
            await File.WriteAllBytesAsync(path, payload);
            var cacheError = await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadInstallerAsync(update, directory));
            Assert.Contains(latest, cacheError.Message);
            var launchError = await Assert.ThrowsAsync<InvalidDataException>(() => service.AcquireVerifiedInstallerAsync(update, path));
            Assert.Contains(latest, launchError.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadInstallerAsync_AcceptsPrefixedDigestAndReusesVerifiedCache()
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        var calls = 0;
        using var client = new HttpClient(new StubHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(payload.Length, "sha256:" + Convert.ToHexString(SHA256.HashData(payload)));
        var directory = NewTemporaryDirectory();
        try
        {
            var path = await service.DownloadInstallerAsync(update, directory);

            Assert.Equal(path, await service.DownloadInstallerAsync(update, directory));
            Assert.Equal(1, calls);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.PartialContent)]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.RequestedRangeNotSatisfiable)]
    public async Task DownloadInstallerAsync_ResumesAfterAnInterruptedResponse(HttpStatusCode retryStatus)
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        const int prefixSize = 8;
        var calls = 0;
        using var client = new HttpClient(new StubHandler(request =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.Null(request.Headers.Range);
                var prefix = new ByteArrayContent(payload[..prefixSize]);
                prefix.Headers.ContentLength = payload.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = prefix };
            }
            if (calls == 3)
            {
                Assert.Null(request.Headers.Range);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            }
            Assert.Equal($"bytes={prefixSize}-", request.Headers.Range?.ToString());
            if (retryStatus == HttpStatusCode.RequestedRangeNotSatisfiable)
                return new HttpResponseMessage(retryStatus);
            var content = new ByteArrayContent(retryStatus == HttpStatusCode.OK ? payload : payload[prefixSize..]);
            if (retryStatus == HttpStatusCode.PartialContent)
                content.Headers.ContentRange = new ContentRangeHeaderValue(prefixSize, payload.Length - 1, payload.Length);
            return new HttpResponseMessage(retryStatus) { Content = content };
        }));
        var update = UpdateFor(payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        var directory = NewTemporaryDirectory();
        try
        {
            var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
            await Assert.ThrowsAsync<IOException>(() => service.DownloadInstallerAsync(update, directory));
            var checkpoint = Assert.Single(Directory.GetFiles(directory));
            Assert.Equal(payload[..prefixSize], await File.ReadAllBytesAsync(checkpoint));

            var nextSession = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
            var result = await nextSession.DownloadInstallerAsync(update, directory);
            Assert.Equal(payload, await File.ReadAllBytesAsync(result));
            Assert.Equal(result, Assert.Single(Directory.GetFiles(directory)));
            Assert.Equal(retryStatus == HttpStatusCode.RequestedRangeNotSatisfiable ? 3 : 2, calls);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task DownloadInstallerAsync_CancelAfterProgressKeepsCheckpointButRejectsAnInvalidRange()
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        const int prefixSize = 8;
        var calls = 0;
        using var cancellation = new CancellationTokenSource();
        using var client = new HttpClient(new StubHandler(request =>
        {
            if (++calls == 1)
            {
                var content = new ByteArrayContent(payload[..prefixSize]);
                content.Headers.ContentLength = payload.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            Assert.Equal($"bytes={prefixSize}-", request.Headers.Range?.ToString());
            var suffix = new ByteArrayContent(payload[prefixSize..]);
            suffix.Headers.ContentRange = new ContentRangeHeaderValue(prefixSize - 1, payload.Length - 1, payload.Length);
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = suffix };
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        var directory = NewTemporaryDirectory();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DownloadInstallerAsync(
                update, directory, new InlineProgress(_ => cancellation.Cancel()), cancellation.Token));
            var path = Assert.Single(Directory.GetFiles(directory));
            Assert.Equal(prefixSize, new FileInfo(path).Length);
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadInstallerAsync(update, directory));
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task DownloadInstallerAsync_ConcurrentDownloadsDoNotDeleteEachOthersTemporaryFile()
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        var enteredRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = Interlocked.Increment(ref calls) == 1
                ? new StreamContent(new GatedStream(payload, enteredRead, releaseRead.Task))
                : new ByteArrayContent(payload)
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        var directory = NewTemporaryDirectory();
        var first = service.DownloadInstallerAsync(update, directory);
        try
        {
            await enteredRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = await service.DownloadInstallerAsync(update, directory);
            releaseRead.TrySetResult();

            Assert.Equal(second, await first);
            Assert.Equal(payload, await File.ReadAllBytesAsync(second));
            Assert.Single(Directory.EnumerateFiles(directory));
        }
        finally
        {
            releaseRead.TrySetResult();
            await first;
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadInstallerAsync_CancellationRemovesOnlyItsOwnTemporaryFile()
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        var enteredRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new GatedStream(payload, enteredRead, releaseRead.Task))
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        var directory = NewTemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        var download = service.DownloadInstallerAsync(update, directory, cancellationToken: cancellation.Token);
        try
        {
            await enteredRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var otherDownload = Path.Combine(directory, update.Installer!.FileName + ".download");
            await File.WriteAllTextAsync(otherDownload, "unrelated download");
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
            Assert.Equal([otherDownload], Directory.GetFiles(directory));
        }
        finally
        {
            releaseRead.TrySetResult();
            try { await download; } catch (OperationCanceledException) { }
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadInstallerAsync_TimesOutWhenTheResponseBodyStallsAndCleansThePartialFile()
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        var enteredRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new GatedStream(payload, enteredRead, releaseRead.Task))
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo", downloadIdleTimeout: TimeSpan.FromMilliseconds(300));
        var update = UpdateFor(payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        var directory = NewTemporaryDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var download = service.DownloadInstallerAsync(update, directory, cancellationToken: deadline.Token);
            await enteredRead.Task.WaitAsync(deadline.Token);
            await Assert.ThrowsAsync<TimeoutException>(() => download);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task DownloadInstallerAsync_PreCancelledRequestDoesNotTouchExistingFile()
    {
        using var client = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("Unexpected request")));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(32, new string('0', 64));
        var directory = NewTemporaryDirectory();
        var path = Path.Combine(directory, update.Installer!.FileName);
        try
        {
            await File.WriteAllTextAsync(path, "existing file");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.DownloadInstallerAsync(update, directory, cancellationToken: new CancellationToken(true)));

            Assert.Equal("existing file", await File.ReadAllTextAsync(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("https://example.test/installer.exe")]
    [InlineData("http://github.com/installer.exe")]
    [InlineData("https://github.com:444/installer.exe")]
    [InlineData("https://user:password@github.com/installer.exe")]
    public async Task DownloadInstallerAsync_RejectsUntrustedRedirect(string finalUrl)
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, finalUrl),
            Content = new ByteArrayContent(payload)
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var directory = NewTemporaryDirectory();
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadInstallerAsync(
                UpdateFor(payload.Length, Convert.ToHexString(SHA256.HashData(payload))), directory));

            Assert.Empty(Directory.EnumerateFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadInstallerAsync_RejectsWrongContentLengthBeforeReadingBody()
    {
        var enteredRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new GatedStream([1, 2, 3], enteredRead, Task.CompletedTask))
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var directory = NewTemporaryDirectory();
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.DownloadInstallerAsync(UpdateFor(2, new string('0', 64)), directory));

            Assert.False(enteredRead.Task.IsCompleted);
            Assert.Empty(Directory.EnumerateFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AcquireVerifiedInstallerAsync_RejectsTamperingAfterDownloadAndReleasesLock()
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        var directory = NewTemporaryDirectory();
        try
        {
            var path = await service.DownloadInstallerAsync(update, directory);
            payload[0] ^= 1;
            await File.WriteAllBytesAsync(path, payload);

            await Assert.ThrowsAsync<InvalidDataException>(() => service.AcquireVerifiedInstallerAsync(update, path));
            File.Delete(path);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AcquireVerifiedInstallerAsync_PreventsChangesUntilLeaseIsDisposed()
    {
        var payload = Encoding.UTF8.GetBytes("verified installer payload");
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        }));
        var service = new GitHubUpdateService(client, "V1.0.0", "owner", "repo");
        var update = UpdateFor(payload.Length, Convert.ToHexString(SHA256.HashData(payload)));
        var directory = NewTemporaryDirectory();
        try
        {
            var path = await service.DownloadInstallerAsync(update, directory);
            using (await service.AcquireVerifiedInstallerAsync(update, path))
            {
                Assert.Throws<IOException>(() => File.WriteAllText(path, "tamper"));
                if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => File.Delete(path));
                Assert.Equal(payload, await File.ReadAllBytesAsync(path));
            }

            await File.WriteAllTextAsync(path, "lease released");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static HttpClient ClientFor(
        string tag,
        bool includeDigest = true,
        string? installerTag = null,
        string incrementalName = "app-win-x64.zip",
        int incrementalSize = 654321)
    {
        installerTag ??= tag;
        var digestJson = includeDigest ? $"\"sha256:{new string('A', 64)}\"" : "null";
        return new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://example.test/release",
          "body": "notes",
          "assets": [
            {
              "name": "ADB-Mirror-Studio-Setup-{{installerTag}}-win-x64.exe",
              "browser_download_url": "https://github.com/owner/repo/releases/download/{{tag}}/installer.exe",
              "size": 123456,
              "digest": {{digestJson}},
              "state": "uploaded"
            },
            {
              "name": "{{incrementalName}}",
              "browser_download_url": "https://github.com/owner/repo/releases/download/{{tag}}/app.zip",
              "size": {{incrementalSize}},
              "digest": "sha256:{{new string('B', 64)}}",
              "state": "uploaded"
            }
          ]
        }
        """, Encoding.UTF8, "application/json")
        }));
    }

    private static AppUpdateInfo UpdateFor(long size, string sha256) => new(
        "V1.0.0",
        "V1.2.0",
        true,
        "https://github.com/owner/repo/releases/tag/V1.2.0",
        new AppUpdatePackage(
            "ADB-Mirror-Studio-Setup-V1.2.0-win-x64.exe",
            "https://github.com/owner/repo/releases/download/V1.2.0/installer.exe",
            size,
            sha256),
        "notes");

    private static string NewTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "AdbMirrorStudioTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(responseFactory(request));
    }

    private sealed class InlineProgress(Action<UpdateDownloadProgress> report) : IProgress<UpdateDownloadProgress>
    {
        public void Report(UpdateDownloadProgress value) => report(value);
    }

    private sealed class GatedStream(byte[] payload, TaskCompletionSource enteredRead, Task releaseRead) : MemoryStream(payload)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            enteredRead.TrySetResult();
            await releaseRead.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}
