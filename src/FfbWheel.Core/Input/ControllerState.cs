namespace FfbWheel.Input;

/// <summary>The wheel's state after calibration and shaping, ready for virtual controllers.</summary>
public sealed record ControllerState
{
    public static readonly ControllerState Neutral = new();

    /// <summary>-1 (full left) .. 1 (full right).</summary>
    public double Steering { get; init; }

    /// <summary>0 .. 1</summary>
    public double Gas { get; init; }

    /// <summary>0 .. 1</summary>
    public double Brake { get; init; }

    /// <summary>
    /// Both pedals on one axis: -1 = full gas, 0 = none or both equally, 1 = full brake.
    /// </summary>
    public double CombinedPedals => Math.Clamp(Brake - Gas, -1, 1);

    /// <summary>Bit n = output button n (0-based).</summary>
    public uint Buttons { get; init; }

    /// <summary>-1 = centered, 0 = up, then clockwise in 45° steps (1 = up-right ... 7 = up-left).</summary>
    public int Hat { get; init; } = -1;

    public PedalMode PedalMode { get; init; }

    public bool IsPressed(int button) => button is >= 0 and < 32 && (Buttons & (1u << button)) != 0;
}
