using System.Collections.Concurrent;
using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.Input;
using FfbWheel.Output;
using FfbWheel.Wheel;

namespace FfbWheel.Core.Tests;

/// <summary>End-to-end through <see cref="WheelService"/> with a simulated wheel.</summary>
public class WheelServiceTests
{
    internal sealed class SimulatedWheel : IWheelTransport
    {
        public BlockingCollection<byte[]> Incoming { get; } = new();

        public ConcurrentQueue<string> Written { get; } = new();

        public bool Disposed { get; private set; }

        public string Description => "Simuliert";

        private byte _blocks;

        public void Write(ReadOnlySpan<byte> report) => Written.Enqueue(Convert.ToHexString(report));

        public void SetFeature(ReadOnlySpan<byte> report)
        {
            Written.Enqueue("F" + Convert.ToHexString(report));
            _blocks++;
        }

        public byte[] GetFeature(byte reportId, int length) => reportId switch
        {
            PidReports.PoolFeature => [7, 0x80, 0x02, 10, 3], // as read from the real wheel
            PidReports.BlockLoadFeature => _blocks <= 10 ? [6, _blocks, 1, 0, 0] : [6, 0, 2, 0, 0],
            _ => throw new IOException("unknown report"),
        };

        public int Read(byte[] buffer, int timeoutMs)
        {
            if (Disposed)
            {
                throw new IOException("closed");
            }

            if (!Incoming.TryTake(out var packet, timeoutMs))
            {
                return 0;
            }

            packet.CopyTo(buffer, 0);
            return packet.Length;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeController : IVirtualController
    {
        public string Name => "Xbox-Test";

        public ConcurrentQueue<ControllerState> States { get; } = new();

        public int? EndStopDegrees { get; init; }

        public event Action<FfbCommand>? ForceFeedback;

        public event Action<byte, byte>? Rumble;

        public void Connect()
        {
        }

        public void Update(ControllerState state) => States.Enqueue(state);

        public void SendFfb(FfbCommand command) => ForceFeedback?.Invoke(command);

        public void SendRumble(byte large, byte small) => Rumble?.Invoke(large, small);

        public void Dispose()
        {
        }
    }

    internal static void WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(what);
            }

            Thread.Sleep(10);
        }
    }

    private static readonly AppConfig Xbox = new()
    {
        Output = new OutputSettings { Mode = OutputMode.Xbox360 },
    };

    [Fact]
    public void Connects_forwards_inputs_and_force_feedback()
    {
        var wheel = new SimulatedWheel();
        var controller = new FakeController();
        using var service = new WheelService(Xbox, _ => wheel, [controller]);

        service.Start();
        WaitUntil(() => service.State == WheelConnectionState.Connected, "connect");
        Assert.Equal(10, service.DeviceInfo!.MaxEffects);
        Assert.Equal(640, service.DeviceInfo.EffectMemory);
        Assert.Contains("0C01", wheel.Written); // forces on
        Assert.Contains("0301000000B80BB80B102710270000", wheel.Written); // 30 % centering

        wheel.Incoming.Add(InputProcessorTests.Packet(steering: 32767, buttons: 1));
        WaitUntil(() => controller.States.Any(s => s.Steering > 0.99 && s.IsPressed(0)), "input forwarded");

        controller.SendFfb(new FfbCreateEffect(1, FfbEffectType.Constant));
        controller.SendFfb(new FfbSetConstant(1, 10000));
        controller.SendFfb(new FfbSetEffect(1, FfbEffectType.Constant, null, 0, 255, 1));
        controller.SendFfb(new FfbOperate(1, FfbEffectOperation.Start, 1));
        Assert.Contains("0502F0D8", wheel.Written); // right = -10000 on this wheel
        Assert.Contains("0A020101", wheel.Written);

        service.Stop();
        Assert.True(wheel.Disposed);
        Assert.Contains("0B01", wheel.Written); // own effects removed when stopping
        Assert.Contains("0B02", wheel.Written);
    }

    [Fact]
    public void End_stop_pushes_back_at_full_force_and_ends_with_the_tool()
    {
        var wheel = new SimulatedWheel();
        var controller = new FakeController { EndStopDegrees = 540 };
        var config = Xbox with { ForceFeedback = new FfbSettings { Strength = 0.1, CenteringPercent = 0 } };
        var service = new WheelService(config, _ => wheel, [controller]);
        service.Start();
        WaitUntil(() => service.State == WheelConnectionState.Connected, "connect");

        wheel.Incoming.Add(InputProcessorTests.Packet(steering: 32767));
        WaitUntil(() => wheel.Written.Contains("0A010101"), "end stop started");
        Assert.Contains("030100F0D8102710271027102700" + "00", wheel.Written); // to the left, 100 %

        wheel.Incoming.Add(InputProcessorTests.Packet(steering: 0));
        WaitUntil(() => wheel.Written.Any(w => w.StartsWith("0A0103")), "end stop released");
        service.Dispose();
    }

    [Fact]
    public void Nothing_is_played_after_closing()
    {
        var wheel = new SimulatedWheel();
        using var device = new WheelDevice(wheel);
        var effects = new FfbEffectManager(device, new FfbSettings());
        effects.SetEndStop(-10000);
        effects.Close();
        var sent = wheel.Written.Count;

        effects.SetEndStop(-9000); // a late input report

        Assert.Equal(sent, wheel.Written.Count);
        Assert.Equal(0, effects.EffectCount);
    }

    [Fact]
    public void Turning_force_feedback_off_keeps_the_motor_off_until_it_is_turned_on()
    {
        var wheel = new SimulatedWheel();
        var controller = new FakeController();
        using var service = new WheelService(new AppConfig(), _ => wheel, [controller]);
        service.Start();
        WaitUntil(() => service.State == WheelConnectionState.Connected, "connect");

        service.ApplyConfig(new AppConfig { ForceFeedback = new FfbSettings { Enabled = false } });
        WaitUntil(() => wheel.Written.Count(w => w == "0C02") >= 3, "motor kept off");
        Assert.DoesNotContain("0C01", wheel.Written);

        service.ApplyConfig(new AppConfig());
        Assert.Contains("0C01", wheel.Written);
    }

    [Fact]
    public void Leaves_the_wheel_alone_while_games_use_it_directly()
    {
        var wheel = new SimulatedWheel();
        var controller = new FakeController();
        using (var service = new WheelService(new AppConfig(), _ => wheel, [controller]))
        {
            service.Start();
            WaitUntil(() => service.State == WheelConnectionState.Connected, "connect");
            service.ApplyConfig(new AppConfig { ForceFeedback = new FfbSettings { Strength = 0.5 } });
        }

        Assert.Empty(wheel.Written);
        Assert.Empty(controller.States); // no Xbox controller either
    }

    [Fact]
    public void Rumble_changes_strength_without_restarting_and_stops()
    {
        var wheel = new SimulatedWheel();
        using var device = new WheelDevice(wheel);
        var effects = new FfbEffectManager(device, new FfbSettings { Strength = 1 });

        effects.SetRumble(255, 0);
        effects.SetRumble(128, 0);
        effects.SetRumble(128, 0); // unchanged: nothing sent
        Assert.Single(wheel.Written, r => r == "0A010101");
        Assert.Equal(2, wheel.Written.Count(r => r.StartsWith("0401")));

        effects.SetRumble(0, 0);
        Assert.Equal("0B01", wheel.Written.Last());
        Assert.Equal(0, effects.EffectCount);
    }

    [Fact]
    public void A_full_wheel_does_not_break_anything()
    {
        using var device = new WheelDevice(new SimulatedWheel());
        var log = new List<string>();
        var effects = new FfbEffectManager(device, new FfbSettings(), log.Add);
        for (var id = 1; id <= 11; id++)
        {
            effects.Handle(new FfbCreateEffect(id, FfbEffectType.Constant));
        }

        effects.Handle(new FfbSetConstant(11, 100));
        Assert.Equal(10, effects.EffectCount);
        Assert.Single(log);
    }

    [Fact]
    public void Reconnects_after_unplugging()
    {
        var wheels = new Queue<SimulatedWheel>([new SimulatedWheel(), new SimulatedWheel()]);
        SimulatedWheel? current = null;
        using var service = new WheelService(new AppConfig(), _ =>
        {
            current = wheels.Count > 0 ? wheels.Dequeue() : null;
            return current;
        }, []);

        service.Start();
        WaitUntil(() => service.State == WheelConnectionState.Connected, "first connect");
        var first = current!;

        first.Dispose(); // unplugged: the next read throws
        WaitUntil(() => current != first && service.State == WheelConnectionState.Connected, "reconnect");
    }
}
