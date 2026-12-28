namespace FfbWheel.Ffb;

/// <summary>User settings for force feedback.</summary>
public sealed record FfbSettings
{
    /// <summary>
    /// Rises when the values below change their meaning. Settings saved before that are not taken over,
    /// see <see cref="Config.ConfigStore"/>. 2: forces are corrected with <see cref="WheelResponse"/>.
    /// </summary>
    public const int CurrentGeneration = 4;

    public int Generation { get; init; } = CurrentGeneration;

    /// <summary>
    /// Off = the wheel plays no forces at all, neither from games nor from this tool.
    /// For games without a setting of their own.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Strength of the forces this tool plays (Logitech bridge, rumble, tests), 0 .. 1.</summary>
    public double Strength { get; init; } = 0.5;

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

    // The settings below shape forces that come through the Logitech interface.

    /// <summary>Scales the steering force from games, 0 .. 2.</summary>
    public double SteeringScale { get; init; } = 1.0;

    /// <summary>Resistance against the wheel's own movement, computed by this tool, 0 .. 1. Stops swinging.</summary>
    public double Damping { get; init; } = 0.35;

    /// <summary>The same, played by the wheel itself without any delay, 0 .. 1.</summary>
    public double WheelDamping { get; init; }

    /// <summary>Rounds off jumps in the steering force. More also means a later force.</summary>
    public int SmoothingMs { get; init; } = 20;

    /// <summary>
    /// Computes the force for where the wheel is now from the late and coarse steps of the game,
    /// see <see cref="ForceReconstructor"/>.
    /// </summary>
    public bool Rebuild { get; init; } = true;

    /// <summary>How late the game's forces are, for <see cref="Rebuild"/>. 0 = find out while driving.</summary>
    public int DelayMs { get; init; }

    /// <summary>
    /// 0 = the steering force is what the game asks for; 1 = the game only sets how heavy the steering
    /// is, and this tool pulls to the center from where the wheel is right now. Games send few and
    /// coarse steps, this tool computes hundreds of times per second, so more of it feels smoother.
    /// </summary>
    public double OwnShare { get; init; } = 0.2;

    /// <summary>The steering force never gets stronger than this, 0 .. 1.</summary>
    /// <summary>How strongly the wheel turns back when the car pulls away, before the game's own force sets in.</summary>
    public double RollCentering { get; init; } = 0.8;
    public double MaxForce { get; init; } = 0.8;

    /// <summary>Exponent for the steering force: above 1, weak forces get weaker and the center calmer.</summary>
    public double ForceCurve { get; init; } = 1;

    /// <summary>
    /// Lifts weak steering forces to this level, 0 .. 0.5, for wheels that do not move at all below it.
    /// </summary>
    public double LeastForce { get; init; } = 0.12;

    /// <summary>Resistance that does not depend on the speed, like the rubber of standing tires, 0 .. 1.</summary>
    public double Friction { get; init; }

    /// <summary>Scales road, vibration and collision effects from games, 0 .. 2.</summary>
    public double VibrationScale { get; init; } = 0.6;

    /// <summary>A centering spring of this tool's own while a game drives the wheel, 0 .. 1.</summary>
    public double GameCentering { get; init; }
}
