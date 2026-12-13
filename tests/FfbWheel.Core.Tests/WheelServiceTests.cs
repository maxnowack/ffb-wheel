using System.Collections.Concurrent;
using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.IForce;
using FfbWheel.Input;
using FfbWheel.Output;

namespace FfbWheel.Core.Tests;

public class FfbDirectionTests
{
    [Theory]
    [InlineData(0x2000, 1.0)]   // 90°: east = right
    [InlineData(0x6000, -1.0)]  // 270°: west = left
    [InlineData(0x0000, 1.0)]   // north: no steering part, treated as steering axis
    [InlineData(0x1000, 0.707)] // 45°
    public void Polar_direction(int direction, double expected) =>
        Assert.Equal(expected, FfbDirection.SteeringFactor(true, direction, 0, 0, 0x07), 3);

    [Fact]
    public void Cartesian_direction() =>
        Assert.Equal(-1, FfbDirection.SteeringFactor(false, 0, -5, 0, 0x07), 3);

    [Fact]
    public void Without_direction_enable_the_magnitude_sign_decides() =>
        Assert.Equal(1, FfbDirection.SteeringFactor(true, 0x6000, 0, 0, 0x01));
}

/// <summary>End-to-end through <see cref="WheelService"/> with a simulated wheel.</summary>
public class WheelServiceTests
{
    internal sealed class SimulatedWheel : IIForceTransport
    {
        public BlockingCollection<byte[]> Incoming { get; } = new();

        public ConcurrentQueue<string> Written { get; } = new();

        public bool Disposed { get; private set; }

        public string Description => "Simuliert";

        public byte[]? Query(byte queryId) => queryId switch
        {
            (byte)'O' => [queryId],
            (byte)'M' => [queryId, 0xF8, 0x06],
            (byte)'P' => [queryId, 0x04, 0x00],
            (byte)'B' => [queryId, 0xE8, 0x03], // 1000 bytes
            (byte)'N' => [queryId, 0x10],       // 16 effects
            (byte)'V' => [queryId, 1, 2, 3],
            _ => null,
        };

        public void Write(ReadOnlySpan<byte> packet) => Written.Enqueue(Convert.ToHexString(packet));

        public int Read(Span<byte> buffer, int timeoutMs)
        {
            if (Disposed)
            {
                throw new IOException("closed");
            }

            if (!Incoming.TryTake(out var packet, timeoutMs))
            {
                return 0;
            }

            packet.CopyTo(buffer);
            return packet.Length;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeController : IVirtualController
    {
        public string Name => "vJoy-Test";

        public ConcurrentQueue<ControllerState> States { get; } = new();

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

    [Fact]
    public void Connects_forwards_inputs_and_force_feedback()
    {
        var wheel = new SimulatedWheel();
        var controller = new FakeController();
        using var service = new WheelService(new AppConfig(), _ => wheel, [controller]);

        service.Start();
        WaitUntil(() => service.State == WheelConnectionState.Connected, "connect");

        Assert.Equal(1000, service.DeviceInfo!.MemorySize);
        Assert.Equal(16, service.DeviceInfo.MaxEffects);
        Assert.Equal("1.2.3", service.DeviceInfo.FirmwareVersion);
        WaitUntil(() => wheel.Written.Contains("4204"), "force feedback enabled");
        WaitUntil(() => wheel.Written.Contains("40031E"), "idle centering");

        // Wheel turned fully right, gas fully pressed, button 1
        wheel.Incoming.Add(Convert.FromHexString("03" + "8007" + "00" + "FF" + "00" + "01" + "F0"));
        WaitUntil(() => !controller.States.IsEmpty, "input forwarded");
        controller.States.TryDequeue(out var state);
        Assert.Equal(1, state!.Steering, 2);
        Assert.Equal(1, state.Gas, 2);
        Assert.True(state.IsPressed(0));

        // A game plays a constant force
        controller.SendFfb(new FfbCreateEffect(1, FfbEffectType.Constant));
        controller.SendFfb(new FfbSetConstant(1, 10000));
        controller.SendFfb(new FfbSetEffect(1, FfbEffectType.Constant, null, 0, 255, 1));
        controller.SendFfb(new FfbOperate(1, FfbEffectOperation.Start, 1));
        WaitUntil(() => wheel.Written.Contains("41000101"), "effect started");
        Assert.Contains("0300007F", wheel.Written);

        service.Stop();
        Assert.True(wheel.Disposed);
        Assert.Equal("4201", wheel.Written.Last()); // forces off when stopping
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
