using System.Globalization;

namespace FfbWheel.Ffb;

/// <summary>A ready-made feel to compare while driving.</summary>
public sealed record FfbPreset(string Name, string Description, FfbSettings Values);

/// <summary>Presets, and the feel as a short text that can be sent in a chat.</summary>
public static class FfbTuning
{
    private const string Header = "FFB3";

    /// <summary>Same values with German names, from version 0.7.</summary>
    private const string OldHeader = "FFB2";

    /// <summary>The unfiltered forces of the game, only as a reference.</summary>
    public static FfbPreset Original { get; } = new(Loc.T("Original"), Loc.T("Unfiltered, as the game sends it"), new FfbSettings
    {
        Strength = 0.8, LeastForce = 0, Rebuild = false, OwnShare = 0, Damping = 0, WheelDamping = 0, SmoothingMs = 0, MaxForce = 1, ForceCurve = 1,
        VibrationScale = 1,
    });

    public static IReadOnlyList<FfbPreset> Presets { get; } =
    [
        new(Loc.T("Realistic"), Loc.T("The game's forces, recomputed without delay and dropouts"), new FfbSettings()),
        new(Loc.T("Direct"), Loc.T("Like Realistic, only with the game's forces and less damping"), new FfbSettings
        {
            OwnShare = 0, Damping = 0.18, VibrationScale = 1,
        }),
        new(Loc.T("Strong"), Loc.T("Heavy steering, clear forces"), new FfbSettings
        {
            Strength = 0.75, MaxForce = 1, Damping = 0.35, VibrationScale = 0.8,
        }),
        new(Loc.T("Light"), Loc.T("Weak forces, calm"), new FfbSettings
        {
            Strength = 0.35, OwnShare = 0.3, LeastForce = 0.16, SmoothingMs = 30, VibrationScale = 0.4,
        }),
        new(Loc.T("Return to center"), Loc.T("Like Realistic, but the wheel returns to the center more strongly while driving"), new FfbSettings
        {
            OwnShare = 0.45, RollCentering = 1,
        }),
        new(Loc.T("Calm"), Loc.T("Lots of damping, heavily smoothed"), new FfbSettings
        {
            Damping = 0.6, SmoothingMs = 50, VibrationScale = 0.4,
        }),
    ];

    private static readonly (string Key, string OldKey, Func<FfbSettings, double> Get, Func<FfbSettings, double, FfbSettings> Set, double Max)[] Fields =
    [
        ("strength", "staerke", s => s.Strength * 100, (s, v) => s with { Strength = v / 100 }, 100),
        ("steering", "lenkkraft", s => s.SteeringScale * 100, (s, v) => s with { SteeringScale = v / 100 }, 200),
        ("damping", "daempfung", s => s.Damping * 100, (s, v) => s with { Damping = v / 100 }, 100),
        ("wheel-damping", "lenkraddaempfung", s => s.WheelDamping * 100, (s, v) => s with { WheelDamping = v / 100 }, 100),
        ("smoothing", "glaettung", s => s.SmoothingMs, (s, v) => s with { SmoothingMs = (int)v }, 100),
        ("own-share", "eigenanteil", s => s.OwnShare * 100, (s, v) => s with { OwnShare = v / 100 }, 100),
        ("roll-centering", "anfahren", s => s.RollCentering * 100, (s, v) => s with { RollCentering = v / 100 }, 100),
        ("max-force", "hoechstkraft", s => s.MaxForce * 100, (s, v) => s with { MaxForce = v / 100 }, 100),
        ("curve", "mitte", s => s.ForceCurve * 100, (s, v) => s with { ForceCurve = Math.Max(v, 50) / 100 }, 300),
        ("vibration", "vibration", s => s.VibrationScale * 100, (s, v) => s with { VibrationScale = v / 100 }, 200),
        ("spring", "feder", s => s.SpringScale * 100, (s, v) => s with { SpringScale = v / 100 }, 200),
        ("game-damping", "spieldaempfung", s => s.DamperScale * 100, (s, v) => s with { DamperScale = v / 100 }, 200),
        ("game-centering", "zentrierung", s => s.GameCentering * 100, (s, v) => s with { GameCentering = v / 100 }, 100),
        ("rebuild", "modell", s => s.Rebuild ? 1 : 0, (s, v) => s with { Rebuild = v >= 1 }, 1),
        ("delay", "verzoegerung", s => s.DelayMs, (s, v) => s with { DelayMs = (int)v }, 180),
        ("least-force", "mindestkraft", s => s.LeastForce * 100, (s, v) => s with { LeastForce = v / 100 }, 50),
        ("friction", "reibung", s => s.Friction * 100, (s, v) => s with { Friction = v / 100 }, 100),
        ("invert", "umkehren", s => s.InvertForces ? 1 : 0, (s, v) => s with { InvertForces = v >= 1 }, 1),
    ];

    /// <summary>Takes the feel from a preset; the switch and the Xbox settings stay as they are.</summary>
    public static FfbSettings Apply(this FfbSettings current, FfbPreset preset) => preset.Values with
    {
        Enabled = current.Enabled,
        InvertForces = current.InvertForces,
        CenteringPercent = current.CenteringPercent,
        RumbleScale = current.RumbleScale,
    };

    public static string ToText(FfbSettings settings) => Header + " " + string.Join(' ', Fields.Select(f =>
        $"{f.Key}={Math.Round(f.Get(settings)).ToString(CultureInfo.InvariantCulture)}"));

    /// <summary>
    /// Reads a text from <see cref="ToText"/>. Values it does not mention keep their setting.
    /// Returns false, without a partial result, if anything in it is not understood.
    /// </summary>
    public static bool TryParse(string text, FfbSettings current, out FfbSettings result)
    {
        result = current;
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] is not (Header or OldHeader))
        {
            return false;
        }

        var settings = current;
        foreach (var part in parts.Skip(1))
        {
            var pair = part.Split('=');
            var field = Fields.FirstOrDefault(f => (parts[0] == Header ? f.Key : f.OldKey) == pair[0]);
            if (pair.Length != 2 || field.Key is null
                || !int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > field.Max)
            {
                return false;
            }

            settings = field.Set(settings, value);
        }

        result = settings;
        return true;
    }
}
