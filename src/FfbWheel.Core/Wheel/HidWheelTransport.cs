using HidSharp;

namespace FfbWheel.Wheel;

/// <summary>
/// The FR-TEC FR-Force through the operating system's normal HID driver. Opened shared, so games
/// keep using the wheel at the same time; no special driver is needed on Windows or macOS.
/// </summary>
public sealed class HidWheelTransport : IWheelTransport
{
    /// <summary>LiteStar, the maker behind FR-TEC and PXN wheels.</summary>
    public const ushort DefaultVendorId = 0x11FF;

    /// <summary>FR-TEC FR-Force Racing Wheel in PC mode.</summary>
    public const ushort DefaultProductId = 0xFF47;

    private readonly HidDevice _device;
    private readonly HidStream _stream;

    private HidWheelTransport(HidDevice device, HidStream stream)
    {
        _device = device;
        _stream = stream;
        Description = Name(device);
    }

    public string Description { get; }

    /// <summary>All HID devices as text, for diagnostics.</summary>
    public static IReadOnlyList<(ushort VendorId, ushort ProductId, string Name)> ListDevices() =>
        DeviceList.Local.GetHidDevices()
            .Select(d => ((ushort)d.VendorID, (ushort)d.ProductID, Name(d)))
            .Distinct()
            .OrderBy(d => d)
            .ToList();

    /// <summary>Returns null if the wheel is not plugged in.</summary>
    public static HidWheelTransport? TryOpen(ushort vendorId, ushort productId)
    {
        // The wheel also shows up as a keyboard and mouse; only the wheel part has these reports.
        var device = DeviceList.Local.GetHidDevices(vendorId, productId)
            .FirstOrDefault(d => d.GetMaxInputReportLength() >= WheelInputReport.Length
                                 && d.GetMaxOutputReportLength() >= 18
                                 && d.GetMaxFeatureReportLength() >= 5);
        return device is null ? null : new HidWheelTransport(device, device.Open());
    }

    public int Read(byte[] buffer, int timeoutMs)
    {
        _stream.ReadTimeout = timeoutMs;
        try
        {
            return _stream.Read(buffer, 0, buffer.Length);
        }
        catch (TimeoutException)
        {
            return 0;
        }
    }

    public void Write(ReadOnlySpan<byte> report) => _stream.Write(Pad(report, _device.GetMaxOutputReportLength()));

    public void SetFeature(ReadOnlySpan<byte> report) =>
        _stream.SetFeature(Pad(report, _device.GetMaxFeatureReportLength()));

    public byte[] GetFeature(byte reportId, int length)
    {
        var buffer = new byte[OperatingSystem.IsWindows() ? Math.Max(length, _device.GetMaxFeatureReportLength()) : length];
        buffer[0] = reportId;
        _stream.GetFeature(buffer);
        return buffer[..length];
    }

    public void Dispose() => _stream.Dispose();

    /// <summary>Windows wants every report in the length of the longest one; others want the exact length.</summary>
    private static byte[] Pad(ReadOnlySpan<byte> report, int maximum)
    {
        var buffer = new byte[OperatingSystem.IsWindows() ? Math.Max(report.Length, maximum) : report.Length];
        report.CopyTo(buffer);
        return buffer;
    }

    private static string Name(HidDevice device)
    {
        try
        {
            return device.GetProductName() ?? device.ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "?";
        }
    }
}
