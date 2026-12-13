using FfbWheel.Config;
using FfbWheel.IForce;
using FfbWheel.Input;
using FfbWheel.Usb;

namespace FfbWheel.Core.Tests;

public class EffectMemoryAllocatorTests
{
    [Fact]
    public void First_fit_with_two_byte_alignment()
    {
        var memory = new EffectMemoryAllocator(20);

        Assert.Equal((ushort)0, memory.Allocate(2));
        Assert.Equal((ushort)2, memory.Allocate(0x0E));
        Assert.Null(memory.Allocate(8)); // 16 + 8 > 20

        memory.Free(2);
        Assert.Equal((ushort)2, memory.Allocate(3));
        Assert.Equal((ushort)6, memory.Allocate(2)); // 2 + 3 = 5, aligned to 6
        Assert.Equal(7, memory.UsedBytes);
    }

    [Fact]
    public void Reset_frees_everything()
    {
        var memory = new EffectMemoryAllocator(4);
        memory.Allocate(4);
        Assert.Null(memory.Allocate(2));

        memory.Reset();
        Assert.Equal((ushort)0, memory.Allocate(4));
    }
}

public class CoalescingPacketQueueTests
{
    [Fact]
    public void Newer_packet_with_same_key_replaces_waiting_one_in_place()
    {
        var queue = new CoalescingPacketQueue();
        queue.Enqueue(IForceProtocol.Magnitude(4, 10));
        queue.Enqueue(IForceProtocol.Start(1));
        queue.Enqueue(IForceProtocol.Magnitude(4, 20));

        Assert.Equal(2, queue.Count);
        Assert.Equal(IForceProtocol.Magnitude(4, 20), queue.TryDequeue());
        Assert.Equal(IForceProtocol.Start(1), queue.TryDequeue());
        Assert.Null(queue.TryDequeue());
    }

    [Fact]
    public void Same_key_is_queued_again_after_being_sent()
    {
        var queue = new CoalescingPacketQueue();
        queue.Enqueue(IForceProtocol.Magnitude(4, 10));
        queue.TryDequeue();
        queue.Enqueue(IForceProtocol.Magnitude(4, 20));

        Assert.Equal(IForceProtocol.Magnitude(4, 20), queue.TryDequeue());
    }

    [Fact]
    public void Dequeue_returns_null_when_canceled()
    {
        var queue = new CoalescingPacketQueue();
        using var cts = new CancellationTokenSource(50);
        Assert.Null(queue.Dequeue(cts.Token));
    }
}

public class UsbDescriptorParserTests
{
    [Fact]
    public void Finds_interrupt_in_and_out_endpoints()
    {
        var descriptor = Convert.FromHexString(
            "0902200001010080" + "32" +
            "090400000" + "2FF000000" +
            "07058103100" + "00A" +
            "07050203100" + "00A");

        var interfaces = UsbDescriptorParser.ParseConfiguration(descriptor);
        var match = UsbDescriptorParser.FindIForceInterface(interfaces);

        Assert.NotNull(match);
        Assert.Equal(0, match.Value.Interface.Number);
        Assert.Equal(0xFF, match.Value.Interface.Class);
        Assert.Equal(0x81, match.Value.In.Address);
        Assert.Equal(0x02, match.Value.Out.Address);
        Assert.Equal(16, match.Value.In.MaxPacketSize);
    }

    [Fact]
    public void Returns_null_without_interrupt_out()
    {
        var descriptor = Convert.FromHexString(
            "0902190001010080" + "32" + "09040000010300000" + "0" + "070581031000" + "0A");
        Assert.Null(UsbDescriptorParser.FindIForceInterface(UsbDescriptorParser.ParseConfiguration(descriptor)));
    }
}

public class ConfigStoreTests
{
    [Fact]
    public void Round_trips_through_json()
    {
        var config = new AppConfig
        {
            Input = new InputSettings { PedalMode = PedalMode.Combined, ButtonMap = [1, 0] },
            Output = new OutputSettings { Mode = OutputMode.Both, VJoyDeviceId = 2 },
            ForceFeedback = new Ffb.FfbSettings { Strength = 0.5, InvertForces = true },
        };

        var json = ConfigStore.Serialize(config);
        var loaded = ConfigStore.Deserialize(json)!;

        Assert.Contains("\"Combined\"", json);
        Assert.Equal(PedalMode.Combined, loaded.Input.PedalMode);
        Assert.Equal([1, 0], loaded.Input.ButtonMap);
        Assert.Equal(OutputMode.Both, loaded.Output.Mode);
        Assert.Equal(2u, loaded.Output.VJoyDeviceId);
        Assert.Equal(0.5, loaded.ForceFeedback.Strength);
        Assert.True(loaded.ForceFeedback.InvertForces);
    }

    [Fact]
    public void Broken_file_falls_back_to_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ffbwheel-{Guid.NewGuid()}.json");
        File.WriteAllText(path, "{ not json");
        try
        {
            var config = new ConfigStore(path).Load();
            Assert.Equal(OutputMode.VJoy, config.Output.Mode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_then_load()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ffbwheel-{Guid.NewGuid()}", "config.json");
        try
        {
            var store = new ConfigStore(path);
            store.Save(new AppConfig { StartWithWindows = true });
            Assert.True(store.Load().StartWithWindows);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
