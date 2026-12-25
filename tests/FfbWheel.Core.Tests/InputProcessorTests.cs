using System.Buffers.Binary;
using FfbWheel.Input;
using FfbWheel.Wheel;

namespace FfbWheel.Core.Tests;

public class InputProcessorTests
{
    /// <summary>An input report as the wheel sends it; pedals 0 (released) .. 65535 (pressed).</summary>
    internal static byte[] Packet(
        int steering = 0, int gas = 0, int brake = 0, uint buttons = 0, byte hat = 0)
    {
        var packet = new byte[WheelInputReport.Length];
        packet[0] = WheelInputReport.Id;
        var defaults = new InputSettings();
        Put(AxisSource.X, steering);
        Put(defaults.Gas.Source, gas);
        Put(defaults.Brake.Source, brake);
        packet[15] = hat;
        packet[16] = (byte)buttons;
        packet[17] = (byte)(buttons >> 8);
        packet[18] = (byte)(buttons >> 16);
        return packet;

        void Put(AxisSource axis, int value) =>
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(1 + ((int)axis - 1) * 2), unchecked((short)value));
    }

    private static WheelInputReport Wheel(
        int steering = 0, int gas = 0, int brake = 0, uint buttons = 0, byte hat = 0) =>
        WheelInputReport.Parse(Packet(steering, gas, brake, buttons, hat))!;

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

        var state = processor.Process(Wheel(32767, gas: 65535));
        Assert.Equal(1, state.Steering, 3);
        Assert.Equal(1, state.Gas, 3);
        Assert.Equal(0, state.Brake, 3);

        state = processor.Process(Wheel(-16384, brake: 65535));
        Assert.Equal(-0.5, state.Steering, 3);
        Assert.Equal(0, state.Gas, 3);
        Assert.Equal(1, state.Brake, 3);
    }

    [Theory]
    [InlineData(0, -1)] // centered
    [InlineData(1, 0)]  // up
    [InlineData(3, 2)]  // right
    [InlineData(5, 4)]  // down
    [InlineData(8, 7)]  // up-left
    public void Hat_directions(byte raw, int expected) => Assert.Equal(expected, Wheel(hat: raw).Hat);

    [Fact]
    public void Other_packets_are_ignored()
    {
        Assert.Null(WheelInputReport.Parse([2, 0, 0])); // force feedback state
        Assert.Null(WheelInputReport.Parse(Packet().AsSpan(0, 18)));
    }

    [Fact]
    public void Steering_dead_zone_and_sensitivity()
    {
        var processor = new InputProcessor(Linear with { SteeringDeadZone = 0.1, SteeringSensitivity = 2 });

        Assert.Equal(0, processor.Process(Wheel(2600)).Steering); // 0.079 < 0.1
        Assert.Equal(1, processor.Process(Wheel(20500)).Steering, 3); // doubled, capped
        Assert.True(processor.Process(Wheel(-8500)).Steering < 0);
    }

    [Fact]
    public void Pedal_dead_zone_and_saturation()
    {
        var processor = new InputProcessor(Linear with { PedalDeadZone = 0.1, PedalSaturation = 0.1 });

        Assert.Equal(0, processor.Process(Wheel(gas: 3968)).Gas); // 6 % pressed
        Assert.Equal(1, processor.Process(Wheel(gas: 62868)).Gas);  // 96 % pressed
        Assert.Equal(0.5, processor.Process(Wheel(gas: 32768)).Gas, 1);
    }

    [Fact]
    public void Combined_pedal_axis_can_be_split()
    {
        var steeringAxis = new AxisBinding { Source = AxisSource.X, Minimum = -1000, Maximum = 1000 };
        var processor = new InputProcessor(Linear with
        {
            Gas = steeringAxis with { Half = AxisHalf.LowerHalf },
            Brake = steeringAxis with { Half = AxisHalf.UpperHalf },
        });

        var state = processor.Process(Wheel(-500));
        Assert.Equal(0.5, state.Gas, 3);
        Assert.Equal(0, state.Brake, 3);
        Assert.Equal(-0.5, state.CombinedPedals, 3);
    }

    [Fact]
    public void Buttons_can_be_remapped_or_hidden()
    {
        var processor = new InputProcessor(Linear with { ButtonMap = [1, 0, -1] });

        var state = processor.Process(Wheel(buttons: 0x80000F));
        Assert.True(state.IsPressed(0));
        Assert.True(state.IsPressed(1));
        Assert.False(state.IsPressed(2)); // hidden
        Assert.True(state.IsPressed(3));  // not in map: 1:1
        Assert.True(state.IsPressed(23));
    }

    [Fact]
    public void Calibration_learns_real_range()
    {
        var processor = new InputProcessor(Linear);
        InputSettings? reported = null;
        processor.CalibrationChanged += s => reported = s;
        processor.StartCalibration(Wheel());

        processor.Process(Wheel(-8000));
        processor.Process(Wheel(8000, gas: 40000, brake: 42000));

        Assert.Equal(8000, reported!.Steering.Maximum);
        Assert.Equal(0.5, processor.Process(Wheel(4000)).Steering, 3);
        Assert.Equal(1, processor.Process(Wheel(gas: 40000)).Gas, 3);
        Assert.Equal(1, processor.Process(Wheel(brake: 42000)).Brake, 3);
    }
}
