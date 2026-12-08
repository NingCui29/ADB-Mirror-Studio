using AdbMirrorStudio.Domain.Mirroring;
using AdbMirrorStudio.Infrastructure.Scrcpy;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AdbMirrorStudio.App.Mirroring;

internal sealed class EmbeddedMirrorPlayback(string serial)
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _recordingLock = new();
    private EmbeddedMirrorConnection? _connection;
    private EmbeddedMirrorAudio? _audio;
    private Task? _audioTask;
    private bool _audioSelected;
    private VideoPlayback? _video;
    private MirrorRecording? _recording;
    private byte[]? _configuration;
    private Task? _run;
    private bool _stopping;

    public string Serial { get; } = serial;
    public (int Width, int Height) Size => _video is { } video ? (video.Width, video.Height) : default;
    public SoftwareBitmapSource? Source => Ready ? _video?.Source : null;
    public bool Ready { get; private set; }
    public bool ReadOnly { get; private set; }
    public bool Ended { get; private set; }
    public bool IsRecording { get { lock (_recordingLock) return _recording is not null; } }
    public string? Error { get; private set; }
    public string? Notice { get; private set; }
    public event Action<EmbeddedMirrorPlayback>? Changed;
    public event Action<string, string, DateTimeOffset, string?>? RecordingFinished;

    public void Start(MirrorProfile profile)
    {
        ReadOnly = profile.ReadOnly;
        _run = RunAsync(profile, _lifetime.Token);
    }

    public void SetAudioSelected(bool selected)
    {
        if (_audioSelected == selected) return;
        _audioSelected = selected;
        _audio?.SetSelected(selected);
    }

    private async Task RunAsync(MirrorProfile profile, CancellationToken token)
    {
        try
        {
            _connection = await EmbeddedMirrorConnection.ConnectAsync(
                Path.Combine(AppContext.BaseDirectory, "Tools"), Serial, profile, token);
            if (profile.AudioEnabled) _audioTask = PlayAudioAsync(_connection, token);
            while (!token.IsCancellationRequested)
            {
                var packet = !Ready
                    ? await ReadStartupPacketAsync(_connection, token)
                    : await _connection.ReadAsync(token);
                if (packet.Width != 0)
                {
                    var current = _video;
                    if (current is not null && current.Width == packet.Width && current.Height == packet.Height) continue;
                    if (current is not null)
                    {
                        FinishRecording("画面方向已改变，已保存本次录像。");
                    }
                    _configuration = null;
                    Ready = false;
                    _video = new VideoPlayback(packet.Width, packet.Height);
                    current?.Dispose();
                    Changed?.Invoke(this);
                    continue;
                }
                if (packet.IsConfig)
                {
                    lock (_recordingLock) _configuration = packet.Data;
                    continue;
                }
                if (_video is not { } video || packet.Data is not { } data) continue;
                WriteRecording(video, packet);
                var sample = packet.IsKeyFrame && _configuration is { } prefix ? Join(prefix, data) : data;
                if (await video.PushAsync(sample, packet.Timestamp, packet.IsKeyFrame, token) && !Ready)
                {
                    Ready = true;
                    Changed?.Invoke(this);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Error ??= error is EndOfStreamException ? "设备视频连接已结束。" : error.Message;
        }
        finally
        {
            Ready = false;
            Ended = true;
            FinishRecording();
            var video = _video;
            _video = null;
            Changed?.Invoke(this);
            video?.Dispose();
            if (_connection is not null) await _connection.DisposeAsync();
            if (_audioTask is not null) await _audioTask;
            _connection = null;
            _lifetime.Dispose();
        }
    }

    private async Task PlayAudioAsync(EmbeddedMirrorConnection connection, CancellationToken token)
    {
        try
        {
            _audio = new EmbeddedMirrorAudio(_audioSelected);
            await _audio.RunAsync(connection, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!Ended) CrashLog.Write(error);
        }
        finally
        {
            _audio?.Dispose();
            _audio = null;
        }
    }

    private static async Task<EmbeddedMirrorPacket> ReadStartupPacketAsync(
        EmbeddedMirrorConnection connection, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try { return await connection.ReadAsync(timeout.Token); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("设备未能及时输出镜像画面。", error);
        }
    }

    private async Task FailAsync(string error)
    {
        Error = string.IsNullOrWhiteSpace(error) ? "Windows 无法解码镜像画面。" : error;
        await _lifetime.CancelAsync();
    }

    private static byte[] Join(byte[] prefix, byte[] data)
    {
        var sample = GC.AllocateUninitializedArray<byte>(prefix.Length + data.Length);
        prefix.CopyTo(sample, 0);
        data.CopyTo(sample, prefix.Length);
        return sample;
    }

    public void StartRecording(string path)
    {
        lock (_recordingLock)
        {
            if (!Ready || _recording is not null) return;
            _recording = new MirrorRecording(path);
        }
        Notice = "正在等待录像首帧…";
        Changed?.Invoke(this);
        if (_connection is { } connection) _ = SendAsync(connection.ResetVideoAsync);
    }

    public void FinishRecording(string? reason = null, string? failure = null)
    {
        lock (_recordingLock)
        {
            if (_recording is not { } recording) return;
            _recording = null;
            try { recording.Dispose(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failure ??= error.Message;
            }
            if (!recording.HasFrames) failure ??= "设备未输出可保存的画面。";
            Notice = failure is null ? reason ?? $"录像已保存 · {Path.GetFileName(recording.Path)}"
                : $"保存录像失败。{failure}";
            RecordingFinished?.Invoke(Serial, recording.Path, recording.StartedAt, failure);
        }
        Changed?.Invoke(this);
    }

    private void WriteRecording(VideoPlayback video, EmbeddedMirrorPacket packet)
    {
        lock (_recordingLock)
        {
            if (_recording is not { } recording || _configuration is not { } config) return;
            try
            {
                var waiting = !recording.HasFrames;
                recording.Write(config, packet, video.Width, video.Height);
                if (waiting && recording.HasFrames)
                {
                    Notice = $"录制中 · {Path.GetFileName(recording.Path)}";
                    Changed?.Invoke(this);
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                FinishRecording(failure: error.Message);
            }
        }
    }

    public Task TouchAsync(byte action, int x, int y) =>
        SendAsync((connection, token) => connection.TouchAsync(action, x, y, Size.Width, Size.Height, token));
    public Task ScrollAsync(int x, int y, int delta) =>
        SendAsync((connection, token) => connection.ScrollAsync(x, y, Size.Width, Size.Height, delta, token));
    public Task KeyAsync(int key, bool down, int meta = 0) =>
        SendAsync((connection, token) => connection.KeyAsync(key, down, meta, token));
    public Task TextAsync(string text) => SendAsync((connection, token) => connection.TextAsync(text, token));

    private Task SendAsync(Func<CancellationToken, Task> send) => SendAsync((_, token) => send(token));
    private async Task SendAsync(Func<EmbeddedMirrorConnection, CancellationToken, Task> send)
    {
        if (!Ready || _connection is not { } connection || _stopping) return;
        try { await send(connection, _lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            await FailAsync(error.Message);
        }
    }

    public async Task StopAsync()
    {
        if (!_stopping && !Ended)
        {
            _stopping = true;
            await _lifetime.CancelAsync();
        }
        if (_run is not null) await _run;
    }

    private sealed class VideoPlayback(int width, int height) : IDisposable
    {
        private readonly H264MirrorDecoder _decoder = new();
        private bool _waitingForKeyFrame = true;

        public int Width { get; } = width;
        public int Height { get; } = height;
        public SoftwareBitmapSource Source { get; } = new();

        public async ValueTask<bool> PushAsync(byte[] data, long timestamp, bool key, CancellationToken token)
        {
            if (_waitingForKeyFrame && !key) return false;
            _waitingForKeyFrame = false;
            using var bitmap = await Task.Run(() => _decoder.Decode(data, timestamp), token);
            if (bitmap is null) return false;
            token.ThrowIfCancellationRequested();

            // Present each decoded frame immediately. A static screen may never send
            // the next sample that a clocked media player would wait for.
            await Source.SetBitmapAsync(bitmap);
            return true;
        }

        public void Dispose() => _decoder.Dispose();
    }
}
