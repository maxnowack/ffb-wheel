using FfbWheel.Ffb;
using FfbWheel.Setup;
using FfbWheel.Wheel;

namespace FfbWheel.Core.Tests;

public class ForceReconstructorTests(Xunit.Abstractions.ITestOutputHelper output)
{
    /// <summary>How the released wheel ends up in cars of different speeds and games of different delays.</summary>
    private static double[] Swings(FfbSettings settings, bool immediate = false) =>
        new[] { (16.0, 40.0, 35.0), (33, 60, 35), (33, 60, 60), (66, 100, 35), (100, 120, 25) }
            .Select(c =>
            {
                var shaper = new SteeringForceShaper();
                return SimulatedCar.Drive((_, g, t) => shaper.Step(g, settings, t), handsOn: false,
                    immediate ? 1 : c.Item1, immediate ? 0 : c.Item2, c.Item3, moved: shaper.Moved, dropouts: !immediate).Swing;
            }).ToArray();

    [Fact]
    public void Released_wheel_calms_down_in_a_simulated_car()
    {
        var all = FfbTuning.Presets.Append(FfbTuning.Original)
            .ToDictionary(p => p.Name, p => Swings(p.Values));
        foreach (var (name, swings) in all)
        {
            output.WriteLine($"{name}: {string.Join(" ", swings.Select(s => s.ToString("F0")))}");
        }

        output.WriteLine("immediate game: " + string.Join(" ", Swings(new FfbSettings { Rebuild = false, OwnShare = 0, SmoothingMs = 0 }, true).Select(s => s.ToString("F0"))));
        Assert.True(all["Realistisch"].Average() < all["Original"].Average() / 4);
    }

    [Theory]
    [InlineData(33, 60)]
    [InlineData(66, 100)]
    [InlineData(100, 120)]
    public void Small_corrections_get_closer_to_an_immediate_game(double stepMs, double delayMs)
    {
        double Error(bool rebuild)
        {
            var r = new ForceReconstructor();
            return SimulatedCar.Drive((d, g, t) => rebuild ? r.Step(d, g, t, 10) : g, true, stepMs, delayMs, turn: 0.15).Error;
        }

        output.WriteLine($"{Error(true):F3} instead of {Error(false):F3}");
        Assert.True(Error(true) < Error(false));
    }

    [Fact]
    public void Constant_pull_of_the_game_stays()
    {
        var r = new ForceReconstructor();
        var force = 0.0;
        for (var t = 0; t < 3000; t += 2)
        {
            force = r.Step(30, -0.4, t, 20);
        }

        Assert.Equal(-0.4, force, 2);
    }

    [Fact]
    public void Measurement_finds_delay_and_least_force()
    {
        using var wheel = new MovingWheel();
        using var device = new WheelDevice(wheel);
        var manager = new FfbEffectManager(device, new FfbSettings());
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var measurement = new WheelMeasurement(manager, lines.Enqueue, new CancellationTokenSource(50000).Token, [0.2]);
        using var clock = new Timer(_ => measurement.Moved(wheel.Move()), null, 0, 4);

        var summary = measurement.Run();
        output.WriteLine(summary);
        output.WriteLine(string.Join("\n", lines.Where(l => l[0] == 'R')));
        Assert.DoesNotContain("nicht gefunden", summary);
        Assert.Equal(0, manager.EffectCount);
        Assert.True(Math.Abs(wheel.Degrees) < 30);
        Assert.True(wheel.Farthest < 270);
    }

    /// <summary>Needs 10 % force to move.</summary>
    private sealed class MovingWheel : IWheelTransport
    {
        private readonly WheelServiceTests.SimulatedWheel _inner = new();
        private readonly Lock _lock = new();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private double _force, _speed, _last;

        public double Degrees { get; private set; }

        public double Farthest { get; private set; }

        public string Description => "";

        public double Move()
        {
            lock (_lock)
            {
                var now = _clock.Elapsed.TotalSeconds;
                for (; _last < now; _last += 0.001)
                {
                    var push = _force * 8000;
                    if (Math.Abs(_speed) < 2 && Math.Abs(push) < 800)
                    {
                        _speed = 0;
                        continue;
                    }

                    _speed += (push - Math.Sign(_speed) * 800 - _speed * 4) * 0.001;
                    Degrees += _speed * 0.001;
                }

                Farthest = Math.Max(Farthest, Math.Abs(Degrees));
                return Degrees;
            }
        }

        public void Write(ReadOnlySpan<byte> report)
        {
            if (report[0] == PidReports.ConstantId)
            {
                Move();
                lock (_lock)
                {
                    _force = WheelResponse.Push(-System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(report[2..]) / 10000.0);
                }
            }
        }

        public void SetFeature(ReadOnlySpan<byte> report) => _inner.SetFeature(report);

        public byte[] GetFeature(byte reportId, int length) => _inner.GetFeature(reportId, length);

        public int Read(byte[] buffer, int timeoutMs) => 0;

        public void Dispose() => _inner.Dispose();
    }

    [Fact]
    public void Replacing_leaves_identical_files_alone()
    {
        var folder = Directory.CreateTempSubdirectory("ffb").FullName;
        try
        {
            var file = Path.Combine(folder, "a.dll");
            GameFiles.Replace(file, [1, 2]);
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                GameFiles.Replace(file, [1, 2]); // would throw on Windows if it wrote
            }

            GameFiles.Replace(file, [3]);
            Assert.Equal([3], File.ReadAllBytes(file));
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
