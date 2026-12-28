using System.Buffers.Binary;

namespace FfbWheel.Wheel;

/// <summary>
/// Input report 1 of the FR-TEC FR-Force: seven 16-bit axes (X, Y, Z, Rx, Ry, Rz, slider),
/// one hat byte and 24 button bits. <see cref="Input.InputProcessor"/> decides what each axis means.
/// </summary>
public sealed record WheelInputReport
{
    public const byte Id = 1;
    public const int Length = 19;
    public const int AxisCount = 7;

    public required byte[] Raw { get; init; }

    /// <summary>Axis value; 0 = X, 1 = Y, 2 = Z, 3 = Rx, 4 = Ry, 5 = Rz, 6 = slider.
    /// X and Y are -32768 .. 32767, the others 0 .. 65535 (as in the HID descriptor).</summary>
    public int Axis(int index)
    {
        var bytes = Raw.AsSpan(1 + index * 2);
        return index <= 1
            ? BinaryPrimitives.ReadInt16LittleEndian(bytes)
            : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }

    /// <summary>-1 = centered, 0 = up, then clockwise in 45° steps. The wheel sends 1 .. 8 and 0 for centered.</summary>
    public int Hat => Raw[15] is >= 1 and <= 8 ? Raw[15] - 1 : -1;

    public uint Buttons => (uint)(Raw[16] | (Raw[17] << 8) | (Raw[18] << 16));

    /// <summary>The same report with another value for one axis.</summary>
    public WheelInputReport WithAxis(int index, int value)
    {
        var raw = (byte[])Raw.Clone();
        var bytes = raw.AsSpan(1 + index * 2);
        if (index <= 1)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes, (short)Math.Clamp(value, short.MinValue, short.MaxValue));
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)Math.Clamp(value, 0, ushort.MaxValue));
        }

        return this with { Raw = raw };
    }

    public string ToHex() => Convert.ToHexString(Raw);

    /// <summary>Returns null for anything but a complete input report.</summary>
    public static WheelInputReport? Parse(ReadOnlySpan<byte> packet) =>
        packet.Length >= Length && packet[0] == Id
            ? new WheelInputReport { Raw = packet[..Length].ToArray() }
            : null;
}
