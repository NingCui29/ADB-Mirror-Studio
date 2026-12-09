using System.Buffers.Binary;
using System.Text;

namespace AdbMirrorStudio.Infrastructure.Scrcpy;

internal static class UhidControl
{
    private const ushort KeyboardId = 1;
    private const ushort MouseId = 2;

    private static ReadOnlySpan<byte> KeyboardDescriptor =>
    [
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, // Keyboard, report 1
        0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01,
        0x75, 0x01, 0x95, 0x08, 0x81, 0x02, // Eight modifier bits
        0x75, 0x08, 0x95, 0x01, 0x81, 0x01, // Reserved byte
        0x19, 0x00, 0x29, 0xA4, 0x15, 0x00, 0x26, 0xA4, 0x00,
        0x75, 0x08, 0x95, 0x06, 0x81, 0x00, 0xC0, // Six simultaneous keys
        0x05, 0x0C, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x02, // Consumer controls, report 2
        0x19, 0x00, 0x2A, 0x24, 0x02, 0x15, 0x00, 0x26, 0x24, 0x02,
        0x75, 0x10, 0x95, 0x01, 0x81, 0x00, 0xC0 // One 16-bit usage, or zero on release
    ];

    private static ReadOnlySpan<byte> MouseDescriptor =>
    [
        0x05, 0x01, 0x09, 0x02, 0xA1, 0x01, 0x09, 0x01, 0xA1, 0x00, // Mouse and pointer
        0x05, 0x09, 0x19, 0x01, 0x29, 0x05, 0x15, 0x00, 0x25, 0x01,
        0x75, 0x01, 0x95, 0x05, 0x81, 0x02, 0x75, 0x03, 0x95, 0x01, 0x81, 0x01, // Five button bits
        0x05, 0x01, 0x09, 0x30, 0x09, 0x31, 0x16, 0x01, 0x80, 0x26, 0xFF, 0x7F,
        0x75, 0x10, 0x95, 0x02, 0x81, 0x06, // Signed relative X and Y
        0x09, 0x38, 0x15, 0x81, 0x25, 0x7F, 0x75, 0x08, 0x95, 0x01, 0x81, 0x06, // Wheel
        0x05, 0x0C, 0x0A, 0x38, 0x02, 0x81, 0x06, 0xC0, 0xC0 // Horizontal wheel (AC Pan)
    ];

    public static byte[] CreateDevices() =>
        [.. Create(KeyboardId, "Mirror Studio Keyboard", KeyboardDescriptor), .. Create(MouseId, "Mirror Studio Mouse", MouseDescriptor)];

    public static byte[] DestroyDevices()
    {
        // Two UHID_DESTROY messages on the same control stream.
        byte[] message = [14, 0, 0, 14, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(1), KeyboardId);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), MouseId);
        return message;
    }

    public static byte[] Keyboard(byte modifiers, ReadOnlySpan<byte> keys)
    {
        var message = new byte[14];
        WriteInputHeader(message, KeyboardId, 9);
        message[5] = 1;
        message[6] = modifiers;
        if (keys.Length > 6) message.AsSpan(8).Fill(1); // HID ErrorRollOver
        else keys.CopyTo(message.AsSpan(8));
        return message;
    }

    public static byte[] ConsumerKey(ushort usage)
    {
        // Keep the press and release together on the control stream.
        var message = new byte[16];
        WriteInputHeader(message, KeyboardId, 3);
        message[5] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(6), usage);
        WriteInputHeader(message.AsSpan(8), KeyboardId, 3);
        message[13] = 2;
        return message;
    }

    public static byte[] Mouse(byte buttons, int x, int y, int wheel, int pan)
    {
        var message = new byte[12];
        WriteInputHeader(message, MouseId, 7);
        message[5] = buttons;
        BinaryPrimitives.WriteInt16LittleEndian(message.AsSpan(6), (short)Math.Clamp(x, -32767, 32767));
        BinaryPrimitives.WriteInt16LittleEndian(message.AsSpan(8), (short)Math.Clamp(y, -32767, 32767));
        message[10] = unchecked((byte)Math.Clamp(wheel, -127, 127));
        message[11] = unchecked((byte)Math.Clamp(pan, -127, 127));
        return message;
    }

    private static byte[] Create(ushort id, string name, ReadOnlySpan<byte> descriptor)
    {
        int nameLength = Encoding.ASCII.GetByteCount(name);
        var message = new byte[10 + nameLength + descriptor.Length];
        message[0] = 12; // scrcpy UHID_CREATE
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(1), id);
        message[7] = (byte)nameLength;
        Encoding.ASCII.GetBytes(name, message.AsSpan(8));
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(8 + nameLength), (ushort)descriptor.Length);
        descriptor.CopyTo(message.AsSpan(10 + nameLength));
        return message;
    }

    private static void WriteInputHeader(Span<byte> message, ushort id, ushort length)
    {
        message[0] = 13; // scrcpy UHID_INPUT
        BinaryPrimitives.WriteUInt16BigEndian(message[1..], id);
        BinaryPrimitives.WriteUInt16BigEndian(message[3..], length);
    }
}
