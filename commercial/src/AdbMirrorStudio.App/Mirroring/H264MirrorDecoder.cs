using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace AdbMirrorStudio.App.Mirroring;

// Owns the FFmpeg decoder and its reusable input and output buffers for one video stream.
internal sealed unsafe class H264MirrorDecoder : IDisposable
{
    private const string AvCodec = @"Tools\avcodec-62.dll";
    private const string AvUtil = @"Tools\avutil-60.dll";
    private const DllImportSearchPath LibrarySearchPath =
        DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.UseDllDirectoryForDependencies;
    private const int Again = -11;
    private const int Yuv420P = 0;
    private const int YuvJ420P = 12;

    private nint _codec;
    private nint _packet;
    private nint _frame;
    private byte[]? _nv12;
    private SoftwareBitmap? _bitmap;

    public H264MirrorDecoder()
    {
        try
        {
            nint h264 = avcodec_find_decoder_by_name("h264");
            if (h264 == 0) throw new InvalidOperationException("未找到 H.264 解码器。");
            _codec = avcodec_alloc_context3(h264);
            _packet = av_packet_alloc();
            _frame = av_frame_alloc();
            if (_codec == 0 || _packet == 0 || _frame == 0) throw new OutOfMemoryException();

            // Frame threading adds latency proportional to the number of threads. Slice
            // threading can decode slices concurrently without buffering additional frames.
            Check(av_opt_set(_codec, "thread_type", "slice", 0));
            Check(av_opt_set(_codec, "threads", "2", 0));
            Check(avcodec_open2(_codec, h264, 0));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public SoftwareBitmap? Decode(byte[] data, long timestamp)
    {
        Check(av_new_packet(_packet, data.Length));
        try
        {
            var packet = (Packet*)_packet;
            packet->PresentationTimestamp = timestamp;
            data.AsSpan().CopyTo(new Span<byte>(packet->Data, data.Length));
            Check(avcodec_send_packet(_codec, _packet));
        }
        finally
        {
            av_packet_unref(_packet);
        }

        bool decoded = false;
        while (true)
        {
            int result = avcodec_receive_frame(_codec, _frame);
            if (result == Again) break;
            Check(result);
            CopyFrame((Frame*)_frame);
            decoded = true;
        }

        return decoded
            ? SoftwareBitmap.Convert(_bitmap!, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
            : null;
    }

    private void CopyFrame(Frame* frame)
    {
        int width = frame->Width;
        int height = frame->Height;
        if (frame->Format is not (Yuv420P or YuvJ420P) || width <= 0 || height <= 0 || ((width | height) & 1) != 0)
            throw new InvalidDataException("设备输出了不支持的 H.264 画面格式。");

        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap?.Dispose();
            _bitmap = new SoftwareBitmap(BitmapPixelFormat.Nv12, width, height);
            _nv12 = GC.AllocateUninitializedArray<byte>(checked(width * height * 3 / 2));
        }

        var pixels = _nv12.AsSpan();
        bool fullRange = frame->Format == YuvJ420P;
        for (int row = 0; row < height; row++)
        {
            var source = new ReadOnlySpan<byte>(frame->Luma + row * frame->Strides[0], width);
            var destination = pixels.Slice(row * width, width);
            if (!fullRange) source.CopyTo(destination);
            else
                for (int column = 0; column < width; column++)
                    destination[column] = ToLimitedRange(source[column], 219);
        }

        var chroma = pixels[(width * height)..];
        for (int row = 0; row < height / 2; row++)
        {
            var u = frame->ChromaU + row * frame->Strides[1];
            var v = frame->ChromaV + row * frame->Strides[2];
            var destination = chroma.Slice(row * width, width);
            for (int column = 0; column < width / 2; column++)
            {
                destination[2 * column] = fullRange ? ToLimitedRange(u[column], 224) : u[column];
                destination[2 * column + 1] = fullRange ? ToLimitedRange(v[column], 224) : v[column];
            }
        }

        _bitmap.CopyFromBuffer(_nv12.AsBuffer());
    }

    private static byte ToLimitedRange(byte value, int range) => (byte)(16 + (value * range + 127) / 255);

    private static void Check(int result)
    {
        if (result < 0) throw new InvalidDataException($"H.264 视频解码失败（FFmpeg {result}）。");
    }

    public void Dispose()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        _nv12 = null;
        if (_frame != 0) av_frame_free(ref _frame);
        if (_packet != 0) av_packet_free(ref _packet);
        if (_codec != 0) avcodec_free_context(ref _codec);
    }

    // Leading fields of AVPacket and AVFrame in the bundled libavcodec 62 / libavutil 60.
    [StructLayout(LayoutKind.Sequential)]
    private struct Packet
    {
        public nint Buffer;
        public long PresentationTimestamp;
        public long DecodeTimestamp;
        public byte* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public byte* Luma;
        public byte* ChromaU;
        public byte* ChromaV;
        private fixed long _otherPlanes[5];
        public fixed int Strides[8];
        public nint ExtendedData;
        public int Width;
        public int Height;
        public int SampleCount;
        public int Format;
    }

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint avcodec_find_decoder_by_name([MarshalAs(UnmanagedType.LPStr)] string name);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint avcodec_alloc_context3(nint codec);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern int avcodec_open2(nint context, nint codec, nint options);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern void avcodec_free_context(ref nint context);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint av_packet_alloc();

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern int av_new_packet(nint packet, int size);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern void av_packet_unref(nint packet);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern void av_packet_free(ref nint packet);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern int avcodec_send_packet(nint context, nint packet);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvCodec, CallingConvention = CallingConvention.Cdecl)]
    private static extern int avcodec_receive_frame(nint context, nint frame);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvUtil, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint av_frame_alloc();

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvUtil, CallingConvention = CallingConvention.Cdecl)]
    private static extern void av_frame_free(ref nint frame);

    [DefaultDllImportSearchPaths(LibrarySearchPath)]
    [DllImport(AvUtil, CallingConvention = CallingConvention.Cdecl)]
    private static extern int av_opt_set(nint context, [MarshalAs(UnmanagedType.LPStr)] string option,
        [MarshalAs(UnmanagedType.LPStr)] string value, int flags);
}
