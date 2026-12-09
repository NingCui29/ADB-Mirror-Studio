using System.Runtime.InteropServices;

namespace AdbMirrorStudio.App.Mirroring;

internal sealed class UhidMouseCapture : IDisposable
{
    private const uint WmInput = 0x00FF;
    private const uint RidInput = 0x10000003;
    private const uint RidevRemove = 1;
    private const int WheelDelta = 120;

    private readonly nint _window;
    private readonly SubclassProc _windowProc;
    private readonly Action<byte, int, int, int, int> _send;
    private bool _registered;
    private bool _clipped;
    private int _cursorHideCount;
    private byte _buttons;
    private int _wheelRemainder;
    private int _panRemainder;

    private UhidMouseCapture(nint window, Action<byte, int, int, int, int> send)
    {
        _window = window;
        _windowProc = OnWindowMessage;
        _send = send;
    }

    public static UhidMouseCapture? TryStart(nint window, Action<byte, int, int, int, int> send)
    {
        if (!GetCursorPos(out var position)) return null;
        var capture = new UhidMouseCapture(window, send);
        if (!SetWindowSubclass(window, capture._windowProc, 0, 0)) return null;
        var registration = new RawInputDevice { UsagePage = 1, Usage = 2, Window = window };
        capture._registered = RegisterRawInputDevices(in registration, 1, (uint)Marshal.SizeOf<RawInputDevice>());
        if (capture._registered)
        {
            // Keep the Windows pointer at the click position while raw relative motion stays available.
            var bounds = new Rect { Left = position.X, Top = position.Y, Right = position.X + 1, Bottom = position.Y + 1 };
            capture._clipped = ClipCursor(in bounds);
            if (capture._clipped)
            {
                int visibility;
                do
                {
                    visibility = ShowCursor(false);
                    capture._cursorHideCount++;
                } while (visibility >= 0);
                return capture;
            }
        }
        capture.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (_clipped)
        {
            ClipCursor(nint.Zero);
            _clipped = false;
        }
        while (_cursorHideCount > 0)
        {
            ShowCursor(true);
            _cursorHideCount--;
        }
        if (_registered)
        {
            var registration = new RawInputDevice { UsagePage = 1, Usage = 2, Flags = RidevRemove };
            RegisterRawInputDevices(in registration, 1, (uint)Marshal.SizeOf<RawInputDevice>());
            _registered = false;
        }
        RemoveWindowSubclass(_window, _windowProc, 0);
        if (_buttons == 0) return;
        _buttons = 0;
        _send(0, 0, 0, 0, 0);
    }

    private unsafe nint OnWindowMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == WmInput && _registered)
        {
            RawInput input = default;
            uint size = (uint)sizeof(RawInput);
            uint read = GetRawInputData(lParam, RidInput, &input, ref size, (uint)sizeof(RawInputHeader));
            if (read == (uint)sizeof(RawInput) && input.Header.Type == 0) Forward(input.Mouse);
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void Forward(RawMouse mouse)
    {
        byte previous = _buttons;
        for (int i = 0; i < 5; i++)
        {
            if ((mouse.ButtonFlags & (1 << (i * 2))) != 0) _buttons |= (byte)(1 << i);
            if ((mouse.ButtonFlags & (2 << (i * 2))) != 0) _buttons &= (byte)~(1 << i);
        }
        if ((mouse.ButtonFlags & 0x0400) != 0) _wheelRemainder += mouse.ButtonData;
        if ((mouse.ButtonFlags & 0x0800) != 0) _panRemainder += mouse.ButtonData;
        int wheel = _wheelRemainder / WheelDelta;
        int pan = _panRemainder / WheelDelta;
        _wheelRemainder %= WheelDelta;
        _panRemainder %= WheelDelta;
        bool relative = (mouse.Flags & 1) == 0;
        int x = relative ? mouse.X : 0;
        int y = relative ? mouse.Y : 0;
        if (x != 0 || y != 0 || wheel != 0 || pan != 0 || _buttons != previous)
            _send(_buttons, x, y, wheel, pan);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage, Usage;
        public uint Flags;
        public nint Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type, Size;
        public nint Device;
        public nuint WParam;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort Flags;
        [FieldOffset(4)] public ushort ButtonFlags;
        [FieldOffset(6)] public short ButtonData;
        [FieldOffset(12)] public int X;
        [FieldOffset(16)] public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInput { public RawInputHeader Header; public RawMouse Mouse; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private delegate nint SubclassProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")]
    private static extern bool RegisterRawInputDevices(in RawInputDevice device, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern unsafe uint GetRawInputData(nint input, uint command, RawInput* data, ref uint size, uint headerSize);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]
    private static extern bool ClipCursor(in Rect rect);
    [DllImport("user32.dll")]
    private static extern bool ClipCursor(nint rect);
    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool show);
}
