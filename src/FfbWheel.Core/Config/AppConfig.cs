using System.Text.Json;
using System.Text.Json.Serialization;
using FfbWheel.Ffb;
using FfbWheel.Input;

namespace FfbWheel.Config;

/// <summary>How games see the wheel.</summary>
public enum OutputMode
{
    /// <summary>
    /// Games use the wheel itself, with real force feedback through DirectInput. The tool only helps
    /// games that insist on a Logitech wheel.
    /// </summary>
    Native,

    /// <summary>
    /// Additional Xbox 360 controller (ViGEmBus). For games that only support gamepads.
    /// No real force feedback, but rumble is played on the wheel.
    /// </summary>
    Xbox360,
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
    public OutputMode Mode { get; init; } = OutputMode.Native;

    /// <summary>
    /// List the wheel as a driving wheel in DirectInput even if Windows treats it as a joystick.
    /// Games such as NFS Heat only send force feedback to wheels.
    /// </summary>
    public bool RegisterAsWheel { get; init; } = true;

    /// <summary>
    /// Offer the wheel to games that use the Logitech Steering Wheel SDK (see native/logi-bridge),
    /// presenting it as a Logitech G29.
    /// </summary>
    public bool LogitechBridge { get; init; } = true;

    /// <summary>
    /// The wheel's buttons in order: X/A, circle/B, square/X, triangle/Y, L1, R1, L2, R2, share,
    /// options, L3, R3, home. L1 and R1 stand in for the shift paddles, which this wheel lacks.
    /// Output button (index) to Logitech SDK button number (G29 layout:
    /// 0 Cross, 1 Square, 2 Circle, 3 Triangle, 4 right paddle, 5 left paddle, 6 R2, 7 L2,
    /// 8 Share, 9 Options, 10 R3, 11 L3, 24 PS). -1 = not used.
    /// </summary>
    public int[] LogitechButtonMap { get; init; } = [0, 2, 1, 3, 5, 4, 7, 6, 8, 9, 11, 10, 24];

    /// <summary>
    /// Output button (index) to Xbox button, wheel buttons in the same order as above. L2 and R2 are
    /// not used because the pedals already move the Xbox triggers.
    /// </summary>
    public XboxButton[] XboxButtonMap { get; init; } =
    [
        XboxButton.A,
        XboxButton.B,
        XboxButton.X,
        XboxButton.Y,
        XboxButton.LeftShoulder,
        XboxButton.RightShoulder,
        XboxButton.None,
        XboxButton.None,
        XboxButton.Back,
        XboxButton.Start,
        XboxButton.LeftThumb,
        XboxButton.RightThumb,
        XboxButton.Guide,
    ];

    /// <summary>Hat switch acts as the D-pad.</summary>
    public bool XboxHatAsDPad { get; init; } = true;
}

public sealed record AppConfig
{
    public InputSettings Input { get; init; } = new();

    public FfbSettings ForceFeedback { get; init; } = new();

    public OutputSettings Output { get; init; } = new();

    public ushort VendorId { get; init; } = Wheel.HidWheelTransport.DefaultVendorId;

    public ushort ProductId { get; init; } = Wheel.HidWheelTransport.DefaultProductId;

    /// <summary>Start the tool together with Windows.</summary>
    public bool StartWithWindows { get; init; }

    /// <summary>
    /// Record every drive for later analysis, about 5 MB per minute. Installations from before this
    /// setting keep recording; a first installation turns it off (see Installation.FinishForUser).
    /// </summary>
    public bool RecordDrives { get; init; } = true;

    /// <summary>Set up known games (see <see cref="Setup.GameSetupPolicy"/>) without being asked.</summary>
    public bool SetUpGamesAutomatically { get; init; } = true;

    /// <summary>Game folders the tool put DLLs into, so uninstalling can take them out again.</summary>
    public string[] GameFolders { get; init; } = [];

    /// <summary>Game folders the user removed the DLLs from; they are not set up automatically again.</summary>
    public string[] SkippedGameFolders { get; init; } = [];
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

    public static AppConfig? Deserialize(string json)
    {
        var config = JsonSerializer.Deserialize<AppConfig>(json, Options);
        // The same numbers mean something else since the forces are corrected for the wheel: start over.
        if (config is null)
        {
            return null;
        }

        var generation = json.Contains($"\"{nameof(FfbSettings.Generation)}\"", StringComparison.OrdinalIgnoreCase)
            ? config.ForceFeedback.Generation : 0;
        if (generation == 3)
        {
            // 0.7.0: everything the driver has found stays, only pulling away was too weak.
            var old = config.ForceFeedback;
            return config with
            {
                ForceFeedback = old with { Generation = FfbSettings.CurrentGeneration, RollCentering = Math.Min(old.RollCentering * 1.6, 1) },
            };
        }

        return generation >= FfbSettings.CurrentGeneration
            ? config
            : config with { ForceFeedback = new FfbSettings { CenteringPercent = config.ForceFeedback.CenteringPercent, RumbleScale = config.ForceFeedback.RumbleScale } };
    }
}
