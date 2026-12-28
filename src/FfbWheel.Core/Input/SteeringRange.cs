using FfbWheel.Wheel;

namespace FfbWheel.Input;

/// <summary>Converts between the wheel's rotation and the rotation a game should react to.</summary>
public static class SteeringRange
{
    /// <summary>
    /// Rotation past the limit over which the end stop builds up to full force. A sudden full force
    /// would hit the driver's hands and make the wheel bounce.
    /// </summary>
    public const double StopRampDegrees = 12;

    /// <summary>
    /// Scales steering (-1 .. 1 over <paramref name="wheelDegrees"/>) so that full lock is already
    /// reached after <paramref name="outputDegrees"/> of rotation.
    /// </summary>
    public static double Scale(double steering, int wheelDegrees, int outputDegrees) =>
        Math.Clamp(steering * wheelDegrees / Math.Max(outputDegrees, 1), -1, 1);

    /// <summary>
    /// Where the wheel really is, -1 (left) .. 1 (right), without the user's curve, sensitivity or inversion.
    /// </summary>
    public static double Position(WheelInputReport report, AxisBinding steering)
    {
        if (steering.Source == AxisSource.None)
        {
            return 0;
        }

        var center = (steering.Minimum + steering.Maximum) / 2.0;
        var half = Math.Max((steering.Maximum - steering.Minimum) / 2.0, 1);
        return Math.Clamp((report.Axis((int)steering.Source - 1) - center) / half, -1, 1);
    }

    /// <summary>
    /// Force of the end stop at <paramref name="limitDegrees"/>, -10000 .. 10000. Positive pushes
    /// right, so it always points back to the center.
    /// </summary>
    public static int StopForce(double steering, int wheelDegrees, int limitDegrees)
    {
        if (limitDegrees >= wheelDegrees)
        {
            return 0; // the wheel's own stop is there
        }

        var past = (Math.Abs(steering) * wheelDegrees - limitDegrees) / 2;
        return -Math.Sign(steering) * (int)Math.Round(Math.Clamp(past / StopRampDegrees, 0, 1) * 10000);
    }
}
