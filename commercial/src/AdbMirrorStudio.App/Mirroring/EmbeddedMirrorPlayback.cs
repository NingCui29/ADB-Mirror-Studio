using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using AdbMirrorStudio.Domain.Mirroring;
using AdbMirrorStudio.Infrastructure.Scrcpy;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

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
    public MediaPlayer? Player => _video?.Player;
    public bool Ready { get; private set; }
    public bool Ended { get; private set; }
    public bool IsRecording { get { lock (_recordingLock) return _recording is not null; } }
    public string? Error { get; private set; }
    public string? Notice { get; private set; }
    public event Action<EmbeddedMirrorPlayback>? Changed;
    public event Action<string, string>? RecordingSaved;

    public void Start(MirrorProfile profile) => _run = RunAsync(profile, _lifetime.Token);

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
                // The loop stays on the UI dispatcher. Network reads are asynchronous,
                // and the MediaStreamSource consumes compressed frames on its own thread.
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
                    var next = new VideoPlayback(packet.Width, packet.Height, profile.MaxFps);
                    var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                    next.Player.MediaFailed += (player, error) => dispatcher.TryEnqueue(() =>
                    {
                        if (_video?.Player == player && !Ended) _ = FailAsync(error.ErrorMessage);
                    });
                    _video = next;
                    Changed?.Invoke(this);
                    current?.Dispose();
                    next.Player.Play();
                    continue;
                }
                if (packet.IsConfig)
                {
                    lock (_recordingLock) _configuration = packet.Data;
                    continue;
                }
                if (_video is not { } video || packet.Data is not { } data) continue;
                WriteRecording(video, packet);
                if (!Ready && packet.IsKeyFrame)
                {
                    Ready = true;
                    Changed?.Invoke(this);
                }
                var sample = packet.IsKeyFrame && _configuration is { } prefix ? Join(prefix, data) : data;
                video.Push(sample, packet.Timestamp, packet.IsKeyFrame);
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

    public void FinishRecording(string? reason = null)
    {
        lock (_recordingLock)
        {
            if (_recording is not { } recording) return;
            _recording = null;
            try
            {
                recording.Dispose();
                Notice = recording.HasFrames ? reason ?? $"录像已保存 · {Path.GetFileName(recording.Path)}" : "录像结束，设备未输出可保存的画面。";
                if (recording.HasFrames) RecordingSaved?.Invoke(Serial, recording.Path);
            }
            catch (IOException error) { Notice = $"保存录像失败。{error.Message}"; }
        }
        Changed?.Invoke(this);
    }

    private void WriteRecording(VideoPlayback video, EmbeddedMirrorPacket packet)
    {
        lock (_recordingLock)
        {
            if (_recording is not { } recording || _configuration is not { } config) return;
            try { recording.Write(config, packet, video.Width, video.Height); }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                FinishRecording();
                Notice = $"录像已停止。{error.Message}";
                Changed?.Invoke(this);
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

    private sealed class VideoPlayback : IDisposable
    {
        private readonly Channel<MediaStreamSample> _samples = Channel.CreateBounded<MediaStreamSample>(8);
        private readonly MediaStreamSource _source;
        private long? _firstTimestamp;
        private bool _waitingForKeyFrame = true;
        private long _lastTicks = -1;
        private readonly TimeSpan _frameDuration;

        public int Width { get; }
        public int Height { get; }
        public MediaPlayer Player { get; }

        public VideoPlayback(int width, int height, int fps)
        {
            Width = width;
            Height = height;
            _frameDuration = TimeSpan.FromSeconds(1.0 / Math.Max(1, fps));
            var properties = VideoEncodingProperties.CreateH264();
            properties.Width = (uint)width;
            properties.Height = (uint)height;
            _source = new MediaStreamSource(new VideoStreamDescriptor(properties))
            {
                BufferTime = TimeSpan.Zero, IsLive = true, CanSeek = false
            };
            _source.Starting += Starting;
            _source.SampleRequested += SampleRequested;
            Player = new MediaPlayer { RealTimePlayback = true, AutoPlay = false };
            Player.CommandManager.IsEnabled = false;
            Player.Source = MediaSource.CreateFromMediaStreamSource(_source);
        }

        private void Starting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args) =>
            args.Request.SetActualStartPosition(TimeSpan.Zero);

        private async void SampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            var request = args.Request;
            var deferral = request.GetDeferral();
            try { request.Sample = await _samples.Reader.ReadAsync(); }
            catch (ChannelClosedException) { }
            catch (Exception error) { CrashLog.Write(error); }
            finally { deferral.Complete(); }
        }

        public void Push(byte[] data, long timestamp, bool key)
        {
            if (_waitingForKeyFrame && !key) return;
            _firstTimestamp ??= timestamp;
            long ticks = Math.Max(_lastTicks + 1, (timestamp - _firstTimestamp.Value) * 10);
            var sample = MediaStreamSample.CreateFromBuffer(data.AsBuffer(), TimeSpan.FromTicks(ticks));
            sample.Duration = _frameDuration;
            sample.KeyFrame = key;
            sample.Discontinuous = _waitingForKeyFrame;
            if (_samples.Writer.TryWrite(sample))
            {
                _lastTicks = ticks;
                _waitingForKeyFrame = false;
            }
            else
            {
                while (_samples.Reader.TryRead(out _)) { }
                _waitingForKeyFrame = true;
            }
        }

        public void Dispose()
        {
            _samples.Writer.TryComplete();
            _source.Starting -= Starting;
            _source.SampleRequested -= SampleRequested;
            Player.Dispose();
        }
    }
}
