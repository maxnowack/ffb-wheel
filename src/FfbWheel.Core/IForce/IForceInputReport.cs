namespace FfbWheel.IForce;

/// <summary>
/// Raw position report as the wheel sends it. Which byte means what differs
/// between I-Force models, so the report keeps the raw values and
/// <see cref="Input.InputProcessor"/> decides how to read them (configurable).
/// </summary>
public sealed record IForceInputReport
{
    /// <summary>0x01 = joystick layout, 0x03 = wheel layout.</summary>
    public required byte ReportId { get; init; }

    /// <summary>The payload after the report id.</summary>
    public required byte[] Payload { get; init; }

    /// <summary>Bytes 0-1: X axis / steering, signed.</summary>
    public short Axis0 => ReadInt16(0);

    /// <summary>Bytes 2-3 as one signed value (joystick layout: Y axis).</summary>
    public short Axis1 => ReadInt16(2);

    /// <summary>Byte 2 (wheel layout: gas pedal, 255 = released).</summary>
    public byte Byte2 => ReadByte(2);

    /// <summary>Byte 3 (wheel layout: brake pedal, 255 = released).</summary>
    public byte Byte3 => ReadByte(3);

    /// <summary>Byte 4 (joystick layout: throttle).</summary>
    public byte Byte4 => ReadByte(4);

    /// <summary>Byte 7 (joystick layout: rudder), if present.</summary>
    public byte Byte7 => ReadByte(7);

    /// <summary>
    /// Up to 12 buttons: bits 0-7 from byte 5, bits 8-11 from the low nibble of byte 6.
    /// </summary>
    public int Buttons => ReadByte(5) | ((ReadByte(6) & 0x0F) << 8);

    /// <summary>
    /// Hat switch from the high nibble of byte 6: 0 = up, then clockwise in 45° steps
    /// up to 7. Anything above 7 means "not pressed" (returned as -1).
    /// </summary>
    public int Hat
    {
        get
        {
            var value = ReadByte(6) >> 4;
            return value <= 7 ? value : -1;
        }
    }

    public string ToHex() => $"{ReportId:X2} {Convert.ToHexString(Payload)}";

    private short ReadInt16(int offset) =>
        Payload.Length >= offset + 2
            ? (short)(Payload[offset] | (Payload[offset + 1] << 8))
            : (short)0;

    private byte ReadByte(int offset) => Payload.Length > offset ? Payload[offset] : (byte)0;
}

/// <summary>Effect status report sent by the device.</summary>
/// <param name="DeadmanSwitch">Whether the hand sensor is reported as active.</param>
/// <param name="Channel">The effect channel this report is about.</param>
/// <param name="IsPlaying">Whether that effect is playing.</param>
/// <param name="UpdatedAddresses">Parameter blocks the device finished storing.</param>
public sealed record IForceStatusReport(
    bool DeadmanSwitch, int Channel, bool IsPlaying, IReadOnlyList<ushort> UpdatedAddresses);

public static class IForceReportParser
{
    /// <summary>
    /// Parses a packet received on the interrupt IN endpoint.
    /// Returns an <see cref="IForceInputReport"/>, an <see cref="IForceStatusReport"/>
    /// or <c>null</c> for anything else.
    /// </summary>
    public static object? Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 2)
        {
            return null;
        }

        var id = packet[0];
        var data = packet[1..];

        switch (id)
        {
            case IForceProtocol.InJoystickReport:
            case IForceProtocol.InWheelReport:
                if (data.Length < 7)
                {
                    return null;
                }

                return new IForceInputReport { ReportId = id, Payload = data.ToArray() };

            case IForceProtocol.InStatusReport:
                var addresses = new List<ushort>();
                for (var i = 3; i + 2 <= data.Length; i += 2)
                {
                    addresses.Add((ushort)(data[i] | (data[i + 1] << 8)));
                }

                return new IForceStatusReport(
                    DeadmanSwitch: (data[0] & 0x02) != 0,
                    Channel: data[1] & 0x7F,
                    IsPlaying: (data[1] & 0x80) != 0,
                    UpdatedAddresses: addresses);

            default:
                return null;
        }
    }
}
