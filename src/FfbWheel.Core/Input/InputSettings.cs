namespace FfbWheel.Input;

/// <summary>Where in the wheel's report an axis value comes from.</summary>
public enum AxisSource
{
    None,
    X,
    Y,
    Z,
    Rx,
    Ry,
    Rz,
    Slider,
}

/// <summary>Which part of an axis' range is used.</summary>
public enum AxisHalf
{
    Full,

    /// <summary>Only values below the center, e.g. gas on a combined pedal axis.</summary>
    LowerHalf,

    /// <summary>Only values above the center, e.g. brake on a combined pedal axis.</summary>
    UpperHalf,
}

/// <summary>How to read one axis from the raw report.</summary>
public sealed record AxisBinding
{
    public AxisSource Source { get; init; }

    public AxisHalf Half { get; init; } = AxisHalf.Full;

    /// <summary>Raw value at one end of the travel.</summary>
    public int Minimum { get; init; }

    /// <summary>Raw value at the other end of the travel.</summary>
    public int Maximum { get; init; } = 32767;

    public bool Invert { get; init; }

    /// <summary>Widen <see cref="Minimum"/>/<see cref="Maximum"/> when the wheel reports values outside them.</summary>
    public bool AutoCalibrate { get; init; } = true;
}

/// <summary>How pedals are presented to games.</summary>
public enum PedalMode
{
    /// <summary>Gas and brake as separate axes (modern games).</summary>
    Separate,

    /// <summary>Gas and brake on one axis (old games).</summary>
    Combined,
}

/// <summary>User settings for reading and shaping the wheel's inputs.</summary>
public sealed record InputSettings
{
    public AxisBinding Steering { get; init; } = new()
    {
        Source = AxisSource.X, Minimum = -32767, Maximum = 32767,
    };

    public AxisBinding Gas { get; init; } = new()
    {
        Source = AxisSource.Z, Minimum = 0, Maximum = 65535,
    };

    public AxisBinding Brake { get; init; } = new()
    {
        Source = AxisSource.Rz, Minimum = 0, Maximum = 65535,
    };

    /// <summary>
    /// Rotation of the wheel from lock to lock, as set with the 270/900 switch on the back of its base.
    /// </summary>
    public int WheelDegrees { get; init; } = 900;

    /// <summary>
    /// Rotation from lock to lock for games that see a Logitech G29 (bridge and adapter). Need for
    /// Speed is easier to drive with less than the full 900 degrees. Force feedback marks the end.
    /// </summary>
    public int GameSteeringDegrees { get; init; } = 540;

    /// <summary>
    /// Rotation that moves the stick of the virtual Xbox controller from end to end. Games tune
    /// gamepad steering for a thumb stick, so the full 900 degrees would feel far too slow.
    /// </summary>
    public int GamepadSteeringDegrees { get; init; } = 270;

    /// <summary>Steering movement around the center that is ignored, 0 .. 0.5.</summary>
    public double SteeringDeadZone { get; init; } = 0.01;

    /// <summary>
    /// 1 = linear. Above 1 the center gets finer (good for gamepad-style steering
    /// in games), below 1 it gets more direct.
    /// </summary>
    public double SteeringCurve { get; init; } = 1.0;

    /// <summary>Multiplies the steering output; above 1 less wheel rotation is needed.</summary>
    public double SteeringSensitivity { get; init; } = 1.0;

    /// <summary>Pedal travel at the start that is ignored, 0 .. 0.5.</summary>
    public double PedalDeadZone { get; init; } = 0.03;

    /// <summary>Pedal travel at the end that already counts as fully pressed, 0 .. 0.5.</summary>
    public double PedalSaturation { get; init; } = 0.03;

    /// <summary>1 = linear, above 1 = finer control at light pressure.</summary>
    public double PedalCurve { get; init; } = 1.0;

    public PedalMode PedalMode { get; init; } = PedalMode.Separate;

    /// <summary>
    /// Maps raw button bits (index) to output buttons (value, 0-based). Missing entries
    /// map 1:1; -1 hides a button.
    /// </summary>
    public int[] ButtonMap { get; init; } = [];
}
