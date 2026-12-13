namespace FfbWheel.Ffb;

/// <summary>
/// Converts the direction of a DirectInput / USB PID effect into the part that acts
/// on the steering axis.
/// </summary>
public static class FfbDirection
{
    /// <summary>Bit in "axes enabled / direction enable" that says a direction is set.</summary>
    public const byte DirectionEnableBit = 0x04;

    /// <summary>
    /// Returns -1 .. 1: how much of the force pushes along the steering axis
    /// (positive = to the right).
    /// </summary>
    /// <param name="polar">Direction given as an angle (otherwise as X/Y).</param>
    /// <param name="polarDirection">Angle, 0 .. <paramref name="polarFullCircle"/> = 0 .. 360°, 0 = north.</param>
    /// <param name="cartesianX">X component when not polar.</param>
    /// <param name="cartesianY">Y component when not polar.</param>
    /// <param name="axesEnabled">Axes enable / direction enable bits of the effect report.</param>
    /// <param name="polarFullCircle">Value that corresponds to 360°.</param>
    public static double SteeringFactor(
        bool polar,
        int polarDirection,
        int cartesianX,
        int cartesianY,
        byte axesEnabled,
        int polarFullCircle = 0x8000)
    {
        // Without a direction the game addresses the axes directly; the sign of the
        // magnitude is the direction.
        if ((axesEnabled & DirectionEnableBit) == 0)
        {
            return 1;
        }

        double factor;
        if (polar)
        {
            var radians = polarDirection / (double)polarFullCircle * 2 * Math.PI;
            factor = Math.Sin(radians);
        }
        else
        {
            var length = Math.Sqrt((double)cartesianX * cartesianX + (double)cartesianY * cartesianY);
            factor = length < 1e-9 ? 1 : cartesianX / length;
        }

        // A direction straight up/down only makes sense on a second axis. A wheel has
        // just one, so a game doing that most likely meant the steering axis.
        return Math.Abs(factor) < 0.01 ? 1 : Math.Clamp(factor, -1, 1);
    }
}
