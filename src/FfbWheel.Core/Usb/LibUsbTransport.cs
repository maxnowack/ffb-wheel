using FfbWheel.IForce;

namespace FfbWheel.Usb;

/// <summary>A USB device found during enumeration.</summary>
public sealed record UsbDeviceSummary(ushort VendorId, ushort ProductId, byte Bus, byte Address)
{
    public override string ToString() => $"{VendorId:X4}:{ProductId:X4} (Bus {Bus}, Adresse {Address})";
}

/// <summary>
/// <see cref="IIForceTransport"/> over libusb. On Windows the wheel must be bound to
/// the WinUSB driver first (one-time setup, see README).
/// </summary>
public sealed class LibUsbTransport : IIForceTransport
{
    /// <summary>Guillemot / Thrustmaster.</summary>
    public const ushort DefaultVendorId = 0x06F8;

    /// <summary>Force Feedback Racing Wheel.</summary>
    public const ushort DefaultProductId = 0x0004;

    private const uint ControlTimeoutMs = 1000;
    private const uint WriteTimeoutMs = 500;

    private readonly IntPtr _context;
    private readonly IntPtr _handle;
    private readonly int _interfaceNumber;
    private readonly byte _inEndpoint;
    private readonly byte _outEndpoint;
    private readonly int _inPacketSize;
    private readonly byte[] _readBuffer;
    private readonly Lock _writeLock = new();
    private int _disposed;

    private LibUsbTransport(
        IntPtr context, IntPtr handle, UsbInterfaceInfo iface, UsbEndpointInfo input, UsbEndpointInfo output)
    {
        _context = context;
        _handle = handle;
        _interfaceNumber = iface.Number;
        _inEndpoint = input.Address;
        _outEndpoint = output.Address;
        _inPacketSize = Math.Max((int)input.MaxPacketSize, 16);
        _readBuffer = new byte[_inPacketSize];
        Interface = iface;
        InEndpoint = input;
        OutEndpoint = output;
        Description = $"USB {iface}, {input}, {output}";
    }

    public string Description { get; }

    public UsbInterfaceInfo Interface { get; }

    public UsbEndpointInfo InEndpoint { get; }

    public UsbEndpointInfo OutEndpoint { get; }

    /// <summary>Lists all USB devices libusb can see.</summary>
    public static IReadOnlyList<UsbDeviceSummary> ListDevices()
    {
        Check(LibUsbNative.libusb_init(out var context), "libusb_init");
        try
        {
            var count = (long)LibUsbNative.libusb_get_device_list(context, out var list);
            if (count < 0)
            {
                throw new IOException($"libusb_get_device_list: {LibUsbNative.ErrorName((int)count)}");
            }

            var result = new List<UsbDeviceSummary>();
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var device = System.Runtime.InteropServices.Marshal.ReadIntPtr(list, i * IntPtr.Size);
                    if (LibUsbNative.libusb_get_device_descriptor(device, out var d) == LibUsbNative.Success)
                    {
                        result.Add(new UsbDeviceSummary(
                            d.idVendor, d.idProduct,
                            LibUsbNative.libusb_get_bus_number(device),
                            LibUsbNative.libusb_get_device_address(device)));
                    }
                }
            }
            finally
            {
                LibUsbNative.libusb_free_device_list(list, 1);
            }

            return result;
        }
        finally
        {
            LibUsbNative.libusb_exit(context);
        }
    }

    /// <summary>
    /// Opens the wheel. Returns <c>null</c> if it is not plugged in (or, on Windows,
    /// not bound to WinUSB). Throws <see cref="IOException"/> for other problems.
    /// </summary>
    public static LibUsbTransport? TryOpen(
        ushort vendorId = DefaultVendorId, ushort productId = DefaultProductId)
    {
        Check(LibUsbNative.libusb_init(out var context), "libusb_init");

        var handle = LibUsbNative.libusb_open_device_with_vid_pid(context, vendorId, productId);
        if (handle == IntPtr.Zero)
        {
            LibUsbNative.libusb_exit(context);
            return null;
        }

        try
        {
            // Not supported everywhere (e.g. Windows); harmless if it fails.
            LibUsbNative.libusb_set_auto_detach_kernel_driver(handle, 1);

            if (LibUsbNative.libusb_get_configuration(handle, out var configuration) == LibUsbNative.Success
                && configuration == 0)
            {
                LibUsbNative.libusb_set_configuration(handle, 1);
            }

            var descriptor = ReadConfigurationDescriptor(handle);
            var interfaces = UsbDescriptorParser.ParseConfiguration(descriptor);
            var match = UsbDescriptorParser.FindIForceInterface(interfaces)
                ?? throw new IOException(
                    "Kein passendes Interface (Interrupt IN + OUT) gefunden. Gefunden: " +
                    string.Join("; ", interfaces));

            Check(LibUsbNative.libusb_claim_interface(handle, match.Interface.Number), "libusb_claim_interface");
            return new LibUsbTransport(context, handle, match.Interface, match.In, match.Out);
        }
        catch
        {
            LibUsbNative.libusb_close(handle);
            LibUsbNative.libusb_exit(context);
            throw;
        }
    }

    public byte[]? Query(byte queryId)
    {
        var buffer = new byte[16];
        var result = LibUsbNative.libusb_control_transfer(
            _handle,
            LibUsbNative.RequestTypeVendorInterfaceIn,
            queryId,
            0,
            0,
            buffer,
            (ushort)buffer.Length,
            ControlTimeoutMs);

        if (result == LibUsbNative.ErrorNoDevice)
        {
            throw new IOException("Lenkrad wurde getrennt.");
        }

        if (result <= 0 || buffer[0] != queryId)
        {
            return null;
        }

        return buffer.AsSpan(0, result).ToArray();
    }

    public void Write(ReadOnlySpan<byte> packet)
    {
        var data = packet.ToArray();
        lock (_writeLock)
        {
            var result = LibUsbNative.libusb_interrupt_transfer(
                _handle, _outEndpoint, data, data.Length, out _, WriteTimeoutMs);
            if (result != LibUsbNative.Success)
            {
                throw new IOException($"Senden fehlgeschlagen: {LibUsbNative.ErrorName(result)}");
            }
        }
    }

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        var result = LibUsbNative.libusb_interrupt_transfer(
            _handle, _inEndpoint, _readBuffer, _readBuffer.Length, out var transferred, (uint)timeoutMs);

        if (result == LibUsbNative.ErrorTimeout)
        {
            return 0;
        }

        if (result != LibUsbNative.Success)
        {
            throw new IOException($"Lesen fehlgeschlagen: {LibUsbNative.ErrorName(result)}");
        }

        var length = Math.Min(transferred, buffer.Length);
        _readBuffer.AsSpan(0, length).CopyTo(buffer);
        return length;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        LibUsbNative.libusb_release_interface(_handle, _interfaceNumber);
        LibUsbNative.libusb_close(_handle);
        LibUsbNative.libusb_exit(_context);
    }

    private static byte[] ReadConfigurationDescriptor(IntPtr handle)
    {
        var buffer = new byte[512];
        var result = LibUsbNative.libusb_control_transfer(
            handle,
            LibUsbNative.RequestTypeStandardDeviceIn,
            LibUsbNative.RequestGetDescriptor,
            LibUsbNative.ConfigurationDescriptor,
            0,
            buffer,
            (ushort)buffer.Length,
            ControlTimeoutMs);
        Check(result < 0 ? result : 0, "Konfigurationsdeskriptor lesen");
        return buffer.AsSpan(0, result).ToArray();
    }

    private static void Check(int result, string what)
    {
        if (result < 0)
        {
            throw new IOException($"{what}: {LibUsbNative.ErrorName(result)}");
        }
    }
}
