using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.Logi;
using FfbWheel.Wheel;

namespace FfbWheel.Core.Tests;

public class ForceTuningTests(Xunit.Abstractions.ITestOutputHelper output)
{
    /// <summary>
    /// A released, light wheel and a game that centers it with coarse steps, few updates and delay.
    /// Returns how far the wheel still swings after some seconds. The numbers are estimates, not
    /// measured on the real wheel.
    /// </summary>
    private static double Swing(FfbSettings settings, double gameStepMs = 33, double gameDelayMs = 50)
    {
        var shaper = new SteeringForceShaper();
        var history = new Queue<(double Time, double Degrees)>();
        double degrees = 60, speed = 0, game = 0, nextGame = 0, swing = 0;
        var seen = degrees;
        for (var t = 0.0; t < 12000; t += 1)
        {
            history.Enqueue((t, degrees));
            while (history.Peek().Time < t - gameDelayMs)
            {
                seen = history.Dequeue().Degrees;
            }

            if (t >= nextGame)
            {
                nextGame += gameStepMs;
                game = -Math.Clamp(Math.Round(seen / 40, 1), -1, 1);
            }

            if (t % 4 == 0)
            {
                shaper.Moved(degrees, t);
            }

            var force = shaper.Step(game, settings, t);
            var acceleration = force * 13300 - speed * 17.7;
            var friction = 2700.0;
            if (Math.Abs(speed) < 1 && Math.Abs(acceleration) < friction)
            {
                speed = 0;
            }
            else
            {
                speed += (acceleration - Math.Sign(speed) * friction) / 1000;
            }

            degrees = Math.Clamp(degrees + speed / 1000, -270, 270);
            if (t > 8000)
            {
                swing = Math.Max(swing, Math.Abs(degrees));
            }
        }

        return swing;
    }

    [Theory]
    [InlineData(33, 50)]
    [InlineData(66, 60)]
    [InlineData(16, 30)]
    public void No_version_makes_the_wheel_swing(double stepMs, double delayMs)
    {
        var swings = FfbTuning.Presets.Select(p => (p.Name, Swing: Swing(p.Values, stepMs, delayMs))).ToList();
        output.WriteLine(string.Join(", ", swings.Select(s => $"{s.Name} {s.Swing:F1}")));
        Assert.All(swings, s => Assert.True(s.Swing < 15, $"{s.Name}: {s.Swing}"));
    }

    [Fact]
    public void Resistance_always_works_against_the_movement()
    {
        foreach (var invert in new[] { false, true })
        {
            var settings = new FfbSettings { InvertForces = invert, SteeringScale = 0 };
            var shaper = new SteeringForceShaper();
            for (var t = 0; t < 100; t += 4)
            {
                shaper.Moved(t * 0.5, t); // 500 °/s to the right
            }

            Assert.InRange(shaper.Step(0, settings, 100), -0.37, -0.28);
            Assert.Equal(0, shaper.Step(0, settings, 1000)); // no reports anymore
        }
    }

    [Fact]
    public void Own_share_pulls_to_the_center_from_both_sides()
    {
        var settings = new FfbSettings { OwnShare = 1, Rebuild = false, SmoothingMs = 0, Damping = 0, InvertForces = true };
        foreach (var degrees in new[] { -80, 80 })
        {
            var shaper = new SteeringForceShaper();
            shaper.Moved(degrees, 0);
            shaper.Step(1, settings, 0);
            var force = 0.0;
            for (var t = 2; t < 1500; t += 2)
            {
                force = shaper.Step(1, settings, t);
            }

            Assert.Equal(-Math.Sign(degrees), Math.Sign(force));
            Assert.True(Math.Abs(force) > 0.3);
        }
    }

    [Fact]
    public void Text_keeps_all_settings()
    {
        foreach (var preset in FfbTuning.Presets)
        {
            Assert.True(FfbTuning.TryParse(FfbTuning.ToText(preset.Values), new FfbSettings(), out var back));
            Assert.Equal(preset.Values, back);
        }

        Assert.True(FfbTuning.TryParse(" FFB3 strength=70\n", new FfbSettings { Damping = 0.9 }, out var one));
        Assert.Equal((0.7, 0.9), (one.Strength, one.Damping));
        Assert.True(FfbTuning.TryParse("FFB2 staerke=70 daempfung=20", new FfbSettings(), out var old));
        Assert.Equal((0.7, 0.2), (old.Strength, old.Damping));
        foreach (var bad in new[] { "", "FFB3", "FFB1 strength=5", "FFB3 strength=500", "FFB3 strength=-1", "FFB3 nonsense=1", "FFB2 strength=5" })
        {
            Assert.False(FfbTuning.TryParse(bad, new FfbSettings(), out _), bad);
        }
    }

    [Fact]
    public void Settings_from_an_older_version_are_not_taken_over()
    {
        var old = ConfigStore.Deserialize("""{ "ForceFeedback": { "Enabled": false, "Strength": 0.4, "RumbleScale": 0.7 }, "Input": { "GameSteeringDegrees": 400 } }""")!;
        Assert.Equal(new FfbSettings { RumbleScale = 0.7 }, old.ForceFeedback);
        Assert.Equal(400, old.Input.GameSteeringDegrees);

        var current = old with { ForceFeedback = new FfbSettings { Enabled = false, Strength = 0.4 } };
        Assert.Equal(current.ForceFeedback, ConfigStore.Deserialize(ConfigStore.Serialize(current))!.ForceFeedback);
    }

    [Fact]
    public void Jump_of_the_reported_position_is_hidden_and_fades_out()
    {
        var guard = new FfbWheel.Input.PositionGuard();
        var shaper = new SteeringForceShaper();
        var settings = new FfbSettings();
        double last = 0, now = 0, strongest = 0;
        for (var i = 0; i < 1500; i++, now += 2)
        {
            var real = Math.Min(-20 + i * 0.08, 10); // 40 °/s, then still
            var seen = Math.Round((i < 400 ? real + 17 : real) / 0.17) * 0.17;
            var used = guard.Filter(seen, now);
            Assert.True(i == 0 || Math.Abs(used - last) < 1.5, $"{i}: {last} {used}");
            last = used;
            shaper.Moved(used, now);
            strongest = Math.Max(strongest, Math.Abs(shaper.Step(0, settings, now)));
        }

        Assert.Equal(1, guard.Jumps);
        Assert.Equal(10, last, 0);
        Assert.True(strongest < 0.1, $"{strongest}"); // 0.6 to 0.9 in version 0.5.0
    }

    [Fact]
    public void Fast_turning_is_no_jump()
    {
        var guard = new FfbWheel.Input.PositionGuard();
        var random = new Random(1);
        for (double now = 0; now < 5000; now += random.Next(1, 12))
        {
            var degrees = 200 * Math.Sin(now / 260); // 770 °/s at most
            Assert.Equal(degrees, guard.Filter(degrees, now));
        }

        Assert.Equal(0, guard.Jumps);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Short_dropouts_of_the_game_are_not_felt(bool rebuild)
    {
        var settings = new FfbSettings { Rebuild = rebuild, OwnShare = 0, Strength = 1, MaxForce = 1 };
        var shaper = new SteeringForceShaper();
        var force = 0.0;
        for (var t = 0; t < 1000; t += 2)
        {
            force = shaper.Step(-0.5, settings, t);
        }

        for (var t = 1000; t < 1140; t += 2)
        {
            Assert.Equal(force, shaper.Step(0, settings, t), 1);
        }

        for (var t = 1140; t < 2000; t += 2)
        {
            force = shaper.Step(0, settings, t);
        }

        Assert.Equal(0, force, 2); // a real end of the force
    }

    [Fact]
    public void Wheel_response_is_corrected()
    {
        for (var f = 0.0; f <= 1; f += 0.01)
        {
            Assert.Equal(f, WheelResponse.Push(WheelResponse.Command(f)), 6);
            Assert.Equal(-WheelResponse.Command(f), WheelResponse.Command(-f));
            Assert.True(WheelResponse.Command(f) <= WheelResponse.Command(f + 0.01));
        }

        Assert.Equal(0.2, WheelResponse.Command(0.8), 6);
    }

    [Fact]
    public void Switched_off_means_zero_even_if_the_wheel_ignores_the_motor_command()
    {
        var wheel = new WheelServiceTests.SimulatedWheel();
        using var device = new WheelDevice(wheel);
        var now = 0.0;
        var manager = new FfbEffectManager(device, new FfbSettings(), clockMs: () => now);
        var samples = new List<ForceSample>();
        manager.Sampled += samples.Add;
        var translator = new LogiForceTranslator(manager.Handle);
        void Run(int ms)
        {
            for (var end = now + ms; now < end; now += 2)
            {
                manager.Handle(new FfbTick(true));
            }
        }

        translator.Apply(new LogiForceState
        {
            ConstantActive = true, ConstantMagnitude = 100, SpringActive = true, SpringCoefficient = 90, SpringSaturation = 41,
            SurfaceActive = true, SurfaceMagnitude = 20, SurfacePeriodMs = 50,
        });
        Run(600);
        Assert.True(Math.Abs(samples[^1].Force) > 0.3);

        manager.UpdateSettings(new FfbSettings { Enabled = false });
        Run(100);
        Assert.Equal(0, samples[^1].Force);
        Assert.Equal("0000", wheel.Written.Last(w => w.StartsWith("05"))[^4..]);
        Assert.StartsWith("0000", wheel.Written.Last(w => w.StartsWith("04"))[4..]);
        Assert.Equal("0C01", wheel.Written.Last(w => w.StartsWith("0C"))); // motor on, so the wheel does not center itself

        manager.UpdateSettings(new FfbSettings());
        Run(600);
        Assert.True(Math.Abs(samples[^1].Force) > 0.3);
    }

    [Theory]
    [InlineData(0.35, 0.8, 0.2)]
    [InlineData(0.75, 0.3, 0.9)]
    public void Finder_gets_close_to_what_the_driver_likes(double strength, double damping, double share)
    {
        double Distance(FfbSettings s) =>
            Math.Abs(s.Strength - strength) + Math.Abs(s.Damping - damping) + Math.Abs(s.OwnShare - share)
            + s.SteeringScale switch { 0 => 5, _ => 0 };

        var start = new FfbSettings { Enabled = true, CenteringPercent = 12 };
        var finder = new FfbFinder(start);
        var answers = 0;
        while (!finder.Finished)
        {
            finder.Answer(Distance(finder.Candidate) < Distance(finder.Best) - 0.02);
            Assert.True(++answers < 80);
        }

        output.WriteLine($"{answers} answers, {Distance(finder.Best):F2}, {FfbTuning.ToText(finder.Best)}");
        Assert.True(Distance(finder.Best) < 0.35);
        Assert.Equal(12, finder.Best.CenteringPercent);
        Assert.Equal(finder.Best, finder.Current);
    }

    [Fact]
    public void Finder_keeps_the_best_version_and_can_compare()
    {
        var start = new FfbSettings();
        var finder = new FfbFinder(start);
        var candidate = finder.Candidate;
        Assert.NotEqual(start, candidate);
        Assert.Equal(candidate, finder.Current);
        finder.Toggle();
        Assert.Equal(start, finder.Current);
        finder.Answer(better: false);
        Assert.Equal(start, finder.Best);
        Assert.Equal(finder.Candidate, finder.Current);
    }

    [Fact]
    public void Game_force_is_played_shaped_and_released()
    {
        var wheel = new WheelServiceTests.SimulatedWheel();
        using var device = new WheelDevice(wheel);
        var now = 0.0;
        var manager = new FfbEffectManager(device, new FfbSettings { WheelDamping = 0.2 }, clockMs: () => now);
        var samples = new List<ForceSample>();
        manager.Sampled += samples.Add;
        var translator = new LogiForceTranslator(manager.Handle);

        translator.Apply(new LogiForceState { ConstantActive = true, ConstantMagnitude = 100 }); // pushes left
        for (; now < 1000; now += 2)
        {
            manager.Handle(new FfbTick(true));
        }

        Assert.Equal(-1, samples[^1].GameForce);
        Assert.InRange(samples[^1].Force, -0.5, -0.43); // 50 % strength, 80 % of it from the game, plus friction
        Assert.Equal(2, manager.EffectCount); // steering force and damper of the wheel
        Assert.True(wheel.Written.Count(w => w.StartsWith("05")) < 1000 / 4);

        translator.Apply(LogiForceState.Idle);
        manager.Handle(new FfbTick(false));
        Assert.Equal(0, manager.EffectCount);
    }

    [Fact]
    public void Fast_changes_of_other_effects_do_not_flood_the_wheel()
    {
        var wheel = new WheelServiceTests.SimulatedWheel();
        using var device = new WheelDevice(wheel);
        var now = 0.0;
        var manager = new FfbEffectManager(device, new FfbSettings(), clockMs: () => now);
        var translator = new LogiForceTranslator(manager.Handle);
        manager.Handle(new FfbTick(true));
        for (; now < 1000; now += 2)
        {
            translator.Apply(new LogiForceState
            {
                SurfaceActive = true, SurfaceMagnitude = (int)now % 90, SurfacePeriodMs = 50,
            });
            manager.Handle(new FfbTick(true));
        }

        Assert.DoesNotContain(wheel.Written, w => w.StartsWith("04")); // part of the steering force
        Assert.InRange(wheel.Written.Count(w => w.StartsWith("05")), 100, 1000 / 4 + 1);
    }

    [Fact]
    public void Recorder_writes_one_file_per_game_and_keeps_few()
    {
        var folder = Directory.CreateTempSubdirectory("ffb").FullName;
        try
        {
            for (var i = 0; i < 7; i++)
            {
                File.WriteAllText(Path.Combine(folder, $"forces-2020010{i}-000000.log"), "");
            }

            using (var recorder = new ForceRecorder(folder, "1.2.3"))
            {
                Assert.False(recorder.Mark("x"));
                recorder.SetTuning(new FfbSettings());
                recorder.SetInput(1, 0.25, 5);
                recorder.Add(new ForceSample(100, 12.5, 30, 0.5, 0.25, 1.5, 7, 0.4, 0.01, 60, 0, 3000));
                recorder.Add(new ForceSample(102, 13, 30, 0.5, 0.25, 1.5, 7)); // too soon
                recorder.Add(new FfbFreeEffect(200));
                Assert.True(recorder.Mark("better"));
            }

            var files = Directory.GetFiles(folder).Order().ToArray();
            Assert.Equal(5, files.Length);
            var lines = File.ReadAllLines(files[^1]);
            Assert.Contains("1.2.3", lines[0]);
            Assert.Contains("strength=50", lines[1]);
            Assert.Equal("S;100;12.5;30;0.500;0.250;1.5;7;0.400;0.01000;60;0.00;3000;1.00;0.25;5;1.00;0.000", lines[2]);
            Assert.Equal("M;100;better", lines[^1]);
            Assert.Equal(5, lines.Length);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Recording_can_be_switched_off_and_on_again()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ffbwheel-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var recorder = new ForceRecorder(folder, "1.2.3") { Enabled = false };
            recorder.Add(new ForceSample(100, 12.5, 30, 0.5, 0.25, 1.5, 7, 0.4, 0.01, 60, 0, 3000));
            Assert.False(recorder.Mark("x"));
            Assert.Equal([ForceRecorder.OffFile], Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!));

            recorder.Enabled = true;
            recorder.Add(new ForceSample(200, 12.5, 30, 0.5, 0.25, 1.5, 7, 0.4, 0.01, 60, 0, 3000));
            Assert.True(recorder.Mark("x"));
            Assert.EndsWith(".log", Assert.Single(Directory.GetFiles(folder)));

            recorder.Enabled = false;
            Assert.False(recorder.Mark("x"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
