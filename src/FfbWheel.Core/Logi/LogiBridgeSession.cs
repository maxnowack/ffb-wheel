using System.Buffers.Binary;
using FfbWheel.Ffb;
using FfbWheel.Input;

namespace FfbWheel.Logi;

/// <summary>Access to the shared memory block (a memory-mapped file on Windows, an array in tests).</summary>
public interface ILogiSharedMemory
{
    int ReadInt32(int offset);

    void WriteInt32(int offset, int value);

    void WriteBytes(int offset, ReadOnlySpan<byte> data);
}

public sealed class ArraySharedMemory(byte[] buffer) : ILogiSharedMemory
{
    public byte[] Buffer { get; } = buffer;

    public int ReadInt32(int offset) => Volatile.Read(ref System.Runtime.CompilerServices.Unsafe.As<byte, int>(ref Buffer[offset]));

    public void WriteInt32(int offset, int value) =>
        Volatile.Write(ref System.Runtime.CompilerServices.Unsafe.As<byte, int>(ref Buffer[offset]), value);

    public void WriteBytes(int offset, ReadOnlySpan<byte> data) => data.CopyTo(Buffer.AsSpan(offset));
}

/// <summary>
/// The tool's side of the Logitech SDK bridge: publishes the wheel's state for the game DLL
/// and turns the game's force requests into effects.
/// </summary>
public sealed class LogiBridgeSession
{
    /// <summary>The game counts as gone when its DLL stops calling LogiUpdate() for this long.</summary>
    public const int GameTimeoutMs = 2000;

    private readonly ILogiSharedMemory _memory;
    private readonly Func<int[]> _buttonMap;
    private readonly Func<long> _clockMs;
    private readonly LogiForceTranslator _translator;
    private readonly byte[] _input = new byte[LogiBridgeLayout.InputSize];
    private int _toolHeartbeat;
    private int _inputSequence;
    private int _lastGameHeartbeat;
    private long _lastGameActivityMs = long.MinValue;
    private int _lastForceSequence = -1;
    private int _lastProxyHeartbeat;
    private long _lastProxyActivityMs = long.MinValue;

    public LogiBridgeSession(
        ILogiSharedMemory memory, Func<int[]> buttonMap, Action<FfbCommand> send, Func<long>? clockMs = null,
        Func<double>? rangeRatio = null)
    {
        _memory = memory;
        _buttonMap = buttonMap;
        _clockMs = clockMs ?? (() => Environment.TickCount64);
        _translator = new LogiForceTranslator(send, rangeRatio);
    }

    public bool GameActive { get; private set; }

    public int? GameProcessId => GameActive ? _memory.ReadInt32(LogiBridgeLayout.GameProcessIdOffset) : null;

    /// <summary>Engine speed as the game shows it on the wheel's lights, 0 if unknown.</summary>
    public int Rpm => GameActive ? _memory.ReadInt32(LogiBridgeLayout.RpmOffset) : 0;

    /// <summary>Raised with true when a game starts using the bridge, false when it stops.</summary>
    public event Action<bool>? GameActiveChanged;

    /// <summary>A game reads the wheel through the dinput8.dll adapter.</summary>
    public bool ProxyActive { get; private set; }

    public int? ProxyProcessId => ProxyActive ? _memory.ReadInt32(LogiBridgeLayout.ProxyProcessIdOffset) : null;

    /// <summary>Raised with true when a game starts reading through the dinput8.dll adapter, false when it stops.</summary>
    public event Action<bool>? ProxyActiveChanged;

    public void Initialize()
    {
        _memory.WriteInt32(LogiBridgeLayout.MagicOffset, LogiBridgeLayout.Magic);
        _memory.WriteInt32(LogiBridgeLayout.VersionOffset, LogiBridgeLayout.Version);
        _memory.WriteInt32(LogiBridgeLayout.WheelConnectedOffset, 1);
        _inputSequence = _memory.ReadInt32(LogiBridgeLayout.InputSequenceOffset) & ~1;
        // Counters left over from an earlier run are not a sign of life.
        _lastGameHeartbeat = _memory.ReadInt32(LogiBridgeLayout.GameHeartbeatOffset);
        _lastProxyHeartbeat = _memory.ReadInt32(LogiBridgeLayout.ProxyHeartbeatOffset);
        WriteInput(ControllerState.Neutral);
    }

    /// <summary>Marks the bridge as gone (tool closing): the game then sees no wheel.</summary>
    public void Shutdown()
    {
        _memory.WriteInt32(LogiBridgeLayout.WheelConnectedOffset, 0);
        _memory.WriteInt32(LogiBridgeLayout.EndStopForceOffset, 0);
        WriteInput(ControllerState.Neutral);
        _translator.Reset();
    }

    public void WriteInput(ControllerState state)
    {
        Encode(state, _buttonMap(), _input);
        _memory.WriteInt32(LogiBridgeLayout.InputSequenceOffset, ++_inputSequence); // odd: writing
        _memory.WriteBytes(LogiBridgeLayout.InputOffset, _input);
        _memory.WriteInt32(LogiBridgeLayout.InputSequenceOffset, ++_inputSequence); // even: done
    }

    /// <summary>
    /// Passes the end stop on to the dinput8.dll adapter: there the game owns the wheel's effects, so
    /// only the adapter can add one safely. Returns false if the tool has to play it because the
    /// game's forces come through the SDK bridge.
    /// </summary>
    public bool TakeEndStop(int force)
    {
        _memory.WriteInt32(LogiBridgeLayout.EndStopForceOffset, GameActive ? 0 : force);
        return !GameActive;
    }

    /// <summary>Call regularly (about every 10 ms).</summary>
    public void Poll()
    {
        var now = _clockMs();
        _memory.WriteInt32(LogiBridgeLayout.ToolHeartbeatOffset, ++_toolHeartbeat);

        var gameHeartbeat = _memory.ReadInt32(LogiBridgeLayout.GameHeartbeatOffset);
        if (gameHeartbeat != _lastGameHeartbeat)
        {
            _lastGameHeartbeat = gameHeartbeat;
            _lastGameActivityMs = now;
        }

        var active = _lastGameActivityMs != long.MinValue && now - _lastGameActivityMs < GameTimeoutMs;
        if (active != GameActive)
        {
            GameActive = active;
            if (!active)
            {
                _translator.Reset();
                _lastForceSequence = -1;
            }

            GameActiveChanged?.Invoke(active);
        }

        if (active && TryReadForces(out var state))
        {
            _translator.Apply(state);
        }

        var proxyHeartbeat = _memory.ReadInt32(LogiBridgeLayout.ProxyHeartbeatOffset);
        if (proxyHeartbeat != _lastProxyHeartbeat)
        {
            _lastProxyHeartbeat = proxyHeartbeat;
            _lastProxyActivityMs = now;
        }

        var proxy = _lastProxyActivityMs != long.MinValue && now - _lastProxyActivityMs < GameTimeoutMs;
        if (proxy != ProxyActive)
        {
            ProxyActive = proxy;
            ProxyActiveChanged?.Invoke(proxy);
        }
    }

    private bool TryReadForces(out LogiForceState state)
    {
        Span<int> fields = stackalloc int[LogiBridgeLayout.ForceFieldCount];
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var before = _memory.ReadInt32(LogiBridgeLayout.ForceOffset);
            if ((before & 1) != 0)
            {
                Thread.SpinWait(50);
                continue;
            }

            if (before == _lastForceSequence)
            {
                break; // nothing new
            }

            for (var i = 0; i < fields.Length; i++)
            {
                fields[i] = _memory.ReadInt32(LogiBridgeLayout.ForceOffset + i * 4);
            }

            if (_memory.ReadInt32(LogiBridgeLayout.ForceOffset) == before)
            {
                _lastForceSequence = before;
                state = LogiForceState.FromFields(fields);
                return true;
            }
        }

        state = LogiForceState.Idle;
        return false;
    }

    /// <summary>
    /// Fills a DIJOYSTATE2 the way the Logitech SDK reports a G29 with separate pedals:
    /// wheel on X (-32768 .. 32767), gas on Y and brake on Rz (32767 released .. -32768 pressed),
    /// clutch on slider 0, hat on POV 0 in hundredths of a degree, buttons 0x80 when pressed.
    /// </summary>
    public static void Encode(ControllerState state, int[] buttonMap, Span<byte> target)
    {
        target.Clear();
        static int Pedal(double value) => (int)Math.Round(32767 - Math.Clamp(value, 0, 1) * 65535);

        Write(target, LogiBridgeLayout.StateX, (int)Math.Round(Math.Clamp(state.Steering, -1, 1) * 32767));
        if (state.PedalMode == PedalMode.Combined)
        {
            Write(target, LogiBridgeLayout.StateY, (int)Math.Round(state.CombinedPedals * 32767));
            Write(target, LogiBridgeLayout.StateRz, 32767);
        }
        else
        {
            Write(target, LogiBridgeLayout.StateY, Pedal(state.Gas));
            Write(target, LogiBridgeLayout.StateRz, Pedal(state.Brake));
        }

        Write(target, LogiBridgeLayout.StateSlider0, 32767);
        for (var pov = 0; pov < 4; pov++)
        {
            Write(target, LogiBridgeLayout.StatePov0 + pov * 4,
                pov == 0 && state.Hat >= 0 ? state.Hat * 4500 : -1);
        }

        for (var i = 0; i < Math.Min(buttonMap.Length, 32); i++)
        {
            var mapped = buttonMap[i];
            if (mapped is >= 0 and < LogiBridgeLayout.ButtonCount && state.IsPressed(i))
            {
                target[LogiBridgeLayout.StateButtons + mapped] = 0x80;
            }
        }
    }

    private static void Write(Span<byte> target, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(target[offset..], value);
}
