using FfbWheel.IForce;

namespace FfbWheel.Input;

/// <summary>
/// Turns raw wheel reports into a <see cref="ControllerState"/>: picks the right
/// bytes, calibrates, applies dead zones and curves, and remaps buttons.
/// </summary>
public sealed class InputProcessor
{
    private readonly Lock _lock = new();
    private InputSettings _settings;
    private AxisBinding _steering;
    private AxisBinding _gas;
    private AxisBinding _brake;

    public InputProcessor(InputSettings settings)
    {
        _settings = settings;
        _steering = settings.Steering;
        _gas = settings.Gas;
        _brake = settings.Brake;
    }

    /// <summary>Raised when auto-calibration widened an axis range (so it can be saved).</summary>
    public event Action<InputSettings>? CalibrationChanged;

    /// <summary>Current settings including calibration learned so far.</summary>
    public InputSettings Settings
    {
        get
        {
            lock (_lock)
            {
                return _settings with { Steering = _steering, Gas = _gas, Brake = _brake };
            }
        }
    }

    public void UpdateSettings(InputSettings settings)
    {
        lock (_lock)
        {
            _settings = settings;
            _steering = settings.Steering;
            _gas = settings.Gas;
            _brake = settings.Brake;
        }
    }

    /// <summary>
    /// Starts a fresh calibration from the current position: afterwards turn the wheel
    /// to both stops and press each pedal fully once. Pedals must be released and the
    /// wheel centered when this is called.
    /// </summary>
    public void StartCalibration(IForceInputReport current)
    {
        lock (_lock)
        {
            _steering = Collapse(_steering, current);
            _gas = Collapse(_gas, current);
            _brake = Collapse(_brake, current);
        }

        static AxisBinding Collapse(AxisBinding binding, IForceInputReport report)
        {
            var raw = ReadRaw(report, binding.Source);
            return binding with { Minimum = raw, Maximum = raw, AutoCalibrate = true };
        }
    }

    public ControllerState Process(IForceInputReport report)
    {
        InputSettings? changed = null;
        ControllerState state;

        lock (_lock)
        {
            var calibrationChanged = false;
            var steering = ReadSigned(report, ref _steering, ref calibrationChanged);
            var gas = ReadUnsigned(report, ref _gas, ref calibrationChanged);
            var brake = ReadUnsigned(report, ref _brake, ref calibrationChanged);

            state = new ControllerState
            {
                Steering = ShapeSteering(steering),
                Gas = ShapePedal(gas),
                Brake = ShapePedal(brake),
                Buttons = MapButtons(report.Buttons),
                Hat = report.Hat,
                PedalMode = _settings.PedalMode,
            };

            if (calibrationChanged)
            {
                changed = _settings with { Steering = _steering, Gas = _gas, Brake = _brake };
            }
        }

        if (changed is not null)
        {
            CalibrationChanged?.Invoke(changed);
        }

        return state;
    }

    internal static int ReadRaw(IForceInputReport report, AxisSource source) => source switch
    {
        AxisSource.Axis0 => report.Axis0,
        AxisSource.Axis1 => report.Axis1,
        AxisSource.Byte2 => report.Byte2,
        AxisSource.Byte3 => report.Byte3,
        AxisSource.Byte4 => report.Byte4,
        AxisSource.Byte7 => report.Byte7,
        _ => 0,
    };

    /// <summary>Returns -1 .. 1 relative to the center of the calibrated range.</summary>
    private static double ReadSigned(IForceInputReport report, ref AxisBinding binding, ref bool changed)
    {
        if (binding.Source == AxisSource.None)
        {
            return 0;
        }

        var raw = ReadRaw(report, binding.Source);
        Calibrate(ref binding, raw, ref changed);

        var center = (binding.Minimum + binding.Maximum) / 2.0;
        var halfRange = Math.Max((binding.Maximum - binding.Minimum) / 2.0, 1);
        var value = Math.Clamp((raw - center) / halfRange, -1, 1);
        return binding.Invert ? -value : value;
    }

    /// <summary>Returns 0 .. 1.</summary>
    private static double ReadUnsigned(IForceInputReport report, ref AxisBinding binding, ref bool changed)
    {
        if (binding.Source == AxisSource.None)
        {
            return 0;
        }

        var raw = ReadRaw(report, binding.Source);
        Calibrate(ref binding, raw, ref changed);

        double value;
        switch (binding.Half)
        {
            case AxisHalf.LowerHalf:
            case AxisHalf.UpperHalf:
            {
                var center = (binding.Minimum + binding.Maximum) / 2.0;
                var halfRange = Math.Max((binding.Maximum - binding.Minimum) / 2.0, 1);
                var signed = Math.Clamp((raw - center) / halfRange, -1, 1);
                if (binding.Invert)
                {
                    signed = -signed;
                }

                value = binding.Half == AxisHalf.LowerHalf ? Math.Max(-signed, 0) : Math.Max(signed, 0);
                return value;
            }

            default:
            {
                var range = Math.Max(binding.Maximum - binding.Minimum, 1);
                value = Math.Clamp((raw - binding.Minimum) / (double)range, 0, 1);
                return binding.Invert ? 1 - value : value;
            }
        }
    }

    private static void Calibrate(ref AxisBinding binding, int raw, ref bool changed)
    {
        if (!binding.AutoCalibrate)
        {
            return;
        }

        if (raw < binding.Minimum)
        {
            binding = binding with { Minimum = raw };
            changed = true;
        }
        else if (raw > binding.Maximum)
        {
            binding = binding with { Maximum = raw };
            changed = true;
        }
    }

    private double ShapeSteering(double value)
    {
        var magnitude = Math.Abs(value);
        var deadZone = Math.Clamp(_settings.SteeringDeadZone, 0, 0.5);
        if (magnitude <= deadZone)
        {
            return 0;
        }

        magnitude = (magnitude - deadZone) / (1 - deadZone);
        magnitude = Math.Pow(magnitude, Math.Clamp(_settings.SteeringCurve, 0.2, 5));
        magnitude = Math.Min(magnitude * Math.Clamp(_settings.SteeringSensitivity, 0.1, 10), 1);
        return Math.CopySign(magnitude, value);
    }

    private double ShapePedal(double value)
    {
        var deadZone = Math.Clamp(_settings.PedalDeadZone, 0, 0.5);
        var saturation = Math.Clamp(_settings.PedalSaturation, 0, 0.5);
        var usable = 1 - deadZone - saturation;
        if (usable <= 0)
        {
            return value > 0.5 ? 1 : 0;
        }

        var normalized = Math.Clamp((value - deadZone) / usable, 0, 1);
        return Math.Pow(normalized, Math.Clamp(_settings.PedalCurve, 0.2, 5));
    }

    private uint MapButtons(int raw)
    {
        uint result = 0;
        var map = _settings.ButtonMap;
        for (var bit = 0; bit < 12; bit++)
        {
            if ((raw & (1 << bit)) == 0)
            {
                continue;
            }

            var target = bit < map.Length ? map[bit] : bit;
            if (target is >= 0 and < 32)
            {
                result |= 1u << target;
            }
        }

        return result;
    }
}
