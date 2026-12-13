using FfbWheel.IForce;
using FfbWheel.Input;

namespace FfbWheel.Core.Tests;

public class InputProcessorTests
{
    private static IForceInputReport Wheel(short steering, byte gas, byte brake, int buttons = 0, int hat = 0xF)
    {
        var payload = new byte[7];
        payload[0] = (byte)(steering & 0xFF);
        payload[1] = (byte)((steering >> 8) & 0xFF);
        payload[2] = gas;
        payload[3] = brake;
        payload[5] = (byte)(buttons & 0xFF);
        payload[6] = (byte)(((buttons >> 8) & 0x0F) | (hat << 4));
        return new IForceInputReport { ReportId = 0x03, Payload = payload };
    }

    private static readonly InputSettings Linear = new()
    {
        SteeringDeadZone = 0,
        PedalDeadZone = 0,
        PedalSaturation = 0,
    };

    [Fact]
    public void Default_wheel_layout()
    {
        var processor = new InputProcessor(Linear);

        var state = processor.Process(Wheel(1920, gas: 0, brake: 255));
        Assert.Equal(1, state.Steering, 3);
        Assert.Equal(1, state.Gas, 3);   // raw 0 = fully pressed
        Assert.Equal(0, state.Brake, 3); // raw 255 = released

        state = processor.Process(Wheel(-960, gas: 255, brake: 0));
        Assert.Equal(-0.5, state.Steering, 3);
        Assert.Equal(0, state.Gas, 3);
        Assert.Equal(1, state.Brake, 3);
    }

    [Fact]
    public void Steering_dead_zone_and_sensitivity()
    {
        var processor = new InputProcessor(Linear with { SteeringDeadZone = 0.1, SteeringSensitivity = 2 });

        Assert.Equal(0, processor.Process(Wheel(150, 255, 255)).Steering); // 0.078 < 0.1
        Assert.Equal(1, processor.Process(Wheel(1200, 255, 255)).Steering, 3); // doubled, capped
        Assert.True(processor.Process(Wheel(-500, 255, 255)).Steering < 0);
    }

    [Fact]
    public void Pedal_dead_zone_and_saturation()
    {
        var processor = new InputProcessor(Linear with { PedalDeadZone = 0.1, PedalSaturation = 0.1 });

        Assert.Equal(0, processor.Process(Wheel(0, gas: 240, brake: 255)).Gas); // 6 % pressed
        Assert.Equal(1, processor.Process(Wheel(0, gas: 10, brake: 255)).Gas);  // 96 % pressed
        Assert.Equal(0.5, processor.Process(Wheel(0, gas: 127, brake: 255)).Gas, 1);
    }

    [Fact]
    public void Combined_pedal_axis_can_be_split()
    {
        var settings = Linear with
        {
            Gas = new AxisBinding { Source = AxisSource.Axis1, Half = AxisHalf.LowerHalf, Minimum = -1000, Maximum = 1000 },
            Brake = new AxisBinding { Source = AxisSource.Axis1, Half = AxisHalf.UpperHalf, Minimum = -1000, Maximum = 1000 },
        };
        var processor = new InputProcessor(settings);

        // Axis1 = bytes 2-3: -500 = 0xFE0C
        var state = processor.Process(Wheel(0, gas: 0x0C, brake: 0xFE));
        Assert.Equal(0.5, state.Gas, 3);
        Assert.Equal(0, state.Brake, 3);
        Assert.Equal(-0.5, state.CombinedPedals, 3);
    }

    [Fact]
    public void Buttons_can_be_remapped_or_hidden()
    {
        var processor = new InputProcessor(Linear with { ButtonMap = [1, 0, -1] });

        var state = processor.Process(Wheel(0, 255, 255, buttons: 0b1111, hat: 6));
        Assert.True(state.IsPressed(0));
        Assert.True(state.IsPressed(1));
        Assert.False(state.IsPressed(2)); // hidden
        Assert.True(state.IsPressed(3));  // not in map: 1:1
        Assert.Equal(6, state.Hat);
    }

    [Fact]
    public void Auto_calibration_widens_range_and_reports_it()
    {
        var processor = new InputProcessor(Linear);
        InputSettings? reported = null;
        processor.CalibrationChanged += s => reported = s;

        var state = processor.Process(Wheel(2400, 255, 255));

        Assert.Equal(1, state.Steering, 3);
        Assert.NotNull(reported);
        Assert.Equal(2400, reported!.Steering.Maximum);
        Assert.Equal(2400, processor.Settings.Steering.Maximum);
    }

    [Fact]
    public void Calibration_learns_real_range()
    {
        var processor = new InputProcessor(Linear);
        processor.StartCalibration(Wheel(0, 255, 255));

        processor.Process(Wheel(-800, 255, 255));
        processor.Process(Wheel(800, 20, 30));

        Assert.Equal(1, processor.Process(Wheel(800, 20, 30)).Steering, 3);
        Assert.Equal(0.5, processor.Process(Wheel(400, 255, 255)).Steering, 3);
        Assert.Equal(1, processor.Process(Wheel(0, 20, 30)).Gas, 3);
        Assert.Equal(1, processor.Process(Wheel(0, 20, 30)).Brake, 3);
    }
}
