using FfbWheel.IForce;

namespace FfbWheel.Ffb;

/// <summary>What <see cref="FfbEffectManager"/> needs from the device.</summary>
public interface IIForceEffectTarget
{
    EffectMemoryAllocator Memory { get; }

    byte? AllocateChannel();

    void FreeChannel(byte channel);

    void ResetEffectBookkeeping();

    void Send(IForcePacket packet);
}

/// <summary>Adapts <see cref="IForceDevice"/> to <see cref="IIForceEffectTarget"/>.</summary>
public sealed class IForceDeviceEffectTarget(IForceDevice device) : IIForceEffectTarget
{
    public EffectMemoryAllocator Memory => device.Memory;

    public byte? AllocateChannel() => device.AllocateChannel();

    public void FreeChannel(byte channel) => device.FreeChannel(channel);

    public void ResetEffectBookkeeping() => device.ResetEffectBookkeeping();

    public void Send(IForcePacket packet) => device.Send(packet);
}
