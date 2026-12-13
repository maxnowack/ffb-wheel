using FfbWheel.Ffb;
using FfbWheel.Input;

namespace FfbWheel.Output;

/// <summary>A virtual game controller that mirrors the wheel (vJoy, Xbox 360, ...).</summary>
public interface IVirtualController : IDisposable
{
    string Name { get; }

    /// <summary>Connects the virtual device. Throws with a readable message on failure.</summary>
    void Connect();

    void Update(ControllerState state);

    /// <summary>Force feedback commands from games (vJoy).</summary>
    event Action<FfbCommand>? ForceFeedback;

    /// <summary>Rumble from games: large motor, small motor (0 .. 255).</summary>
    event Action<byte, byte>? Rumble;
}
