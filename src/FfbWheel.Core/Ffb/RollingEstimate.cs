namespace FfbWheel.Ffb;

/// <summary>
/// Estimates how fast the car rolls: 0 = stands, 1 = fast enough for the full self-centering of the tires.
/// No game tells its speed, but Need for Speed gives it away: at a standstill it sends a strong damper
/// and hardly any spring, and blends to the opposite within the first meters. As soon as the wheels
/// of the standing car rest, it falls back to "strong spring, no damper", up to ten times per second.
/// That fallback says nothing about the speed and must not be played.
/// </summary>
public sealed class RollingEstimate
{
    private const double GasPerSecond = 1.5, BrakePerSecond = 1.0, DragPerSecond = 0.1;
    /// <summary>
    /// In a turn, tires without any force for this long do not roll, unless the driver accelerates: with a lot
    /// of steering and throttle, Payback sends no tire force for seconds, although the car moves.
    /// </summary>
    private const double QuietMs = 700;
    private const double TurnedDegrees = 20;

    private bool _known;
    private double _standingDamper = 0.3;
    private double _lastForceMs = double.NegativeInfinity;
    /// <summary>The last time that the game showed a rolling car.</summary>
    private double _lastSignMs = double.NegativeInfinity;
    private double _lastMs = double.NaN;

    /// <summary>Whether the game shows the speed at all.</summary>
    public bool Known => _known;

    /// <summary>1 until the game has shown that it sends the damper of a standing car.</summary>
    public double Value { get; private set; } = 1;

    public double Step(double tireForce, double damper, double gas, double brake, double degrees, double nowMs)
    {
        var dt = double.IsNaN(_lastMs) ? 0 : Math.Clamp(nowMs - _lastMs, 0, 100);
        _lastMs = nowMs;
        if (tireForce != 0)
        {
            _lastForceMs = _lastSignMs = nowMs;
        }

        if (damper >= 0.15)
        {
            _known = true;
            _standingDamper = Math.Max(_standingDamper, damper);
        }

        if (!_known)
        {
            return Value;
        }

        if (damper > 0)
        {
            // With throttle the car is about to roll, even if the game still shows it standing.
            var shown = Math.Max(Math.Clamp(1 - damper / _standingDamper, 0, 1), gas > 0.1 && brake < 0.1 ? 0.35 * gas : 0);
            Value += dt / (80 + dt) * (shown - Value);
            if (shown > 0.05)
            {
                _lastSignMs = nowMs;
            }
        }
        else if (nowMs - _lastForceMs < 150)
        {
            Value += dt / 400; // tires only push while they roll
        }
        else if (gas < 0.1 && nowMs - _lastSignMs > QuietMs && Math.Abs(degrees) > TurnedDegrees)
        {
            Value -= dt / 1000;
        }
        else
        {
            Value += (gas * GasPerSecond - brake * BrakePerSecond - DragPerSecond) * dt / 1000;
        }

        return Value = Math.Clamp(Value, 0, 1);
    }

    public void Reset()
    {
        _known = false;
        _standingDamper = 0.3;
        _lastForceMs = _lastSignMs = double.NegativeInfinity;
        _lastMs = double.NaN;
        Value = 1;
    }
}
