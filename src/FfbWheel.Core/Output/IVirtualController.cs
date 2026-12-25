using FfbWheel.Ffb;
using FfbWheel.Input;

namespace FfbWheel.Output;

/// <summary>A virtual game controller that mirrors the wheel (Xbox 360, Logitech bridge).</summary>
public interface IVirtualController : IDisposable
{
    string Name { get; }

    /// <summary>Connects the virtual device. Throws with a readable message on failure.</summary>
    void Connect();

    void Update(ControllerState state);

    /// <summary>Force feedback commands from games (Logitech bridge).</summary>
    event Action<FfbCommand>? ForceFeedback;

    /// <summary>Rumble from games: large motor, small motor (0 .. 255).</summary>
    event Action<byte, byte>? Rumble;
}
