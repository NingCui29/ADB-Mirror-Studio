using System.Buffers.Binary;
using System.Text;
using AdbMirrorStudio.Infrastructure.Scrcpy;

namespace AdbMirrorStudio.App.Mirroring;

// Matroska stream with one AVC track. Unknown-sized segments and clusters allow
// the same encoded frames to be written without buffering or re-encoding video.
internal sealed class MirrorRecording(string path) : IDisposable
{
    private Stream? _stream;
    private long _startMs;
    private long _clusterMs;
    public string Path { get; } = path;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    public bool HasFrames { get; private set; }

    public void Write(byte[] configuration, EmbeddedMirrorPacket packet, int width, int height)
    {
        long timestamp = packet.Timestamp / 1000;
        if (_stream is null)
        {
            if (!packet.IsKeyFrame) return;
            byte[] codec = AvcConfiguration(configuration);
            _stream = new BufferedStream(File.Create(Path), 128 * 1024);
            WriteHeaders(_stream, codec, width, height);
            _startMs = timestamp;
            _clusterMs = -1;
        }

        long elapsed = Math.Max(0, timestamp - _startMs);
        if (packet.IsKeyFrame || _clusterMs < 0 || elapsed - _clusterMs > short.MaxValue)
        {
            WriteUnknownSize(_stream, 0x1F43B675); // Cluster
            WriteNumber(_stream, 0xE7, (ulong)elapsed);
            _clusterMs = elapsed;
        }

        var units = NalUnits(packet.Data!);
        int payload = units.Sum(unit => 4 + unit.Length);
        if (payload == 0) return;
        WriteId(_stream, 0xA3); // SimpleBlock
        WriteSize(_stream, payload + 4);
        Span<byte> header = stackalloc byte[4];
        header[0] = 0x81; // Track 1
        BinaryPrimitives.WriteInt16BigEndian(header[1..], (short)Math.Clamp(elapsed - _clusterMs, short.MinValue, short.MaxValue));
        header[3] = packet.IsKeyFrame ? (byte)0x80 : (byte)0;
        _stream.Write(header);
        Span<byte> length = stackalloc byte[4];
        foreach (var unit in units)
        {
            BinaryPrimitives.WriteInt32BigEndian(length, unit.Length);
            _stream.Write(length);
            _stream.Write(unit.Span);
        }
        HasFrames = true;
    }

    private static byte[] AvcConfiguration(byte[] bytes)
    {
        var units = NalUnits(bytes);
        var sps = units.FirstOrDefault(unit => (unit.Span[0] & 31) == 7);
        var pps = units.FirstOrDefault(unit => (unit.Span[0] & 31) == 8);
        if (sps.Length < 4 || pps.IsEmpty || sps.Length > ushort.MaxValue || pps.Length > ushort.MaxValue)
            throw new InvalidDataException("录像缺少有效的 H.264 参数。");
        using var config = new MemoryStream();
        config.Write([1, sps.Span[1], sps.Span[2], sps.Span[3], 0xff, 0xe1]);
        WriteParameter(config, sps);
        config.WriteByte(1);
        WriteParameter(config, pps);
        return config.ToArray();
    }

    private static void WriteParameter(Stream stream, ReadOnlyMemory<byte> unit)
    {
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)unit.Length);
        stream.Write(length);
        stream.Write(unit.Span);
    }

    private static List<ReadOnlyMemory<byte>> NalUnits(byte[] bytes)
    {
        var units = new List<ReadOnlyMemory<byte>>();
        int start = -1, zeros = 0;
        for (int index = 0; index < bytes.Length; ++index)
        {
            if (bytes[index] == 0)
            {
                ++zeros;
                continue;
            }
            if (bytes[index] == 1 && zeros >= 2)
            {
                int end = index - zeros;
                if (start >= 0 && end > start) units.Add(bytes.AsMemory(start, end - start));
                start = index + 1;
            }
            zeros = 0;
        }
        int last = bytes.Length - zeros;
        if (start >= 0 && last > start) units.Add(bytes.AsMemory(start, last - start));
        return units;
    }

    private static void WriteHeaders(Stream stream, byte[] configuration, int width, int height)
    {
        WriteMaster(stream, 0x1A45DFA3, header =>
        {
            WriteNumber(header, 0x4286, 1);
            WriteNumber(header, 0x42F7, 1);
            WriteNumber(header, 0x42F2, 4);
            WriteNumber(header, 0x42F3, 8);
            WriteText(header, 0x4282, "matroska");
            WriteNumber(header, 0x4287, 4);
            WriteNumber(header, 0x4285, 2);
        });
        WriteUnknownSize(stream, 0x18538067); // Segment
        WriteMaster(stream, 0x1549A966, info =>
        {
            WriteNumber(info, 0x2AD7B1, 1000000);
            WriteText(info, 0x4D80, "Mirror Studio");
            WriteText(info, 0x5741, "Mirror Studio");
        });
        WriteMaster(stream, 0x1654AE6B, tracks => WriteMaster(tracks, 0xAE, track =>
        {
            WriteNumber(track, 0xD7, 1);
            WriteNumber(track, 0x73C5, 1);
            WriteNumber(track, 0x83, 1);
            WriteNumber(track, 0x9C, 0);
            WriteText(track, 0x86, "V_MPEG4/ISO/AVC");
            WriteElement(track, 0x63A2, configuration);
            WriteMaster(track, 0xE0, video =>
            {
                WriteNumber(video, 0xB0, (ulong)width);
                WriteNumber(video, 0xBA, (ulong)height);
            });
        }));
    }

    private static void WriteMaster(Stream stream, uint id, Action<Stream> build)
    {
        using var data = new MemoryStream();
        build(data);
        WriteElement(stream, id, data.GetBuffer().AsSpan(0, (int)data.Length));
    }

    private static void WriteText(Stream stream, uint id, string text) => WriteElement(stream, id, Encoding.UTF8.GetBytes(text));

    private static void WriteNumber(Stream stream, uint id, ulong number)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, number);
        int start = 0;
        while (start < bytes.Length - 1 && bytes[start] == 0) ++start;
        WriteElement(stream, id, bytes[start..]);
    }

    private static void WriteElement(Stream stream, uint id, ReadOnlySpan<byte> bytes)
    {
        WriteId(stream, id);
        WriteSize(stream, bytes.Length);
        stream.Write(bytes);
    }

    private static void WriteUnknownSize(Stream stream, uint id)
    {
        WriteId(stream, id);
        stream.WriteByte(0xff);
    }

    private static void WriteId(Stream stream, uint id)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
        int start = 0;
        while (bytes[start] == 0) ++start;
        stream.Write(bytes[start..]);
    }

    private static void WriteSize(Stream stream, int size)
    {
        int width = 1;
        while (size >= (1L << (7 * width)) - 1) ++width;
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, (uint)size | (1UL << (7 * width)));
        stream.Write(bytes[^width..]);
    }

    public void Dispose() => _stream?.Dispose();
}
