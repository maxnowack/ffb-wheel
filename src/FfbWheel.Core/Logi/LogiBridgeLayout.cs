namespace FfbWheel.Logi;

/// <summary>
/// Shared memory between this tool and the replacement Logitech SDK DLL in the game folder
/// (native/logi-bridge). Must match <c>logi_bridge_layout.h</c> exactly.
///
/// All values are little-endian 32-bit integers. The tool writes the header and the input
/// block, the game DLL writes the force block and its heartbeat. Both blocks are guarded by a
/// sequence counter (odd while being written) so readers never see half-written data.
/// </summary>
public static class LogiBridgeLayout
{
    public const string MapName = @"Local\FfbWheelLogiBridge";
    public const int Size = 4096;
    public const int Magic = 0x57424646; // "FFBW"
    public const int Version = 1;

    // Header
    public const int MagicOffset = 0;
    public const int VersionOffset = 4;
    public const int ToolHeartbeatOffset = 8;   // tool: incremented ~10x per second
    public const int WheelConnectedOffset = 12; // tool: 1 while the wheel is connected
    public const int GameHeartbeatOffset = 16;  // game DLL: incremented on every LogiUpdate()
    public const int GameProcessIdOffset = 20;  // game DLL
    public const int InputSequenceOffset = 24;  // tool: seqlock for the input block
    public const int ProxyHeartbeatOffset = 28; // dinput8.dll adapter: incremented on every read
    public const int ProxyProcessIdOffset = 32; // dinput8.dll adapter
    public const int EndStopForceOffset = 36;   // tool: end stop for the adapter to play, -10000 .. 10000, positive = right

    /// <summary>Input in DirectInput's DIJOYSTATE2 layout, exactly what LogiGetState() returns.</summary>
    public const int RpmOffset = 40;            // game DLL: revs, first light, red line
    public const int InputOffset = 64;
    public const int InputSize = 272;

    // Offsets inside DIJOYSTATE2
    public const int StateX = 0;
    public const int StateY = 4;
    public const int StateZ = 8;
    public const int StateRz = 20;
    public const int StateSlider0 = 24;
    public const int StatePov0 = 32;
    public const int StateButtons = 48;
    public const int ButtonCount = 128;

    /// <summary>The game's force requests, see <see cref="LogiForceField"/>.</summary>
    public const int ForceOffset = 512;
    public const int ForceFieldCount = 32;
}

/// <summary>Index of each value in the force block (int32 each). Percentages as in the Logitech SDK.</summary>
public enum LogiForceField
{
    Sequence = 0,
    SpringActive = 1,
    SpringOffset = 2,       // -100 .. 100
    SpringSaturation = 3,   // 0 .. 100
    SpringCoefficient = 4,  // -100 .. 100
    ConstantActive = 5,
    ConstantMagnitude = 6,  // -100 .. 100
    DamperActive = 7,
    DamperCoefficient = 8,  // -100 .. 100
    DirtRoadActive = 9,
    DirtRoadMagnitude = 10, // 0 .. 100
    BumpyRoadActive = 11,
    BumpyRoadMagnitude = 12,
    SlipperyRoadActive = 13,
    SlipperyRoadMagnitude = 14,
    SurfaceActive = 15,
    SurfaceType = 16,       // 0 sine, 1 square, 2 triangle
    SurfaceMagnitude = 17,
    SurfacePeriodMs = 18,
    Airborne = 19,
    SoftstopActive = 20,
    SoftstopRange = 21,     // usable range 0 .. 100
    SideCollisionCount = 22,
    SideCollisionMagnitude = 23,  // -100 .. 100
    FrontalCollisionCount = 24,
    FrontalCollisionMagnitude = 25, // 0 .. 100
    ForceEnabled = 26,      // LogiSetPreferredControllerProperties
    OverallGain = 27,       // 0 .. 150 (percent)
    SpringGain = 28,
    DamperGain = 29,
    OperatingRange = 30,    // degrees the game asked for (informational)
}
