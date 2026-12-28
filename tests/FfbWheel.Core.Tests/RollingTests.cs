using FfbWheel.Ffb;
using FfbWheel.Logi;
using Xunit;

namespace FfbWheel.Tests;

public class RollingTests
{
    private static readonly GameSpring Fallback = new(0, 0.9, 0.41);
    private static readonly GameSpring Standing = new(0, 0.9, 0.01);
    private readonly SteeringForceShaper _shaper = new();
    private readonly FfbSettings _settings = new();
    private double _now;

    private double Run(double ms, double degrees, Func<double, (double Tire, GameSpring Spring, double Damper)> game)
    {
        double force = 0;
        for (var end = _now + ms; _now < end; _now += 2)
        {
            _shaper.Moved(degrees, _now);
            var (tire, spring, damper) = game(_now);
            force = _shaper.Step(tire, _settings, _now, spring, damper);
        }

        return force;
    }

    /// <summary>What Need for Speed Payback sends for a standing car: it switches between two states.</summary>
    private static (double, GameSpring, double) Stand(double t) =>
        t % 130 < 65 ? (0, Standing, 0.3) : (0, Fallback, 0);

    [Fact]
    public void Turned_wheel_stays_where_it_is_while_the_car_stands()
    {
        Run(500, 0, Stand);
        Assert.InRange(Run(1000, 120, Stand), -0.02, 0.02);
        Assert.InRange(Run(5000, 120, _ => (0, Fallback, 0)), -0.02, 0.02);
    }

    [Fact]
    public void Pulling_away_turns_the_wheel_back_harder_with_more_throttle_and_angle()
    {
        double Start(double gas, double degrees)
        {
            _shaper.Reset();
            _shaper.Pedals(0, 0);
            Run(800, degrees, Stand);
            _shaper.Pedals(gas, 0);
            var start = _now;
            // The damper fades within 0.7 s, then nothing until the tires push.
            return Run(900, degrees, t => t - start < 500
                ? (0, new GameSpring(0, 0.9, 0.05), 0.3 - 0.1 * (t - start) / 500) : (0, Fallback, 0));
        }

        var full = Start(1, 60);
        Assert.InRange(full, -0.6, -0.1);
        Assert.True(Start(0.3, 60) > full);
        Assert.True(Start(1, 20) > full);
        Assert.True(Start(1, -60) > 0.1);
    }

    [Fact]
    public void Accelerating_out_of_a_turn_keeps_pulling_to_the_center_without_tire_force()
    {
        Run(500, 0, Stand);
        _shaper.Pedals(1, 0);
        Run(1500, 60, _ => (-0.4, Fallback, 0));
        // Full lock and full throttle: Payback sends no tire force for seconds.
        var early = Run(600, 120, _ => (0, Fallback, 0));
        var late = Run(3000, 120, _ => (0, Fallback, 0));
        Assert.True(late < -0.3, $"{late}");
        Assert.InRange(late, early - 0.2, early + 0.1);
        _shaper.Pedals(0, 0);
        Assert.InRange(Run(2500, 120, _ => (0, Fallback, 0)), -0.02, 0.02); // rolled out
    }

    [Fact]
    public void Update_from_0_7_0_keeps_what_the_driver_found()
    {
        var old = new FfbWheel.Config.AppConfig { ForceFeedback = new FfbSettings { Generation = 3, Strength = 0.42, Enabled = false, RollCentering = 0.5 } };
        var now = FfbWheel.Config.ConfigStore.Deserialize(FfbWheel.Config.ConfigStore.Serialize(old))!.ForceFeedback;
        Assert.Equal((0.42, false, 0.8), (now.Strength, now.Enabled, now.RollCentering));
        Assert.Equal(FfbSettings.CurrentGeneration, now.Generation);
    }

    [Fact]
    public void Games_without_the_standing_damper_keep_their_spring()
    {
        Assert.True(Run(1000, 120, _ => (0, Fallback, 0)) < -0.1);
    }

    [Fact]
    public void Collision_is_a_short_thud()
    {
        var shakes = new GameShakes();
        Assert.True(shakes.Handle(new FfbSetPeriodic(LogiForceTranslator.FrontalCollisionId, 10000, 0, 0, 75), 0));
        Assert.True(shakes.Handle(new FfbOperate(LogiForceTranslator.FrontalCollisionId, FfbEffectOperation.Start, 1), 0));
        var forces = Enumerable.Range(0, 100).Select(i => shakes.Force(i * 4)).ToArray();
        Assert.InRange(forces.Max(Math.Abs), 0.25, 0.5);
        Assert.Contains(forces, f => f < -0.1); // no push to one side
        Assert.All(forces.Skip(50), f => Assert.InRange(f, -0.05, 0.05));
        Assert.False(shakes.Handle(new FfbSetConstant(LogiForceTranslator.ConstantId, 100), 0));
    }

    [Fact]
    public void End_stop_works_in_a_game_even_with_force_feedback_switched_off()
    {
        var wheel = new FfbWheel.Core.Tests.WheelServiceTests.SimulatedWheel();
        using var device = new FfbWheel.Wheel.WheelDevice(wheel);
        var now = 0.0;
        var manager = new FfbEffectManager(device, new FfbSettings { Enabled = false }, clockMs: () => now);
        ForceSample last = default;
        manager.Sampled += s => last = s;
        var translator = new LogiForceTranslator(manager.Handle);
        void Play(int ms)
        {
            for (var end = now + ms; now < end; now += 2)
            {
                manager.Handle(new FfbTick(true));
            }
        }

        translator.Apply(new LogiForceState { ConstantActive = true, ConstantMagnitude = 80 });
        Play(500);
        Assert.Equal(0, last.Force);
        manager.SetEndStop(-10000);
        Play(20);
        Assert.Equal(-1, last.Force, 2);
        Assert.Equal(1, manager.EffectCount); // needs no further memory of the wheel
        manager.SetEndStop(0);
        Play(20);
        Assert.Equal(0, last.Force);
    }
}
