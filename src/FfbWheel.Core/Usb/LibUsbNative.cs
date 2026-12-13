using System.Reflection;
using System.Runtime.InteropServices;

namespace FfbWheel.Usb;

/// <summary>
/// Minimal bindings for libusb-1.0 (https://libusb.info). On Windows libusb talks to
/// the device through Microsoft's WinUSB driver, on macOS and Linux directly.
/// </summary>
internal static partial class LibUsbNative
{
    private const string Library = "libusb-1.0";

    public const int Success = 0;
    public const int ErrorIo = -1;
    public const int ErrorNoDevice = -4;
    public const int ErrorNotFound = -5;
    public const int ErrorTimeout = -7;
    public const int ErrorPipe = -9;
    public const int ErrorNotSupported = -12;

    public const byte RequestTypeVendorInterfaceIn = 0xC1; // IN | VENDOR | INTERFACE
    public const byte RequestTypeStandardDeviceIn = 0x80;  // IN | STANDARD | DEVICE
    public const byte RequestGetDescriptor = 0x06;
    public const ushort ConfigurationDescriptor = 0x0200;

    static LibUsbNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(LibUsbNative).Assembly, Resolve);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DeviceDescriptor
    {
        public byte bLength;
        public byte bDescriptorType;
        public ushort bcdUSB;
        public byte bDeviceClass;
        public byte bDeviceSubClass;
        public byte bDeviceProtocol;
        public byte bMaxPacketSize0;
        public ushort idVendor;
        public ushort idProduct;
        public ushort bcdDevice;
        public byte iManufacturer;
        public byte iProduct;
        public byte iSerialNumber;
        public byte bNumConfigurations;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_init(out IntPtr context);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_exit(IntPtr context);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr libusb_get_device_list(IntPtr context, out IntPtr list);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_free_device_list(IntPtr list, int unrefDevices);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_get_device_descriptor(IntPtr device, out DeviceDescriptor descriptor);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern byte libusb_get_bus_number(IntPtr device);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern byte libusb_get_device_address(IntPtr device);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr libusb_open_device_with_vid_pid(IntPtr context, ushort vendorId, ushort productId);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_close(IntPtr handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_set_auto_detach_kernel_driver(IntPtr handle, int enable);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_claim_interface(IntPtr handle, int interfaceNumber);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_release_interface(IntPtr handle, int interfaceNumber);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_get_configuration(IntPtr handle, out int configuration);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_set_configuration(IntPtr handle, int configuration);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_control_transfer(
        IntPtr handle, byte requestType, byte request, ushort value, ushort index,
        byte[] data, ushort length, uint timeoutMs);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_interrupt_transfer(
        IntPtr handle, byte endpoint, byte[] data, int length, out int transferred, uint timeoutMs);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr libusb_error_name(int errorCode);

    public static string ErrorName(int errorCode) =>
        Marshal.PtrToStringAnsi(libusb_error_name(errorCode)) ?? errorCode.ToString();

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != Library)
        {
            return IntPtr.Zero;
        }

        string[] candidates;
        if (OperatingSystem.IsWindows())
        {
            candidates = ["libusb-1.0.dll", Path.Combine(AppContext.BaseDirectory, "libusb-1.0.dll")];
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates =
            [
                Path.Combine(AppContext.BaseDirectory, "libusb-1.0.dylib"),
                "/opt/homebrew/lib/libusb-1.0.dylib",
                "/usr/local/lib/libusb-1.0.dylib",
                "libusb-1.0.dylib",
            ];
        }
        else
        {
            candidates = ["libusb-1.0.so.0", "libusb-1.0.so"];
        }

        foreach (var candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out var handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }
}
