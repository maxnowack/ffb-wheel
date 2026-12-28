namespace FfbWheel.Ffb;

/// <summary>A spring as a game asks for it: center in degrees, coefficient and highest force 0 .. 1.</summary>
public readonly record struct GameSpring(double Center, double Coefficient, double Most)
{
    public double Force(double degrees, double fullDegrees) =>
        -Math.Clamp((degrees - Center) / fullDegrees * Coefficient, -Most, Most);
}

/// <summary>
/// Shapes the steering force of a game before it reaches the wheel. A game computes the force from
/// where the wheel was a few frames ago. A strong and light wheel has moved on by then, so the force
/// throws it past the center, the game answers with the opposite force, and the wheel swings from
/// side to side. Resistance against the wheel's own movement takes the energy out of that swing.
///
/// Forces are -1 .. 1, positive pushes right. Thread-safe.
/// </summary>
public sealed class SteeringForceShaper
{
    /// <summary>At this speed (degrees per second) full damping resists with full force.</summary>
    public const double FullDampingSpeed = 500;

    /// <summary>Slower movements are not damped, so that sensor noise cannot be felt.</summary>
    private const double SpeedDeadBand = 8;

    /// <summary>
    /// The wheel counts in steps of 0.17°, so the speed is the slope through all positions of this time.
    /// </summary>
    private const double SpeedWindowMs = 20;

    /// <summary>
    /// Payback drops its steering force to zero for a moment more than once per second and then goes on
    /// where it was. Up to this time the last force stays, afterwards it fades out.
    /// </summary>
    private const double DropoutHoldMs = 150;

    private const double DropoutEndMs = 350;

    private const double DropoutForce = 0.05;

    /// <summary>The spring of a game reaches its coefficient at this rotation, its full lock.</summary>
    private const double SpringDegrees = 270;

    /// <summary>Fastest change of the steering force per second, so that nothing hits the hands.</summary>
    private const double FastestChange = 7;

    /// <summary>Rotation from the center at which this tool's own centering reaches the full weight.</summary>
    private const double MostResistance = 0.45;
    private const double CrashChange = 2.5;
    /// <summary>Tires that turn on the spot scrub over the asphalt.</summary>
    private const double StandingDamping = 0.25, StandingFriction = 0.12;
    private const double OwnFullDegrees = 90;

    /// <summary>How quickly the weight of the own centering follows the game.</summary>
    private const double WeightFilterMs = 200;

    /// <summary>The own centering never disappears completely.</summary>
    private const double LeastWeight = 0.15;

    /// <summary>New settings fade in, so that switching while driving does not jerk the wheel.</summary>
    private const double FadeMs = 400;

    /// <summary>Without reports for this long, the wheel counts as standing still.</summary>
    private const double StaleMs = 60;

    private readonly Lock _lock = new();
    private double _degrees;
    private double _speed;
    private double _positionMs = double.NaN;
    private double _force;
    private readonly Queue<(double Ms, double Degrees)> _positions = [];
    private double _heldForce;
    private double _zeroSinceMs = double.NaN;
    private double _wanted;
    private double _stepMs = double.NaN;
    private readonly ForceReconstructor _reconstructor = new();
    private double _weight;
    private readonly RollingEstimate _rolling = new();
    private double _gas, _brake;
    private double _calmUntilMs = double.NegativeInfinity;
    private int _reports;
    private double _rebuilt;
    private double _fadeStartMs;
    private FfbSettings? _settings;

    public double Degrees
    {
        get { lock (_lock) return _degrees; }
    }

    /// <summary>Degrees per second, positive turns right.</summary>
    public double Speed
    {
        get { lock (_lock) return _speed; }
    }

    /// <summary>State of the model: rebuilt force, force per degree, delay found.</summary>
    public (double Rebuilt, double Stiffness, double DelayMs) Model
    {
        get { lock (_lock) return (_rebuilt, _reconstructor.Stiffness, _reconstructor.DelayMs); }
    }

    public int Reports => Volatile.Read(ref _reports);

    /// <summary>Reports where the wheel is, for every input report.</summary>
    public double Rolling
    {
        get { lock (_lock) return _rolling.Value; }
    }

    /// <summary>What the driver does with the pedals, 0 .. 1.</summary>
    public void Pedals(double gas, double brake)
    {
        lock (_lock)
        {
            (_gas, _brake) = (gas, brake);
        }
    }

    /// <summary>For a moment after a collision the game's force jumps around; follow it only slowly.</summary>
    public void Crashed(double nowMs)
    {
        lock (_lock)
        {
            _calmUntilMs = nowMs + 500;
        }
    }

    public void Moved(double degrees, double nowMs)
    {
        Interlocked.Increment(ref _reports);
        lock (_lock)
        {
            var dt = nowMs - _positionMs;
            if (dt < 0.5)
            {
                return; // reports that piled up: the next one covers this movement, too
            }

            if (double.IsNaN(dt) || dt > StaleMs)
            {
                _positions.Clear();
            }

            _degrees = degrees;
            _positionMs = nowMs;
            Track(nowMs);
        }
    }

    private void Track(double nowMs)
    {
        _positions.Enqueue((nowMs, _degrees));
        while (nowMs - _positions.Peek().Ms > SpeedWindowMs)
        {
            _positions.Dequeue();
        }

        if (_positions.Count < 3)
        {
            _speed = 0;
            return;
        }

        double ms = 0, degrees = 0, square = 0, product = 0;
        foreach (var p in _positions)
        {
            ms += p.Ms - nowMs;
            degrees += p.Degrees;
        }

        ms /= _positions.Count;
        degrees /= _positions.Count;
        foreach (var p in _positions)
        {
            var x = p.Ms - nowMs - ms;
            square += x * x;
            product += x * (p.Degrees - degrees);
        }

        _speed = product / square * 1000;
    }

    /// <summary>Returns the force without a short dropout, and how much of it is left.</summary>
    private (double Force, double Left) WithoutDropout(double force, double nowMs)
    {
        if (force != 0)
        {
            _heldForce = force;
            _zeroSinceMs = double.NaN;
            return (force, 1);
        }

        if (Math.Abs(_heldForce) < DropoutForce)
        {
            return (0, 1);
        }

        if (double.IsNaN(_zeroSinceMs))
        {
            _zeroSinceMs = nowMs;
        }

        var left = Math.Clamp((DropoutEndMs - (nowMs - _zeroSinceMs)) / (DropoutEndMs - DropoutHoldMs), 0, 1);
        if (left <= 0)
        {
            _heldForce = 0;
        }

        return (_heldForce, left);
    }

    /// <summary>Returns the force to play now for the force the game asks for.</summary>
    /// <param name="spring">Spring the game plays at the same time.</param>
    /// <param name="gameDamper">Resistance the game asks for, 0 .. 1.</param>
    public double Step(double gameForce, FfbSettings settings, double nowMs, GameSpring spring = default, double gameDamper = 0)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(settings, _settings))
            {
                _settings = settings;
                _fadeStartMs = nowMs;
            }

            var dt = double.IsNaN(_stepMs) ? 0 : Math.Max(nowMs - _stepMs, 0);
            _stepMs = nowMs;
            if (_positions.Count > 0 && nowMs - _positions.Last().Ms >= 4)
            {
                Track(nowMs); // no report: the wheel stands still
            }

            var (steady, left) = WithoutDropout(gameForce, nowMs);
            var requested = steady * (settings.InvertForces ? -1 : 1);
            // Always computed, so that the recording shows it for every version.
            _rebuilt = _reconstructor.Step(_degrees, requested, nowMs, settings.SmoothingMs, settings.DelayMs,
                hold: gameForce == 0 && steady != 0) * left;
            var source = settings.Rebuild ? _rebuilt : requested * left;
            var game = Math.Sign(source)
                         * Math.Pow(Math.Min(Math.Abs(source), 1), Math.Clamp(settings.ForceCurve, 0.5, 4));
            var rolling = _rolling.Step(gameForce, gameDamper, _gas, _brake, _degrees, nowMs);
            _weight += dt / (WeightFilterMs + dt) * (Math.Abs(game) - _weight);
            var own = -Math.Clamp(_degrees / OwnFullDegrees, -1, 1) * Math.Max(_weight, LeastWeight * rolling);
            // Pulling away: the game's tires only push after about a second. Until then the wheel comes back
            // by itself, the more it is turned, the faster the car rolls and the harder it accelerates.
            var rollOut = -Math.Clamp(_degrees / OwnFullDegrees, -1, 1) * settings.RollCentering * (_rolling.Known ? rolling : 0) * (0.4 + 0.6 * _gas)
                          * (1 - Math.Min(_weight / 0.3, 1));
            var share = Math.Clamp(settings.OwnShare, 0, 1);
            var wanted = ((game * (1 - share) + own * share) * settings.SteeringScale + Stronger(rollOut, spring.Force(_degrees, SpringDegrees) * settings.SpringScale * rolling))
                         * Math.Clamp(settings.Strength, 0, 1);
            var limit = Math.Clamp(settings.MaxForce, 0, 1);
            wanted = Math.Clamp(wanted, -limit, limit);
            var most = (nowMs < _calmUntilMs ? CrashChange : FastestChange) * dt / 1000;
            wanted = _wanted = Math.Clamp(wanted, _wanted - most, _wanted + most);

            // The model smooths by itself, without delaying the reaction to the wheel.
            _force = settings.SmoothingMs <= 0 || settings.Rebuild ? wanted : _force + dt / (settings.SmoothingMs + dt) * (wanted - _force);

            var speed = nowMs - _positionMs <= StaleMs ? _speed : 0;
            var moving = Math.Sign(speed) * Math.Max(Math.Abs(speed) - SpeedDeadBand, 0);
            var resistance = -Math.Clamp(settings.Damping + (1 - rolling) * StandingDamping * settings.DamperScale, 0, 1) * moving / FullDampingSpeed;
            var fade = Math.Clamp((nowMs - _fadeStartMs) / FadeMs, 0, 1);
            var played = _force * fade;
            if (settings.LeastForce > 0)
            {
                // Rises quickly but not suddenly, or the wheel would chatter around the center.
                played += Math.Clamp(settings.LeastForce, 0, 0.5) * Math.Tanh(played / 0.04) * (1 - Math.Abs(played));
            }

            resistance -= Math.Clamp(settings.Friction + (1 - rolling) * StandingFriction, 0, 1) * Math.Tanh(speed / 40);
            // More would feel like a blocked wheel when it is turned quickly.
            resistance = Math.Clamp(resistance, -MostResistance, MostResistance);
            return Math.Clamp(played + resistance, -1, 1);
        }
    }

    /// <summary>Forgets the force of the last game.</summary>
    /// <summary>Two reasons to turn back to the center do not add up.</summary>
    private static double Stronger(double a, double b) => a * b <= 0 ? a + b : Math.Abs(a) > Math.Abs(b) ? a : b;

    public void Reset()
    {
        lock (_lock)
        {
            _force = 0;
            _wanted = 0;
            _heldForce = 0;
            _zeroSinceMs = double.NaN;
            _weight = 0;
            _rolling.Reset();
            _calmUntilMs = double.NegativeInfinity;
            _rebuilt = 0;
            _reconstructor.Reset();
            _settings = null;
            _stepMs = double.NaN;
        }
    }
}
