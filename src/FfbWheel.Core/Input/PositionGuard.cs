namespace FfbWheel.Input;

/// <summary>
/// The FR-Force sometimes miscounts its position by 17° and corrects that all at once when it passes
/// the center (13 times in 11 minutes of driving). A jump like that is no movement: taken for one, it
/// looks like 1500 °/s and the damping kicks the wheel. This hides the jump and moves over to the new
/// position slowly.
/// </summary>
public sealed class PositionGuard
{
    /// <summary>More than the last speed explains by this much is a jump.</summary>
    private const double JumpDegrees = 9;

    /// <summary>Anything beyond is no miscount, for example the first report after a break.</summary>
    private const double LargestJump = 90;

    /// <summary>How fast the difference disappears, in degrees per second.</summary>
    private const double CatchUpSpeed = 25;

    private const double FastestDegreesPerMs = 1;

    private double _raw = double.NaN;
    private double _ms;
    private double _speed;
    private double _offset;

    public int Jumps { get; private set; }

    /// <summary>What to add to the reported position to get a continuous one.</summary>
    public double Offset => _offset;

    /// <summary>Takes the position the wheel reports and returns the one to use.</summary>
    public double Filter(double degrees, double nowMs)
    {
        if (double.IsNaN(_raw))
        {
            (_raw, _ms) = (degrees, nowMs);
            return degrees;
        }

        var dt = Math.Max(nowMs - _ms, 0);
        var change = degrees - _raw;
        _offset -= Math.Sign(_offset) * Math.Min(Math.Abs(_offset), Math.Max(CatchUpSpeed, Math.Abs(_offset) * 1.5) * dt / 1000);
        // The wheel only reports while it moves: after a pause the old speed means nothing.
        var expected = dt <= 40 ? _speed * dt : 0;
        var jump = Math.Abs(change - expected);
        if (jump > LargestJump)
        {
            (_offset, _speed) = (0, 0);
        }
        else if (jump > Math.Min(5 + 0.3 * dt, JumpDegrees))
        {
            Jumps++;
            _offset += expected - change;
        }
        else if (dt >= 0.5)
        {
            var share = Math.Min(dt / 8, 1);
            _speed += share * (Math.Clamp(change / dt, -FastestDegreesPerMs, FastestDegreesPerMs) - _speed);
        }
        else
        {
            return degrees + _offset; // reports that piled up: the next one covers this movement, too
        }

        (_raw, _ms) = (degrees, nowMs);
        return degrees + _offset;
    }
}
