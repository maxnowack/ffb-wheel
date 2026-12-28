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

    /// <summary>
    /// Rotation from lock to lock after which the wheel should resist, or null for the wheel's own stop.
    /// </summary>
    int? EndStopDegrees => null;

    /// <summary>
    /// Offers the current force of the end stop. Returns false if the tool has to play it, true if
    /// the controller takes care of it (or no game needs it right now).
    /// </summary>
    bool TakeEndStop(int force) => false;

    /// <summary>Force feedback commands from games (Logitech bridge).</summary>
    event Action<FfbCommand>? ForceFeedback;

    /// <summary>Rumble from games: large motor, small motor (0 .. 255).</summary>
    event Action<byte, byte>? Rumble;
}
