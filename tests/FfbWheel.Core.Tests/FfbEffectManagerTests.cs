using FfbWheel.Ffb;
using FfbWheel.IForce;

namespace FfbWheel.Core.Tests;

public class FfbEffectManagerTests
{
    private sealed class FakeTarget(int memorySize = 200, int channels = 4) : IIForceEffectTarget
    {
        private readonly bool[] _channels = new bool[channels];

        public List<IForcePacket> Sent { get; } = [];

        public EffectMemoryAllocator Memory { get; } = new(memorySize);

        public byte? AllocateChannel()
        {
            for (var i = 0; i < _channels.Length; i++)
            {
                if (!_channels[i])
                {
                    _channels[i] = true;
                    return (byte)i;
                }
            }

            return null;
        }

        public void FreeChannel(byte channel) => _channels[channel] = false;

        public void ResetEffectBookkeeping()
        {
            Array.Clear(_channels);
            Memory.Reset();
        }

        public void Send(IForcePacket packet) => Sent.Add(packet);

        public string[] TakeHex()
        {
            var result = Sent.Select(p => Convert.ToHexString(p.ToWireFormat())).ToArray();
            Sent.Clear();
            return result;
        }
    }

    private static readonly FfbSettings Settings = new()
    {
        Strength = 1.0,
        IdleCenteringPercent = 30,
        GameCenteringPercent = 0,
    };

    private static (FfbEffectManager Manager, FakeTarget Target, List<string> Log) Create(
        FfbSettings? settings = null, FakeTarget? target = null)
    {
        target ??= new FakeTarget();
        var log = new List<string>();
        var manager = new FfbEffectManager(target, settings ?? Settings, log.Add);
        manager.Initialize();
        target.Sent.Clear();
        return (manager, target, log);
    }

    [Fact]
    public void Initialize_sends_gain_and_idle_centering()
    {
        var target = new FakeTarget();
        var manager = new FfbEffectManager(target, Settings);
        manager.Initialize();

        Assert.Equal(["437F", "40031E", "400401"], target.TakeHex());
    }

    [Fact]
    public void Constant_force_lifecycle()
    {
        var (manager, target, _) = Create();

        manager.Handle(new FfbCreateEffect(1, FfbEffectType.Constant));
        Assert.Equal(["400300", "400400"], target.TakeHex()); // game takes over: centering off

        manager.Handle(new FfbSetConstant(1, 5000));
        Assert.Empty(target.TakeHex()); // waits for the effect report

        manager.Handle(new FfbSetEffect(1, FfbEffectType.Constant, null, 0, 255, 1.0));
        Assert.Equal(
            [
                "03" + "0000" + "40",                       // magnitude at 0x0000: 0.5 * 127 = 64
                "02" + "0200" + "0000" + "00" + "0000" + "00", // empty envelope at 0x0002
                "01" + "00" + "00" + "20" + "0000" + "40" + "0000" + "0000" + "0200" + "0000",
            ],
            target.TakeHex());

        manager.Handle(new FfbOperate(1, FfbEffectOperation.Start, 1));
        Assert.Equal(["41000101"], target.TakeHex());

        // A live update only resends the magnitude block.
        manager.Handle(new FfbSetConstant(1, -10000));
        Assert.Equal(["03000081"], target.TakeHex()); // -127

        // Unchanged values are not sent again.
        manager.Handle(new FfbSetConstant(1, -10000));
        Assert.Empty(target.TakeHex());

        manager.Handle(new FfbFreeEffect(1));
        Assert.Equal(["41000000", "40031E", "400401"], target.TakeHex()); // stop, centering back
        Assert.Equal(0, target.Memory.UsedBytes);
    }

    [Fact]
    public void Start_before_upload_plays_once_parameters_arrive()
    {
        var (manager, target, _) = Create();
        manager.Handle(new FfbCreateEffect(1, FfbEffectType.Constant));
        manager.Handle(new FfbOperate(1, FfbEffectOperation.Start, 1));
        target.Sent.Clear();

        manager.Handle(new FfbSetEffect(1, FfbEffectType.Constant, 500, 0, 255, 1.0));

        Assert.Equal("41000101", target.TakeHex().Last());
    }

    [Fact]
    public void Effect_gain_direction_and_invert_scale_the_force()
    {
        var (manager, target, _) = Create(Settings with { InvertForces = true });
        manager.Handle(new FfbCreateEffect(1, FfbEffectType.Constant));
        manager.Handle(new FfbSetConstant(1, 10000));
        target.Sent.Clear();

        // Gain 50 %, direction fully to the left, then inverted -> +0.5
        manager.Handle(new FfbSetEffect(1, FfbEffectType.Constant, 1000, 0, 128, -1.0));

        Assert.Equal("03000040", target.TakeHex()[0]);
    }

    [Fact]
    public void Spring_uses_two_condition_blocks_and_is_not_inverted()
    {
        var (manager, target, _) = Create(Settings with { InvertForces = true });
        manager.Handle(new FfbCreateEffect(2, FfbEffectType.Spring));
        manager.Handle(new FfbSetCondition(2, false, 0, 5000, 5000, 10000, 10000, 1000));
        target.Sent.Clear();

        manager.Handle(new FfbSetEffect(2, FfbEffectType.Spring, null, 0, 255, 1.0));

        Assert.Equal(
            [
                "05" + "0000" + "32" + "32" + "0000" + "6400" + "64" + "64",
                "05" + "0800" + "00" + "00" + "0000" + "0000" + "00" + "00",
                "01" + "00" + "40" + "C0" + "0000" + "00" + "0000" + "0000" + "0800" + "0000",
            ],
            target.TakeHex());
    }

    [Fact]
    public void Periodic_effect_maps_waveform_phase_and_period()
    {
        var (manager, target, _) = Create();
        manager.Handle(new FfbCreateEffect(3, FfbEffectType.Square));
        manager.Handle(new FfbSetPeriodic(3, 10000, 0, 9000, 120));
        target.Sent.Clear();

        manager.Handle(new FfbSetEffect(3, FfbEffectType.Square, 2000, 10, 255, 1.0));

        var hex = target.TakeHex();
        Assert.Equal("04" + "0000" + "7F" + "00" + "40" + "7800", hex[0]);
        Assert.Equal("01" + "00" + "20" + "20" + "D007" + "40" + "0000" + "0000" + "0C00" + "0A00", hex[2]);
    }

    [Fact]
    public void Device_gain_is_scaled_by_strength()
    {
        var (manager, target, _) = Create(Settings with { Strength = 0.5 });
        manager.Handle(new FfbSetDeviceGain(255));
        Assert.Empty(target.TakeHex()); // already sent during Initialize

        manager.Handle(new FfbSetDeviceGain(128));
        Assert.Equal(["4320"], target.TakeHex()); // 128/255 * 0.5 * 127 = 31.9
    }

    [Fact]
    public void Reset_removes_game_effects()
    {
        var (manager, target, _) = Create();
        manager.Handle(new FfbCreateEffect(1, FfbEffectType.Constant));
        manager.Handle(new FfbSetEffect(1, FfbEffectType.Constant, null, 0, 255, 1));
        manager.Handle(new FfbOperate(1, FfbEffectOperation.Start, 1));
        target.Sent.Clear();

        manager.Handle(new FfbControl(FfbDeviceControl.Reset));

        Assert.Equal(["41000000", "4204", "40031E", "400401"], target.TakeHex());
        Assert.Equal(0, manager.EffectCount);
        Assert.Equal(0, target.Memory.UsedBytes);
    }

    [Fact]
    public void Running_out_of_channels_is_logged_not_thrown()
    {
        var (manager, target, log) = Create(target: new FakeTarget(channels: 1));
        manager.Handle(new FfbSetEffect(1, FfbEffectType.Constant, null, 0, 255, 1));
        manager.Handle(new FfbSetEffect(2, FfbEffectType.Constant, null, 0, 255, 1));

        Assert.Contains(log, l => l.Contains("Effektkanäle"));
    }

    [Fact]
    public void Unsupported_effect_type_is_ignored()
    {
        var (manager, target, log) = Create();
        manager.Handle(new FfbCreateEffect(1, FfbEffectType.Custom));
        target.Sent.Clear();
        manager.Handle(new FfbSetEffect(1, FfbEffectType.Custom, null, 0, 255, 1));

        Assert.Empty(target.TakeHex());
        Assert.Single(log);
    }

    [Fact]
    public void Rumble_starts_and_stops_a_vibration()
    {
        var (manager, target, _) = Create();

        manager.SetRumble(255, 0);
        var hex = target.TakeHex();
        Assert.Equal("04" + "0000" + "7F" + "00" + "00" + "3C00", hex[0]); // full strength, 60 ms
        Assert.Equal("41000101", hex[^1]);
        Assert.False(manager.GameActive); // rumble keeps the idle centering

        manager.SetRumble(0, 0);
        Assert.Equal(["41000000"], target.TakeHex());

        manager.SetRumble(0, 255);
        hex = target.TakeHex();
        Assert.Contains(hex, h => h.EndsWith("1E00")); // 30 ms buzz
        Assert.Equal("41000101", hex[^1]);
    }

    [Fact]
    public void Changing_effect_type_reallocates_memory()
    {
        var (manager, target, _) = Create();
        manager.Handle(new FfbSetEffect(1, FfbEffectType.Sine, null, 0, 255, 1));
        Assert.Equal(IForceProtocol.PeriodBlockSize + IForceProtocol.EnvelopeBlockSize, target.Memory.UsedBytes);
        target.Sent.Clear();

        manager.Handle(new FfbSetEffect(1, FfbEffectType.Spring, null, 0, 255, 1));

        Assert.Equal(IForceProtocol.ConditionBlockSize * 2, target.Memory.UsedBytes);
        var hex = target.TakeHex();
        Assert.StartsWith("05", hex[0]);
        Assert.StartsWith("01" + "00" + "40", hex[^1]);
    }
}
