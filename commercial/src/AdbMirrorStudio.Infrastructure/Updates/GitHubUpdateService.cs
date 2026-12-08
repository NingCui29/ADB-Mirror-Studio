using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using AdbMirrorStudio.Application.Updates;
using AdbMirrorStudio.Infrastructure.Serialization;

namespace AdbMirrorStudio.Infrastructure.Updates;

public sealed class GitHubUpdateService(
    HttpClient httpClient,
    string currentVersion,
    string owner,
    string repository,
    TimeSpan? downloadIdleTimeout = null,
    bool allowIncrementalUpdates = false) : IUpdateService
{
    private const long MaximumInstallerSize = 1024L * 1024 * 1024;
    private const string BuildDateFormat = "yyyy.MM.dd";

    public async Task<AppUpdateInfo> CheckAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://api.github.com/repos/{owner}/{repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("ADB-Mirror-Studio-UpdateChecker/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        GitHubRelease release;
        try
        {
            using var response = await httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            release = await response.Content.ReadFromJsonAsync(
                    AdbMirrorStudioJsonContext.Default.GitHubRelease,
                    timeout.Token)
                .ConfigureAwait(false) ?? throw new InvalidOperationException("GitHub 返回了空的版本信息。");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("连接 GitHub 检查更新超时。");
        }

        var current = ParseVersion(currentVersion);
        var latest = ParseVersion(release.TagName);
        var assets = release.Assets ?? [];
        var asset = assets.FirstOrDefault(item =>
            IsTrustedInstallerAsset(item) && IsInstallerName(item.Name, latest));
        var installer = asset is null ? null : CreateInstallerPackage(asset);
        var isUpdateAvailable = latest.Core > current.Core
            || (latest.Core == current.Core && Nullable.Compare(latest.BuildDate, current.BuildDate) > 0);
        var incremental = allowIncrementalUpdates && isUpdateAvailable && installer is not null
            && current.BuildDate.HasValue && latest.BuildDate.HasValue
            ? assets.FirstOrDefault(item => IsTrustedInstallerAsset(item) && item.Size < installer.Size
                && IsInstallerName(item.Name, latest, current))
            : null;

        return new AppUpdateInfo(
            current.DisplayTag,
            latest.DisplayTag,
            isUpdateAvailable,
            release.HtmlUrl,
            installer,
            release.Body)
        {
            IncrementalInstaller = incremental is null ? null : CreateInstallerPackage(incremental)
        };
    }

    public async Task<string> DownloadInstallerAsync(
        AppUpdateInfo update,
        string destinationDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        cancellationToken.ThrowIfCancellationRequested();
        if (!update.IsUpdateAvailable)
        {
            throw new InvalidOperationException("当前没有可安装的新版本。");
        }

        var installer = update.Installer
            ?? throw new InvalidOperationException("新版本未提供可验证的 Windows x64 安装包。");
        var expectedVersion = ParseVersion(update.LatestVersion);
        var baseVersion = ParseVersion(update.CurrentVersion);
        ValidateInstallerPackage(installer, expectedVersion);
        if (update.IncrementalInstaller is { } incremental)
        {
            ValidateInstallerPackage(incremental, expectedVersion, baseVersion);
            try
            {
                return await DownloadPackageAsync(incremental, expectedVersion, destinationDirectory, progress, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidDataException
                || exception is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone })
            {
                progress?.Report(new UpdateDownloadProgress(0, installer.Size));
            }
        }
        return await DownloadPackageAsync(installer, expectedVersion, destinationDirectory, progress, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<string> DownloadPackageAsync(
        AppUpdatePackage installer,
        ReleaseVersion expectedVersion,
        string destinationDirectory,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destinationDirectory);

        var destinationPath = Path.GetFullPath(Path.Combine(destinationDirectory, installer.FileName));
        var normalizedDirectory = Path.GetFullPath(destinationDirectory)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!destinationPath.StartsWith(normalizedDirectory, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("安装包文件名不安全。");
        }

        if (File.Exists(destinationPath))
        {
            if (new FileInfo(destinationPath).Length == installer.Size
                && await HasExpectedHashAsync(destinationPath, installer.Sha256, cancellationToken).ConfigureAwait(false))
            {
                ValidateInstallerVersion(destinationPath, expectedVersion);
                progress?.Report(new UpdateDownloadProgress(installer.Size, installer.Size));
                cancellationToken.ThrowIfCancellationRequested();
                return destinationPath;
            }
        }

        _ = TryNormalizeSha256(installer.Sha256, out var digest);
        var checkpoint = $"{destinationPath}.{digest}.download";
        using var checkpointLock = TryLockCheckpoint(checkpoint + ".lock");
        var temporaryPath = checkpointLock is null ? destinationPath + $".{Guid.NewGuid():N}.download" : checkpoint;
        try
        {
            await using (var target = new FileStream(temporaryPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (target.Length > installer.Size) target.SetLength(0);
                if (target.Length < installer.Size)
                    await TransferPackageAsync(installer, target, progress, cancellationToken).ConfigureAwait(false);
                target.Position = 0;
                if (!await HasExpectedHashAsync(target, installer.Sha256, cancellationToken).ConfigureAwait(false))
                    throw new InvalidDataException("安装包 SHA256 校验失败，文件已删除。");
            }
            ValidateInstallerVersion(temporaryPath, expectedVersion);

            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(destinationPath)
                || new FileInfo(destinationPath).Length != installer.Size
                || !await HasExpectedHashAsync(destinationPath, installer.Sha256, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, destinationPath, overwrite: true);
            }
            else DeletePartial(temporaryPath);
            progress?.Report(new UpdateDownloadProgress(installer.Size, installer.Size));
            return destinationPath;
        }
        catch (Exception failure)
        {
            var discard = checkpointLock is null || failure is InvalidDataException
                || failure is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone };
            DeletePartial(temporaryPath, emptyOnly: !discard);
            throw;
        }
    }

    private async Task TransferPackageAsync(
        AppUpdatePackage installer,
        FileStream target,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var idleTimeout = downloadIdleTimeout ?? TimeSpan.FromSeconds(30);
        using var network = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var offset = target.Length;
            using var response = await RequestPackageAsync(installer, offset, idleTimeout, network).ConfigureAwait(false);
            if (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                using var restart = await RequestPackageAsync(installer, 0, idleTimeout, network).ConfigureAwait(false);
                await WritePackageResponseAsync(restart, installer, target, 0, progress, idleTimeout, network, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            await WritePackageResponseAsync(response, installer, target, offset, progress, idleTimeout, network, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException failure) when (!cancellationToken.IsCancellationRequested && network.IsCancellationRequested)
        {
            throw new TimeoutException("下载安装包超时，连接未继续传输数据。请重试。", failure);
        }
    }

    private async Task<HttpResponseMessage> RequestPackageAsync(
        AppUpdatePackage installer, long offset, TimeSpan idleTimeout, CancellationTokenSource network)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, installer.DownloadUrl);
        request.Headers.UserAgent.ParseAdd("ADB-Mirror-Studio-Updater/1.0");
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        network.CancelAfter(idleTimeout);
        var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, network.Token)
            .ConfigureAwait(false);
        network.CancelAfter(Timeout.InfiniteTimeSpan);
        if (IsTrustedDownloadUrl(response.RequestMessage?.RequestUri?.AbsoluteUri ?? installer.DownloadUrl))
            return response;
        response.Dispose();
        throw new InvalidDataException("安装包重定向到了不受信任的来源。");
    }

    private static async Task WritePackageResponseAsync(
        HttpResponseMessage response, AppUpdatePackage installer, FileStream target, long offset,
        IProgress<UpdateDownloadProgress>? progress, TimeSpan idleTimeout,
        CancellationTokenSource network, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        if (response.StatusCode == HttpStatusCode.OK)
        {
            offset = 0;
            if (headers.ContentRange is not null)
                throw new InvalidDataException("完整安装包响应包含意外的字节范围。");
        }
        else if (response.StatusCode != HttpStatusCode.PartialContent || offset == 0
            || headers.ContentRange is not { Unit: "bytes" } range
            || range.From != offset || range.To != installer.Size - 1 || range.Length != installer.Size)
        {
            throw new InvalidDataException("安装包续传范围与请求不一致。");
        }
        if (headers.ContentEncoding.Any(encoding => !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
            || headers.ContentLength is { } contentLength && contentLength != installer.Size - offset)
        {
            throw new InvalidDataException("安装包响应大小或编码与 GitHub 元数据不一致。");
        }

        network.CancelAfter(idleTimeout);
        await using var source = await response.Content.ReadAsStreamAsync(network.Token).ConfigureAwait(false);
        network.CancelAfter(Timeout.InfiniteTimeSpan);
        target.SetLength(offset);
        target.Position = offset;
        if (offset > 0) progress?.Report(new UpdateDownloadProgress(offset, installer.Size));
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            while (true)
            {
                network.CancelAfter(idleTimeout);
                var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), network.Token).ConfigureAwait(false);
                network.CancelAfter(Timeout.InfiniteTimeSpan);
                if (read == 0) break;
                if (read > installer.Size - target.Position)
                    throw new InvalidDataException("安装包大小与 GitHub 元数据不一致。");
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                progress?.Report(new UpdateDownloadProgress(target.Position, installer.Size));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        if (target.Length != installer.Size)
            throw new IOException("安装包下载中断，请继续下载。");
    }

    private static FileStream? TryLockCheckpoint(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) is 11 or 32 or 33)
        {
            // A concurrent caller may finish using its own temporary file.
            return null;
        }
    }

    private static void DeletePartial(string path, bool emptyOnly = false)
    {
        try
        {
            var file = new FileInfo(path);
            if (!emptyOnly || file.Exists && file.Length == 0) file.Delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    public async Task<IDisposable> AcquireVerifiedInstallerAsync(
        AppUpdateInfo update,
        string installerPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        cancellationToken.ThrowIfCancellationRequested();
        var installer = update.Installer
            ?? throw new InvalidOperationException("新版本未提供可验证的 Windows x64 安装包。");
        var expectedVersion = ParseVersion(update.LatestVersion);
        var fileName = Path.GetFileName(installerPath);
        var incremental = update.IncrementalInstaller;
        var isIncremental = incremental is not null && fileName.Equals(incremental.FileName, StringComparison.OrdinalIgnoreCase);
        if (isIncremental) installer = incremental!;
        ValidateInstallerPackage(installer, expectedVersion, isIncremental ? ParseVersion(update.CurrentVersion) : null);
        if (!update.IsUpdateAvailable || !fileName.Equals(installer.FileName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("待启动安装包与目标版本不一致。");
        }

        var stream = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (stream.Length != installer.Size
                || !await HasExpectedHashAsync(stream, installer.Sha256, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("安装包启动前校验失败，请重新下载。");
            }
            ValidateInstallerVersion(installerPath, expectedVersion);
            cancellationToken.ThrowIfCancellationRequested();
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static bool IsTrustedInstallerAsset(GitHubAsset asset) =>
        string.Equals(asset.State, "uploaded", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrEmpty(asset.Name)
        && asset.Size is > 0 and <= MaximumInstallerSize
        && TryNormalizeSha256(asset.Digest, out _)
        && IsTrustedDownloadUrl(asset.BrowserDownloadUrl);

    private static AppUpdatePackage CreateInstallerPackage(GitHubAsset asset)
    {
        _ = TryNormalizeSha256(asset.Digest, out var sha256);
        return new AppUpdatePackage(asset.Name, asset.BrowserDownloadUrl, asset.Size, sha256!);
    }

    private static void ValidateInstallerPackage(AppUpdatePackage installer, ReleaseVersion version, ReleaseVersion? baseVersion = null)
    {
        if (Path.GetFileName(installer.FileName) != installer.FileName
            || !IsInstallerName(installer.FileName, version, baseVersion)
            || installer.Size is <= 0 or > MaximumInstallerSize
            || !TryNormalizeSha256(installer.Sha256, out _)
            || !IsTrustedDownloadUrl(installer.DownloadUrl))
        {
            throw new InvalidOperationException("安装包元数据无效或来源不受信任。");
        }
    }

    private static bool IsTrustedDownloadUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    private static bool TryNormalizeSha256(string? value, out string? sha256)
    {
        sha256 = value?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
            ? value[7..]
            : value;
        if (sha256?.Length != 64 || sha256.Any(character => !Uri.IsHexDigit(character)))
        {
            sha256 = null;
            return false;
        }
        sha256 = sha256.ToUpperInvariant();
        return true;
    }

    private static async Task<bool> HasExpectedHashAsync(
        string path,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await HasExpectedHashAsync(stream, expectedSha256, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> HasExpectedHashAsync(
        Stream stream,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        if (!TryNormalizeSha256(expectedSha256, out var normalizedHash)) return false;
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).Equals(normalizedHash, StringComparison.OrdinalIgnoreCase);
    }

    private static ReleaseVersion ParseVersion(string? value)
    {
        var parts = value?.Trim().TrimStart('v', 'V').Split('-', 2);
        if (parts is null || !Version.TryParse(parts[0], out var version))
        {
            throw new FormatException($"无法识别版本号：{value}");
        }

        DateOnly? buildDate = null;
        if (parts.Length == 2)
        {
            if (version.Build < 0 || version.Revision >= 0
                || !DateOnly.TryParseExact(parts[1], BuildDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                throw new FormatException($"完整版本号必须包含三段数字和有效的 {BuildDateFormat} 日期：{value}");
            }
            buildDate = date;
        }

        return new ReleaseVersion(new Version(version.Major, version.Minor, Math.Max(0, version.Build)), buildDate);
    }

    private static bool IsInstallerName(string fileName, ReleaseVersion version, ReleaseVersion? baseVersion = null) =>
        fileName.Equals(baseVersion is { } from
            ? $"ADB-Mirror-Studio-Update-{from.DisplayTag}-to-{version.DisplayTag}-win-x64.exe"
            : $"ADB-Mirror-Studio-Setup-{version.DisplayTag}-win-x64.exe", StringComparison.OrdinalIgnoreCase);

    private static void ValidateInstallerVersion(string path, ReleaseVersion expected)
    {
        if (!expected.BuildDate.HasValue) return;

        var actual = FileVersionInfo.GetVersionInfo(path);
        if (!string.Equals(actual.ProductVersion, expected.DisplayTag, StringComparison.Ordinal)
            || !string.Equals(actual.FileVersion, $"{expected.Core}.0", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"安装包的完整版本与目标版本 {expected.DisplayTag} 不一致。");
        }
    }

    private readonly record struct ReleaseVersion(Version Core, DateOnly? BuildDate)
    {
        public string CoreTag => $"V{Core}";
        public string DisplayTag => BuildDate is { } date
            ? $"{CoreTag}-{date.ToString(BuildDateFormat, CultureInfo.InvariantCulture)}"
            : CoreTag;
    }
}

internal sealed record GitHubRelease(
    [property: JsonPropertyName("tag_name")] string TagName,
    [property: JsonPropertyName("html_url")] string HtmlUrl,
    [property: JsonPropertyName("body")] string? Body,
    [property: JsonPropertyName("assets")] IReadOnlyList<GitHubAsset> Assets);

internal sealed record GitHubAsset(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("browser_download_url")] string BrowserDownloadUrl,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("digest")] string? Digest,
    [property: JsonPropertyName("state")] string State);
