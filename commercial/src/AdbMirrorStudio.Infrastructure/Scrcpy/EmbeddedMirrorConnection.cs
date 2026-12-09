using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using AdbMirrorStudio.Application.Commands;
using AdbMirrorStudio.Domain.Mirroring;
using AdbMirrorStudio.Infrastructure.Processes;

namespace AdbMirrorStudio.Infrastructure.Scrcpy;

public sealed class EmbeddedMirrorConnection : IAsyncDisposable
{
    private const string ServerVersion = "4.1";
    private const ulong SessionFlag = 1UL << 63;
    private const ulong ConfigFlag = 1UL << 62;
    private const ulong KeyFrameFlag = 1UL << 61;
    private const int MaxPacketSize = 16 * 1024 * 1024;
    private readonly string _adbPath;
    private readonly string _serial;
    private readonly string _remoteServer;
    private readonly ProcessCommandRunner _runner = new();
    private readonly byte[] _header = new byte[12];
    private readonly SemaphoreSlim _controlLock = new(1);
    private Process? _server;
    private TcpClient? _video;
    private TcpClient? _audio;
    private TcpClient? _control;
    private Task? _controlDrain;
    private int _port;
    private bool _pushed;
    private volatile bool _uhidControlFailed;

    public bool UhidControlFailed => _uhidControlFailed;
    public bool UsesUhid { get; private set; }

    private EmbeddedMirrorConnection(string toolsDirectory, string serial, string id)
    {
        _adbPath = Path.Combine(toolsDirectory, "adb.exe");
        _serial = serial;
        _remoteServer = $"/data/local/tmp/mirror-studio-{id}.jar";
    }

    public static async Task<EmbeddedMirrorConnection> ConnectAsync(
        string toolsDirectory, string serial, MirrorProfile profile, bool useUhid, CancellationToken cancellationToken)
    {
        string id = RandomNumberGenerator.GetInt32(int.MaxValue).ToString("x8", CultureInfo.InvariantCulture);
        var connection = new EmbeddedMirrorConnection(toolsDirectory, serial, id);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await connection.ConnectCoreAsync(toolsDirectory, id, profile, useUhid, timeout.Token).ConfigureAwait(false);
            return connection;
        }
        catch (Exception exception)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            if (connection.UhidControlFailed)
                throw new IOException("设备无法启用 UHID 键鼠。请在镜像工具栏切回触控模式后重试。", exception);
            if (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                throw new TimeoutException("等待设备的 scrcpy 视频连接超时。", exception);
            throw;
        }
    }

    private async Task ConnectCoreAsync(string toolsDirectory, string id, MirrorProfile profile, bool useUhid, CancellationToken token)
    {
        var localServer = Path.Combine(toolsDirectory, "scrcpy-server");
        if (!File.Exists(localServer)) throw new FileNotFoundException("未找到内嵌镜像的 scrcpy-server。", localServer);

        _pushed = true;
        await RunAdbAsync(token, "push", localServer, _remoteServer).ConfigureAwait(false);
        string port = await RunAdbAsync(token, "forward", "tcp:0", $"localabstract:scrcpy_{id}").ConfigureAwait(false);
        if (!int.TryParse(port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _port) || _port is <= 0 or > 65535)
            throw new IOException("ADB 未返回有效的镜像转发端口。");

        var start = new ProcessStartInfo(_adbPath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        string[] args =
        [
            "-s", _serial, "shell", $"CLASSPATH={_remoteServer}", "app_process", "/", "com.genymobile.scrcpy.Server",
            ServerVersion, $"scid={id}", "tunnel_forward=true", "send_device_meta=false",
            $"audio={profile.AudioEnabled.ToString().ToLowerInvariant()}", "audio_codec=raw",
            "video_codec=h264", $"control={(!profile.ReadOnly).ToString().ToLowerInvariant()}",
            "clipboard_autosync=false", "cleanup=false",
            FormattableString.Invariant($"max_size={profile.MaxSize}"), FormattableString.Invariant($"max_fps={profile.MaxFps}"),
            FormattableString.Invariant($"video_bit_rate={profile.VideoBitRateMbps * 1000000}")
        ];
        foreach (string arg in args) start.ArgumentList.Add(arg);
        _server = Process.Start(start) ?? throw new IOException("无法启动设备镜像服务。");
        _server.BeginOutputReadLine();
        var serverError = new StringBuilder();
        _server.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            if (e.Data.Contains(".UhidManager.open(", StringComparison.Ordinal)
                || e.Data.Contains(".UhidManager.writeInput(", StringComparison.Ordinal))
                _uhidControlFailed = true;
            lock (serverError)
            {
                if (serverError.Length < 2000) serverError.AppendLine(e.Data);
            }
        };
        _server.BeginErrorReadLine();

        var handshake = new byte[4];
        while (_video is null)
        {
            token.ThrowIfCancellationRequested();
            if (_server.HasExited)
            {
                _server.WaitForExit();
                lock (serverError)
                    throw new IOException($"设备镜像服务启动失败（退出码 {_server.ExitCode}）。{serverError}");
            }
            var attempt = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            try
            {
                await attempt.ConnectAsync(IPAddress.Loopback, _port, token).ConfigureAwait(false);
                await attempt.GetStream().ReadExactlyAsync(handshake.AsMemory(0, 1), token).ConfigureAwait(false);
                if (handshake[0] != 0) throw new InvalidDataException("scrcpy 视频握手数据无效。");
                _video = attempt;
            }
            catch (Exception error) when (error is IOException or SocketException)
            {
                await Task.Delay(150, token).ConfigureAwait(false);
            }
            finally
            {
                if (_video != attempt) attempt.Dispose();
            }
        }
        if (profile.AudioEnabled)
        {
            _audio = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            await _audio.ConnectAsync(IPAddress.Loopback, _port, token).ConfigureAwait(false);
        }
        if (!profile.ReadOnly)
        {
            _control = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            await _control.ConnectAsync(IPAddress.Loopback, _port, token).ConfigureAwait(false);
            _controlDrain = DrainControlAsync(_control.GetStream());
        }
        await _video.GetStream().ReadExactlyAsync(handshake, token).ConfigureAwait(false);
        if (!handshake.AsSpan().SequenceEqual("h264"u8))
            throw new InvalidDataException("设备未返回 H.264 视频流。");
        if (useUhid && !profile.ReadOnly)
            await SetUhidModeAsync(true, token).ConfigureAwait(false);
    }

    public async Task<Stream?> OpenPcmStreamAsync(CancellationToken token)
    {
        if (_audio is null) return null;
        var stream = _audio.GetStream();
        var codec = new byte[4];
        await stream.ReadExactlyAsync(codec, token).ConfigureAwait(false);
        // A zero codec denotes unavailable Android audio capture. Video remains usable.
        if (BinaryPrimitives.ReadUInt32BigEndian(codec) == 0) return null;
        if (!codec.AsSpan().SequenceEqual("\0raw"u8)) throw new InvalidDataException("设备未返回 PCM 音频。");
        return stream;
    }

    public async ValueTask<EmbeddedMirrorPacket> ReadAsync(CancellationToken token)
    {
        var stream = _video!.GetStream();
        await stream.ReadExactlyAsync(_header, token).ConfigureAwait(false);
        ulong flags = BinaryPrimitives.ReadUInt64BigEndian(_header);
        if ((flags & SessionFlag) != 0)
        {
            int width = BinaryPrimitives.ReadInt32BigEndian(_header.AsSpan(4));
            int height = BinaryPrimitives.ReadInt32BigEndian(_header.AsSpan(8));
            if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue)
                throw new InvalidDataException("镜像画面尺寸无效。");
            return new EmbeddedMirrorPacket(width, height);
        }
        int length = BinaryPrimitives.ReadInt32BigEndian(_header.AsSpan(8));
        if (length is <= 0 or > MaxPacketSize) throw new InvalidDataException("镜像视频帧长度无效。");
        byte[] data = GC.AllocateUninitializedArray<byte>(length);
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return new EmbeddedMirrorPacket(Data: data, Timestamp: (long)(flags & (KeyFrameFlag - 1)),
            IsConfig: (flags & ConfigFlag) != 0, IsKeyFrame: (flags & KeyFrameFlag) != 0);
    }

    public Task TouchAsync(byte action, int x, int y, int width, int height, CancellationToken token)
    {
        var message = new byte[32];
        message[0] = 2;
        message[1] = action;
        BinaryPrimitives.WriteInt64BigEndian(message.AsSpan(2), -2); // scrcpy generic finger
        WritePosition(message.AsSpan(10), x, y, width, height);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(22), action is 1 or 3 ? (ushort)0 : ushort.MaxValue);
        return SendAsync(message, token);
    }

    public Task ScrollAsync(int x, int y, int width, int height, int delta, CancellationToken token)
    {
        var message = new byte[21];
        message[0] = 3;
        WritePosition(message.AsSpan(1), x, y, width, height);
        BinaryPrimitives.WriteInt16BigEndian(message.AsSpan(15), (short)Math.Clamp(delta * 2048 / 120, short.MinValue, short.MaxValue));
        return SendAsync(message, token);
    }

    private static void WritePosition(Span<byte> message, int x, int y, int width, int height)
    {
        BinaryPrimitives.WriteInt32BigEndian(message, x);
        BinaryPrimitives.WriteInt32BigEndian(message[4..], y);
        BinaryPrimitives.WriteUInt16BigEndian(message[8..], (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(message[10..], (ushort)height);
    }

    public Task KeyAsync(int keyCode, bool pressed, int metaState, CancellationToken token)
    {
        var message = new byte[14];
        message[1] = pressed ? (byte)0 : (byte)1;
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(2), keyCode);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(10), metaState);
        return SendAsync(message, token);
    }

    public Task TextAsync(string text, CancellationToken token)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        if (byteCount is < 1 or > 300) throw new ArgumentOutOfRangeException(nameof(text));
        var message = new byte[5 + byteCount];
        message[0] = 1;
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(1), byteCount);
        Encoding.UTF8.GetBytes(text, message.AsSpan(5));
        return SendAsync(message, token);
    }

    public Task ResetVideoAsync(CancellationToken token) => SendAsync([17], token);

    public async Task<bool> SetUhidModeAsync(bool enabled, CancellationToken token)
    {
        if (_control is null) return false;
        if (UsesUhid == enabled) return true;
        if (enabled)
        {
            // Avoid closing scrcpy's control stream when the device has no writable UHID endpoint.
            var probe = await ExecuteAdbAsync(token, "shell", "test", "-w", "/dev/uhid").ConfigureAwait(false);
            if (probe.ExitCode != 0 || probe.TimedOut) return false;
        }
        await SendAsync(enabled ? UhidControl.CreateDevices() : UhidControl.DestroyDevices(), token).ConfigureAwait(false);
        UsesUhid = enabled;
        return true;
    }

    public Task UhidKeyboardAsync(byte modifiers, byte[] keys, CancellationToken token) =>
        SendAsync(UhidControl.Keyboard(modifiers, keys), token);

    public Task UhidConsumerKeyAsync(ushort usage, CancellationToken token) =>
        SendAsync(UhidControl.ConsumerKey(usage), token);

    public Task UhidMouseAsync(byte buttons, int x, int y, int wheel, int pan, CancellationToken token) =>
        SendAsync(UhidControl.Mouse(buttons, x, y, wheel, pan), token);

    private async Task SendAsync(byte[] message, CancellationToken token)
    {
        if (_control is not { } control) return;
        await _controlLock.WaitAsync(token).ConfigureAwait(false);
        try { await control.GetStream().WriteAsync(message, token).ConfigureAwait(false); }
        finally { _controlLock.Release(); }
    }

    private static async Task DrainControlAsync(Stream stream)
    {
        try { await stream.CopyToAsync(Stream.Null).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private async Task<string> RunAdbAsync(CancellationToken token, params string[] args)
    {
        var result = await ExecuteAdbAsync(token, args).ConfigureAwait(false);
        if (result.ExitCode != 0 || result.TimedOut)
            throw new IOException($"ADB 镜像操作失败。{result.StandardError.Trim()}");
        return result.StandardOutput;
    }

    private Task<CommandResult> ExecuteAdbAsync(CancellationToken token, params string[] args) =>
        _runner.RunAsync(new CommandRequest(_adbPath, ["-s", _serial, ..args], Timeout: TimeSpan.FromSeconds(4)), token);

    public async ValueTask DisposeAsync()
    {
        _video?.Dispose();
        _audio?.Dispose();
        _control?.Dispose();
        if (_controlDrain is not null) await _controlDrain.ConfigureAwait(false);
        if (_server is { } server)
        {
            try { await server.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(600)).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                try { server.Kill(); }
                catch (InvalidOperationException) { }
            }
            finally { server.Dispose(); }
        }
        if (_port > 0) await CleanupAsync("forward", "--remove", $"tcp:{_port}").ConfigureAwait(false);
        if (_pushed) await CleanupAsync("shell", "rm", "-f", _remoteServer).ConfigureAwait(false);
    }

    private async Task CleanupAsync(params string[] args)
    {
        try { await RunAdbAsync(CancellationToken.None, args).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception) { }
    }
}

public readonly record struct EmbeddedMirrorPacket(
    int Width = 0, int Height = 0, byte[]? Data = null, long Timestamp = 0, bool IsConfig = false, bool IsKeyFrame = false);
