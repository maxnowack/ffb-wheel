namespace FfbWheel.Input;

/// <summary>Where in the wheel's report an axis value comes from.</summary>
public enum AxisSource
{
    None,

    /// <summary>Bytes 0-1, signed (steering).</summary>
    Axis0,

    /// <summary>Bytes 2-3, signed (joystick layout: Y, often combined pedals).</summary>
    Axis1,

    /// <summary>Byte 2 (wheel layout: gas).</summary>
    Byte2,

    /// <summary>Byte 3 (wheel layout: brake).</summary>
    Byte3,

    /// <summary>Byte 4 (throttle).</summary>
    Byte4,

    /// <summary>Byte 7 (rudder).</summary>
    Byte7,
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
    public int Maximum { get; init; } = 255;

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
        Source = AxisSource.Axis0, Minimum = -1920, Maximum = 1920,
    };

    public AxisBinding Gas { get; init; } = new()
    {
        Source = AxisSource.Byte2, Minimum = 0, Maximum = 255, Invert = true,
    };

    public AxisBinding Brake { get; init; } = new()
    {
        Source = AxisSource.Byte3, Minimum = 0, Maximum = 255, Invert = true,
    };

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
