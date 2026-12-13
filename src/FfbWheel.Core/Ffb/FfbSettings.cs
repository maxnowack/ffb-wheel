namespace FfbWheel.Ffb;

/// <summary>User settings for force feedback.</summary>
public sealed record FfbSettings
{
    /// <summary>Overall strength of all forces, 0 .. 1.</summary>
    public double Strength { get; init; } = 0.8;

    /// <summary>
    /// Flips constant and periodic forces left/right, in case the wheel pushes
    /// the wrong way. Spring and damper forces are not affected.
    /// </summary>
    public bool InvertForces { get; init; }

    /// <summary>
    /// Direction byte sent with constant and periodic forces. 0x40 follows the Linux
    /// driver; only change it if forces act on the wrong axis.
    /// </summary>
    public byte DirectionByte { get; init; } = 0x40;

    /// <summary>Centering spring while no game uses force feedback, 0 .. 100 %.</summary>
    public int IdleCenteringPercent { get; init; } = 30;

    /// <summary>Centering spring while a game uses force feedback, 0 .. 100 %.</summary>
    public int GameCenteringPercent { get; init; }

    /// <summary>Scales spring effects from games, 0 .. 2.</summary>
    public double SpringScale { get; init; } = 1.0;

    /// <summary>Scales damper, friction and inertia effects from games, 0 .. 2.</summary>
    public double DamperScale { get; init; } = 1.0;

    /// <summary>Scales rumble when acting as an Xbox controller, 0 .. 2.</summary>
    public double RumbleScale { get; init; } = 1.0;
}
