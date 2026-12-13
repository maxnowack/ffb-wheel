namespace FfbWheel.Usb;

public enum UsbTransferType : byte
{
    Control = 0,
    Isochronous = 1,
    Bulk = 2,
    Interrupt = 3,
}

public sealed record UsbEndpointInfo(byte Address, UsbTransferType Type, ushort MaxPacketSize, byte Interval)
{
    public bool IsIn => (Address & 0x80) != 0;

    public override string ToString() =>
        $"EP 0x{Address:X2} {(IsIn ? "IN" : "OUT")} {Type}, {MaxPacketSize} Bytes, Intervall {Interval}";
}

public sealed record UsbInterfaceInfo(
    byte Number, byte AlternateSetting, byte Class, byte SubClass, byte Protocol,
    IReadOnlyList<UsbEndpointInfo> Endpoints)
{
    public override string ToString() =>
        $"Interface {Number} (Alt {AlternateSetting}), Klasse 0x{Class:X2}/0x{SubClass:X2}/0x{Protocol:X2}";
}

/// <summary>Parses a raw USB configuration descriptor (including all sub-descriptors).</summary>
public static class UsbDescriptorParser
{
    private const byte InterfaceDescriptorType = 0x04;
    private const byte EndpointDescriptorType = 0x05;

    public static IReadOnlyList<UsbInterfaceInfo> ParseConfiguration(ReadOnlySpan<byte> descriptor)
    {
        var interfaces = new List<UsbInterfaceInfo>();
        (byte Number, byte Alt, byte Class, byte Sub, byte Proto)? current = null;
        var endpoints = new List<UsbEndpointInfo>();

        void Flush()
        {
            if (current is { } c)
            {
                interfaces.Add(new UsbInterfaceInfo(c.Number, c.Alt, c.Class, c.Sub, c.Proto, endpoints.ToArray()));
            }

            endpoints.Clear();
        }

        var offset = 0;
        while (offset + 2 <= descriptor.Length)
        {
            var length = descriptor[offset];
            if (length < 2 || offset + length > descriptor.Length)
            {
                break;
            }

            var type = descriptor[offset + 1];
            var d = descriptor.Slice(offset, length);

            if (type == InterfaceDescriptorType && length >= 9)
            {
                Flush();
                current = (d[2], d[3], d[5], d[6], d[7]);
            }
            else if (type == EndpointDescriptorType && length >= 7 && current is not null)
            {
                endpoints.Add(new UsbEndpointInfo(
                    Address: d[2],
                    Type: (UsbTransferType)(d[3] & 0x03),
                    MaxPacketSize: (ushort)(d[4] | (d[5] << 8)),
                    Interval: d[6]));
            }

            offset += length;
        }

        Flush();
        return interfaces;
    }

    /// <summary>
    /// Finds the interface the I-Force driver uses: one with an interrupt IN and an
    /// interrupt OUT endpoint.
    /// </summary>
    public static (UsbInterfaceInfo Interface, UsbEndpointInfo In, UsbEndpointInfo Out)? FindIForceInterface(
        IEnumerable<UsbInterfaceInfo> interfaces)
    {
        foreach (var iface in interfaces)
        {
            var input = iface.Endpoints.FirstOrDefault(e => e.IsIn && e.Type == UsbTransferType.Interrupt);
            var output = iface.Endpoints.FirstOrDefault(e => !e.IsIn && e.Type == UsbTransferType.Interrupt);
            if (input is not null && output is not null)
            {
                return (iface, input, output);
            }
        }

        return null;
    }
}
