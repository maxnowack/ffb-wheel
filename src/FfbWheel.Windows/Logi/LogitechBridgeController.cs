using System.IO.MemoryMappedFiles;
using FfbWheel.Ffb;
using FfbWheel.Input;
using FfbWheel.Logi;
using FfbWheel.Output;

namespace FfbWheel.Windows.Logi;

/// <summary>
/// Serves games that use the Logitech Steering Wheel SDK (e.g. NFS Payback, which only
/// accepts G29/G920). The replacement SDK DLL from native/logi-bridge is copied into the game
/// folder; it reads the wheel from shared memory and writes the game's force requests back,
/// which this class turns into real forces.
/// </summary>
public sealed class LogitechBridgeController : IVirtualController
{
    private readonly Func<int[]> _buttonMap;
    private readonly Func<InputSettings> _input;
    private readonly Action<string> _log;
    private MemoryMappedFile? _file;
    private MemoryMappedViewAccessor? _view;
    private LogiBridgeSession? _session;
    private CancellationTokenSource? _stop;
    private Thread? _poller;
    private readonly Lock _lock = new();
    private readonly List<FfbCommand> _pending = [];
    private bool _polling;
    private const int PollIntervalMs = 2;

    public LogitechBridgeController(Func<int[]> buttonMap, Func<InputSettings> input, Action<string>? log = null)
    {
        _input = input;
        _buttonMap = buttonMap;
        _log = log ?? (_ => { });
    }

    public string Name => Loc.T("Logitech SDK bridge (G29)");

    public event Action<FfbCommand>? ForceFeedback;

    public event Action<byte, byte>? Rumble
    {
        add { }
        remove { }
    }

    public void Connect()
    {
        _file = MemoryMappedFile.CreateOrOpen(LogiBridgeLayout.MapName, LogiBridgeLayout.Size);
        _view = _file.CreateViewAccessor(0, LogiBridgeLayout.Size);
        _session = new LogiBridgeSession(new ViewMemory(_view), _buttonMap, Send,
            rangeRatio: () => Math.Min(_input().GameSteeringDegrees / (double)Math.Max(_input().WheelDegrees, 1), 1));
        _session.GameActiveChanged += active =>
        {
            var pid = _session.GameProcessId;
            var game = pid is { } id ? ProcessName(id) : "";
            _log(active
                ? Loc.F($"Game uses the wheel through the Logitech interface{game}.")
                : Loc.T("Game has closed the Logitech interface."));
        };
        _session.ProxyActiveChanged += active =>
        {
            var pid = _session.ProxyProcessId;
            var game = pid is { } id ? ProcessName(id) : "";
            _log(active
                ? Loc.F($"Game reads the wheel through the DirectInput adapter{game}.")
                : Loc.T("Game no longer reads through the DirectInput adapter."));
        };

        lock (_lock)
        {
            _session.Initialize();
        }

        _stop = new CancellationTokenSource();
        _poller = new Thread(() => PollLoop(_stop.Token)) { IsBackground = true, Name = "Logitech bridge" };
        _poller.Start();
    }

    public int? EndStopDegrees => _input().GameSteeringDegrees;

    public bool TakeEndStop(int force)
    {
        lock (_lock)
        {
            return _session?.TakeEndStop(force) ?? true;
        }
    }

    public void Update(ControllerState state)
    {
        var input = _input();
        state = state with
        {
            Steering = SteeringRange.Scale(state.Steering, input.WheelDegrees, input.GameSteeringDegrees),
        };
        lock (_lock)
        {
            _session?.WriteInput(state);
        }
    }

    public void Dispose()
    {
        _stop?.Cancel();
        _poller?.Join(500);
        lock (_lock)
        {
            _session?.Shutdown();
            _session = null;
        }

        _view?.Dispose();
        _file?.Dispose();
        _view = null;
        _file = null;
    }

    /// <summary>While polling, forces wait until the lock is released: writing to the wheel takes time.</summary>
    private void Send(FfbCommand command)
    {
        if (_polling)
        {
            _pending.Add(command);
        }
        else
        {
            ForceFeedback?.Invoke(command);
        }
    }

    private void PollLoop(CancellationToken token)
    {
        using var wait = new HighResolutionWait();
        while (!token.IsCancellationRequested)
        {
            wait.Wait(PollIntervalMs);
            try
            {
                var active = false;
                var rpm = 0;
                lock (_lock)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    _polling = true;
                    try
                    {
                        _session?.Poll();
                        active = _session?.GameActive ?? false;
                        rpm = _session?.Rpm ?? 0;
                    }
                    finally
                    {
                        _polling = false;
                    }
                }

                foreach (var command in _pending)
                {
                    ForceFeedback?.Invoke(command);
                }

                _pending.Clear();
                ForceFeedback?.Invoke(new FfbTick(active, rpm));
            }
            catch (Exception ex)
            {
                _pending.Clear();
                _log(Loc.F($"Logitech bridge: {ex.Message}"));
                token.WaitHandle.WaitOne(1000);
            }
        }
    }

    private static string ProcessName(int id)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            return $" ({process.ProcessName})";
        }
        catch (ArgumentException)
        {
            return "";
        }
    }

    private sealed class ViewMemory(MemoryMappedViewAccessor view) : ILogiSharedMemory
    {
        public int ReadInt32(int offset) => view.ReadInt32(offset);

        public void WriteInt32(int offset, int value) => view.Write(offset, value);

        public void WriteBytes(int offset, ReadOnlySpan<byte> data) =>
            view.WriteArray(offset, data.ToArray(), 0, data.Length);
    }
}
