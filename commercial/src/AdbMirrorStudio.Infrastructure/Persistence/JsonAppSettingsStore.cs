using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.Json;
using AdbMirrorStudio.Application.Settings;
using AdbMirrorStudio.Domain.Settings;
using AdbMirrorStudio.Infrastructure.Serialization;

namespace AdbMirrorStudio.Infrastructure.Persistence;

public sealed class JsonAppSettingsStore(string filePath) : IAppSettingsStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = Gates.GetOrAdd(Path.GetFullPath(filePath), _ => new SemaphoreSlim(1, 1));
    private readonly string _filePath = Path.GetFullPath(filePath);

    public string? LastLoadWarning { get; private set; }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LastLoadWarning = null;
        try
        {
            if (!File.Exists(_filePath)) return AppSettings.Default;
            return await WithLockAsync(() => ReadLockedAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LastLoadWarning = "设置文件暂时不可读取，本次已使用默认设置；请检查文件权限或是否被其他程序占用。";
            return AppSettings.Default;
        }
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return WithLockAsync(async () =>
        {
            await WriteLockedAsync(settings, cancellationToken).ConfigureAwait(false);
            return settings;
        }, cancellationToken);
    }

    public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        return WithLockAsync(async () =>
        {
            var current = await ReadLockedAsync(cancellationToken).ConfigureAwait(false);
            var updated = update(current);
            if (updated != current) await WriteLockedAsync(updated, cancellationToken).ConfigureAwait(false);
            return updated;
        }, cancellationToken);
    }

    private async Task<T> WithLockAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var fileLock = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
            return await operation().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<AppSettings> ReadLockedAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath)) return AppSettings.Default;
        try
        {
            await using var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            return await JsonSerializer.DeserializeAsync(stream, AdbMirrorStudioJsonContext.Default.AppSettings,
                cancellationToken).ConfigureAwait(false) ?? AppSettings.Default;
        }
        catch (JsonException)
        {
            // A failed backup must also prevent transactional writes from replacing the corrupt original.
            var suffix = Guid.NewGuid().ToString("N")[..6];
            var backupPath = _filePath + $".corrupt-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}-{suffix}.bak";
            File.Move(_filePath, backupPath, overwrite: false);
            LastLoadWarning = "设置文件读取失败（内容损坏），本次已使用默认设置；原文件已另存为备份，可在数据目录中恢复。";
            return AppSettings.Default;
        }
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(_filePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33
                && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task WriteLockedAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var temporaryPath = _filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(
                        stream,
                        settings,
                        AdbMirrorStudioJsonContext.Default.AppSettings,
                        cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(_filePath))
            {
                File.Replace(temporaryPath, _filePath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temporaryPath, _filePath);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Preserve the primary save result when a scanner briefly locks the temporary file.
            }
        }
    }
}
