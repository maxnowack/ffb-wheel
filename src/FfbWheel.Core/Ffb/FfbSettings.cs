namespace FfbWheel.Ffb;

/// <summary>User settings for force feedback.</summary>
public sealed record FfbSettings
{
    /// <summary>Strength of the forces this tool plays (Logitech bridge, rumble, tests), 0 .. 1.</summary>
    public double Strength { get; init; } = 0.8;

    /// <summary>
    /// Flips constant and periodic forces left/right, in case the wheel pushes
    /// the wrong way. Spring and damper forces are not affected.
    /// </summary>
    public bool InvertForces { get; init; }

    /// <summary>Centering spring while games see an Xbox controller, 0 .. 100 %.</summary>
    public int CenteringPercent { get; init; } = 30;

    /// <summary>Scales spring effects from games, 0 .. 2.</summary>
    public double SpringScale { get; init; } = 1.0;

    /// <summary>Scales damper, friction and inertia effects from games, 0 .. 2.</summary>
    public double DamperScale { get; init; } = 1.0;

    /// <summary>Scales rumble when acting as an Xbox controller, 0 .. 2.</summary>
    public double RumbleScale { get; init; } = 1.0;
}
