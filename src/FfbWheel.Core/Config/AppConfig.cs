using System.Text.Json;
using System.Text.Json.Serialization;
using FfbWheel.Ffb;
using FfbWheel.Input;

namespace FfbWheel.Config;

/// <summary>Which virtual controller(s) games see.</summary>
public enum OutputMode
{
    /// <summary>
    /// vJoy: a DirectInput wheel with force feedback. For games that support
    /// arbitrary wheels.
    /// </summary>
    VJoy,

    /// <summary>
    /// Xbox 360 controller (ViGEmBus). For games that only support gamepads.
    /// No real force feedback, but rumble is played on the wheel.
    /// </summary>
    Xbox360,

    /// <summary>Both at the same time (games may then see two controllers).</summary>
    Both,
}

/// <summary>Xbox 360 controller buttons, for mapping.</summary>
public enum XboxButton
{
    None,
    A,
    B,
    X,
    Y,
    LeftShoulder,
    RightShoulder,
    Back,
    Start,
    LeftThumb,
    RightThumb,
    Guide,
    DPadUp,
    DPadDown,
    DPadLeft,
    DPadRight,
}

public sealed record OutputSettings
{
    public OutputMode Mode { get; init; } = OutputMode.VJoy;

    /// <summary>vJoy device number (1 .. 16), configured with "Configure vJoy".</summary>
    public uint VJoyDeviceId { get; init; } = 1;

    /// <summary>
    /// List vJoy as a driving wheel in DirectInput instead of a joystick. Games such as
    /// NFS Heat only send force feedback to wheels.
    /// </summary>
    public bool RegisterVJoyAsWheel { get; init; } = true;

    /// <summary>
    /// Offer the wheel to games that use the Logitech Steering Wheel SDK (see native/logi-bridge),
    /// presenting it as a Logitech G29.
    /// </summary>
    public bool LogitechBridge { get; init; } = true;

    /// <summary>
    /// Output button (index) to Logitech SDK button number (G29 layout:
    /// 0 Cross, 1 Square, 2 Circle, 3 Triangle, 4 right paddle, 5 left paddle, 6 R2, 7 L2,
    /// 8 Share, 9 Options, 10 R3, 11 L3, 24 PS). -1 = not used.
    /// </summary>
    public int[] LogitechButtonMap { get; init; } = [5, 4, 0, 2, 1, 3, 8, 9, 11, 10, 24, -1];

    /// <summary>
    /// Output button (index) to Xbox button. The wheel's first two buttons are
    /// usually the shift paddles.
    /// </summary>
    public XboxButton[] XboxButtonMap { get; init; } =
    [
        XboxButton.LeftShoulder,
        XboxButton.RightShoulder,
        XboxButton.A,
        XboxButton.B,
        XboxButton.X,
        XboxButton.Y,
        XboxButton.Back,
        XboxButton.Start,
        XboxButton.LeftThumb,
        XboxButton.RightThumb,
        XboxButton.Guide,
        XboxButton.None,
    ];

    /// <summary>Hat switch acts as the D-pad.</summary>
    public bool XboxHatAsDPad { get; init; } = true;
}

public sealed record AppConfig
{
    public InputSettings Input { get; init; } = new();

    public FfbSettings ForceFeedback { get; init; } = new();

    public OutputSettings Output { get; init; } = new();

    public ushort VendorId { get; init; } = Usb.LibUsbTransport.DefaultVendorId;

    public ushort ProductId { get; init; } = Usb.LibUsbTransport.DefaultProductId;

    /// <summary>Start the tool together with Windows.</summary>
    public bool StartWithWindows { get; init; }
}

/// <summary>Loads and saves <see cref="AppConfig"/> as JSON.</summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public ConfigStore(string? path = null)
    {
        Path = path ?? DefaultPath;
    }

    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "FfbWheel",
        "config.json");

    public string Path { get; }

    public AppConfig Load()
    {
        try
        {
            if (File.Exists(Path))
            {
                return Deserialize(File.ReadAllText(Path)) ?? new AppConfig();
            }
        }
        catch (Exception)
        {
            // A broken file must not keep the tool from starting; fall back to defaults.
        }

        return new AppConfig();
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, Serialize(config));
        File.Move(temp, Path, overwrite: true);
    }

    public static string Serialize(AppConfig config) => JsonSerializer.Serialize(config, Options);

    public static AppConfig? Deserialize(string json) => JsonSerializer.Deserialize<AppConfig>(json, Options);
}
