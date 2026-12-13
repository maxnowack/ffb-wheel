using System.Reflection;
using System.Runtime.InteropServices;

namespace FfbWheel.Windows.VJoy;

/// <summary>
/// Bindings for vJoyInterface.dll (vJoy 2.2.x, BrunnerInnovation build, signed for
/// Windows 10/11: https://github.com/BrunnerInnovation/vJoy). Struct layouts follow the
/// SDK's C# wrapper.
/// </summary>
internal static class VJoyNative
{
    private const string Library = "vJoyInterface.dll";

    public const uint UsageX = 0x30;
    public const uint UsageY = 0x31;
    public const uint UsageZ = 0x32;

    // FFBPType: packet types delivered to the FFB callback
    public const uint PacketEffectReport = 0x01;
    public const uint PacketEnvelope = 0x02;
    public const uint PacketCondition = 0x03;
    public const uint PacketPeriodic = 0x04;
    public const uint PacketConstant = 0x05;
    public const uint PacketRamp = 0x06;
    public const uint PacketEffectOperation = 0x0A;
    public const uint PacketBlockFree = 0x0B;
    public const uint PacketDeviceControl = 0x0C;
    public const uint PacketDeviceGain = 0x0D;
    public const uint PacketCreateNewEffect = 0x01 + 0x10;

    public const uint Success = 0;

    static VJoyNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(VJoyNative).Assembly, Resolve);
    }

    public enum DeviceStatus
    {
        Own,
        Free,
        Busy,
        Missing,
        Unknown,
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void FfbCallback(IntPtr packet, IntPtr userData);

    [StructLayout(LayoutKind.Explicit)]
    public struct EffectReport
    {
        [FieldOffset(0)] public byte EffectBlockIndex;
        [FieldOffset(4)] public uint EffectType;
        [FieldOffset(8)] public ushort Duration;      // ms, 0xFFFF = infinite
        [FieldOffset(10)] public ushort TriggerRepeat;
        [FieldOffset(12)] public ushort SamplePeriod;
        [FieldOffset(14)] public ushort StartDelay;
        [FieldOffset(16)] public byte Gain;
        [FieldOffset(17)] public byte TriggerButton;
        [FieldOffset(18)] public byte AxesEnabledDirection;
        [FieldOffset(20)] public int Polar;
        [FieldOffset(24)] public ushort Direction;    // polar: 0 .. 0x7FFF = 0 .. 360°
        [FieldOffset(24)] public short DirX;
        [FieldOffset(26)] public short DirY;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct EffectOperation
    {
        [FieldOffset(0)] public byte EffectBlockIndex;
        [FieldOffset(4)] public uint Operation;
        [FieldOffset(8)] public byte LoopCount;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct Condition
    {
        [FieldOffset(0)] public byte EffectBlockIndex;
        [FieldOffset(4)] public int IsY;
        [FieldOffset(8)] public int CenterPointOffset;
        [FieldOffset(12)] public int PosCoeff;
        [FieldOffset(16)] public int NegCoeff;
        [FieldOffset(20)] public uint PosSatur;
        [FieldOffset(24)] public uint NegSatur;
        [FieldOffset(28)] public int DeadBand;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct Envelope
    {
        [FieldOffset(0)] public byte EffectBlockIndex;
        [FieldOffset(4)] public uint AttackLevel;
        [FieldOffset(8)] public uint FadeLevel;
        [FieldOffset(12)] public uint AttackTime;
        [FieldOffset(16)] public uint FadeTime;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct Periodic
    {
        [FieldOffset(0)] public byte EffectBlockIndex;
        [FieldOffset(4)] public uint Magnitude;
        [FieldOffset(8)] public int Offset;
        [FieldOffset(12)] public uint Phase;
        [FieldOffset(16)] public uint Period;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct Ramp
    {
        [FieldOffset(0)] public byte EffectBlockIndex;
        [FieldOffset(4)] public int Start;
        [FieldOffset(8)] public int End;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct Constant
    {
        [FieldOffset(0)] public byte EffectBlockIndex;
        [FieldOffset(4)] public int Magnitude;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool vJoyEnabled();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern short GetvJoyVersion();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern DeviceStatus GetVJDStatus(uint id);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AcquireVJD(uint id);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void RelinquishVJD(uint id);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ResetVJD(uint id);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVJDAxisExist(uint id, uint axis);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVJDAxisMin(uint id, uint axis, out int min);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVJDAxisMax(uint id, uint axis, out int max);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int GetVJDButtonNumber(uint id);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int GetVJDDiscPovNumber(uint id);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int GetVJDContPovNumber(uint id);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetAxis(int value, uint id, uint axis);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetBtn([MarshalAs(UnmanagedType.Bool)] bool value, uint id, byte button);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetDiscPov(int value, uint id, byte pov);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetContPov(uint value, uint id, byte pov);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsDeviceFfb(uint id);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FfbRegisterGenCB(FfbCallback callback, IntPtr userData);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_DeviceID(IntPtr packet, out uint deviceId);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_Type(IntPtr packet, out uint type);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_EffectBlockIndex(IntPtr packet, out uint effectId);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_CreateNewEffect(IntPtr packet, out uint effectType, out uint newEffectId);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_Eff_Report(IntPtr packet, out EffectReport effect);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_Eff_Constant(IntPtr packet, out Constant effect);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_Eff_Ramp(IntPtr packet, out Ramp effect);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_Eff_Period(IntPtr packet, out Periodic effect);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_Eff_Cond(IntPtr packet, out Condition condition);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_Eff_Envlp(IntPtr packet, out Envelope envelope);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_EffOp(IntPtr packet, out EffectOperation operation);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_DevCtrl(IntPtr packet, out uint control);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Ffb_h_DevGain(IntPtr packet, out byte gain);

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != Library)
        {
            return IntPtr.Zero;
        }

        // vJoy installs its DLL here; it is not on the PATH.
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, Library),
            Path.Combine(programFiles, "vJoy", "x64", Library),
            Library,
        ];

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
