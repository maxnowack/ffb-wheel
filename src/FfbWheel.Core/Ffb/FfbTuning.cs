using System.Globalization;

namespace FfbWheel.Ffb;

/// <summary>A ready-made feel to compare while driving.</summary>
public sealed record FfbPreset(string Name, string Description, FfbSettings Values);

/// <summary>Presets, and the feel as a short text that can be sent in a chat.</summary>
public static class FfbTuning
{
    private const string Header = "FFB2";

    /// <summary>The unfiltered forces of the game, only as a reference.</summary>
    public static FfbPreset Original { get; } = new("Original", "Ungefiltert, wie das Spiel es schickt", new FfbSettings
    {
        Strength = 0.8, LeastForce = 0, Rebuild = false, OwnShare = 0, Damping = 0, WheelDamping = 0, SmoothingMs = 0, MaxForce = 1, ForceCurve = 1,
        VibrationScale = 1,
    });

    public static IReadOnlyList<FfbPreset> Presets { get; } =
    [
        new("Realistisch", "Kräfte des Spiels, ohne Verzögerung und Aussetzer neu berechnet", new FfbSettings()),
        new("Direkt", "Wie Realistisch, nur mit den Kräften des Spiels und weniger Dämpfung", new FfbSettings
        {
            OwnShare = 0, Damping = 0.18, VibrationScale = 1,
        }),
        new("Kräftig", "Schwere Lenkung, deutliche Kräfte", new FfbSettings
        {
            Strength = 0.75, MaxForce = 1, Damping = 0.35, VibrationScale = 0.8,
        }),
        new("Leicht", "Schwache Kräfte, ruhig", new FfbSettings
        {
            Strength = 0.35, OwnShare = 0.3, LeastForce = 0.16, SmoothingMs = 30, VibrationScale = 0.4,
        }),
        new("Zur Mitte", "Wie Realistisch, das Lenkrad stellt sich beim Fahren stärker zurück", new FfbSettings
        {
            OwnShare = 0.45, RollCentering = 1,
        }),
        new("Ruhig", "Viel Dämpfung, stark geglättet", new FfbSettings
        {
            Damping = 0.6, SmoothingMs = 50, VibrationScale = 0.4,
        }),
    ];

    private static readonly (string Key, Func<FfbSettings, double> Get, Func<FfbSettings, double, FfbSettings> Set, double Max)[] Fields =
    [
        ("staerke", s => s.Strength * 100, (s, v) => s with { Strength = v / 100 }, 100),
        ("lenkkraft", s => s.SteeringScale * 100, (s, v) => s with { SteeringScale = v / 100 }, 200),
        ("daempfung", s => s.Damping * 100, (s, v) => s with { Damping = v / 100 }, 100),
        ("lenkraddaempfung", s => s.WheelDamping * 100, (s, v) => s with { WheelDamping = v / 100 }, 100),
        ("glaettung", s => s.SmoothingMs, (s, v) => s with { SmoothingMs = (int)v }, 100),
        ("eigenanteil", s => s.OwnShare * 100, (s, v) => s with { OwnShare = v / 100 }, 100),
        ("anfahren", s => s.RollCentering * 100, (s, v) => s with { RollCentering = v / 100 }, 100),
        ("hoechstkraft", s => s.MaxForce * 100, (s, v) => s with { MaxForce = v / 100 }, 100),
        ("mitte", s => s.ForceCurve * 100, (s, v) => s with { ForceCurve = Math.Max(v, 50) / 100 }, 300),
        ("vibration", s => s.VibrationScale * 100, (s, v) => s with { VibrationScale = v / 100 }, 200),
        ("feder", s => s.SpringScale * 100, (s, v) => s with { SpringScale = v / 100 }, 200),
        ("spieldaempfung", s => s.DamperScale * 100, (s, v) => s with { DamperScale = v / 100 }, 200),
        ("zentrierung", s => s.GameCentering * 100, (s, v) => s with { GameCentering = v / 100 }, 100),
        ("modell", s => s.Rebuild ? 1 : 0, (s, v) => s with { Rebuild = v >= 1 }, 1),
        ("verzoegerung", s => s.DelayMs, (s, v) => s with { DelayMs = (int)v }, 180),
        ("mindestkraft", s => s.LeastForce * 100, (s, v) => s with { LeastForce = v / 100 }, 50),
        ("reibung", s => s.Friction * 100, (s, v) => s with { Friction = v / 100 }, 100),
        ("umkehren", s => s.InvertForces ? 1 : 0, (s, v) => s with { InvertForces = v >= 1 }, 1),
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
        if (parts.Length < 2 || parts[0] != Header)
        {
            return false;
        }

        var settings = current;
        foreach (var part in parts.Skip(1))
        {
            var pair = part.Split('=');
            var field = Fields.FirstOrDefault(f => f.Key == pair[0]);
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
