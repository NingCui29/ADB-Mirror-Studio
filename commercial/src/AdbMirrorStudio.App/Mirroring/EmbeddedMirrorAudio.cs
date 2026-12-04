using System.Buffers.Binary;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using AdbMirrorStudio.Infrastructure.Scrcpy;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

namespace AdbMirrorStudio.App.Mirroring;

internal sealed class EmbeddedMirrorAudio : IDisposable
{
    // scrcpy's raw stream is stereo, 48 kHz, signed 16-bit PCM.
    private const int BytesPerSecond = 48000 * 2 * 2;
    private readonly Channel<MediaStreamSample> _samples = Channel.CreateBounded<MediaStreamSample>(
        new BoundedChannelOptions(12) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });
    private readonly MediaStreamSource _source;
    private readonly MediaPlayer _player;

    public EmbeddedMirrorAudio(bool selected)
    {
        _source = new MediaStreamSource(new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(48000, 2, 16)))
        {
            IsLive = true, BufferTime = TimeSpan.FromMilliseconds(45), CanSeek = false
        };
        _source.Starting += Starting;
        _source.SampleRequested += SampleRequested;
        _player = new MediaPlayer { IsMuted = !selected, RealTimePlayback = true };
        _player.CommandManager.IsEnabled = false;
        _player.Source = MediaSource.CreateFromMediaStreamSource(_source);
    }

    public void SetSelected(bool selected) => _player.IsMuted = !selected;

    public async Task RunAsync(EmbeddedMirrorConnection connection, CancellationToken token)
    {
        var stream = await connection.OpenPcmStreamAsync(token);
        if (stream is null) return;
        _player.Play();
        var header = new byte[12];
        long bytePosition = 0;
        while (!token.IsCancellationRequested)
        {
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8));
            if (length is <= 0 or > BytesPerSecond || length % 4 != 0)
                throw new InvalidDataException("设备音频帧长度无效。");
            byte[] data = GC.AllocateUninitializedArray<byte>(length);
            await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
            var sample = MediaStreamSample.CreateFromBuffer(data.AsBuffer(), TimeSpan.FromSeconds(bytePosition / (double)BytesPerSecond));
            sample.Duration = TimeSpan.FromSeconds(length / (double)BytesPerSecond);
            _samples.Writer.TryWrite(sample);
            bytePosition += length;
        }
    }

    private static void Starting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args) =>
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

    public void Dispose()
    {
        _samples.Writer.TryComplete();
        _source.Starting -= Starting;
        _source.SampleRequested -= SampleRequested;
        _player.Dispose();
    }
}
