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
    private readonly Action<string> _log;
    private MemoryMappedFile? _file;
    private MemoryMappedViewAccessor? _view;
    private LogiBridgeSession? _session;
    private CancellationTokenSource? _stop;
    private Thread? _poller;
    private readonly Lock _lock = new();

    public LogitechBridgeController(Func<int[]> buttonMap, Action<string>? log = null)
    {
        _buttonMap = buttonMap;
        _log = log ?? (_ => { });
    }

    public string Name => "Logitech-SDK-Brücke (G29)";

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
        _session = new LogiBridgeSession(new ViewMemory(_view), _buttonMap, command => ForceFeedback?.Invoke(command));
        _session.GameActiveChanged += active =>
        {
            var pid = _session.GameProcessId;
            var game = pid is { } id ? ProcessName(id) : "";
            _log(active
                ? $"Spiel nutzt das Lenkrad über die Logitech-Schnittstelle{game}."
                : "Spiel hat die Logitech-Schnittstelle beendet.");
        };
        _session.ProxyActiveChanged += active =>
        {
            var pid = _session.ProxyProcessId;
            var game = pid is { } id ? ProcessName(id) : "";
            _log(active
                ? $"Spiel liest das Lenkrad über den DirectInput-Adapter{game}."
                : "Spiel liest nicht mehr über den DirectInput-Adapter.");
        };

        lock (_lock)
        {
            _session.Initialize();
        }

        _stop = new CancellationTokenSource();
        _poller = new Thread(() => PollLoop(_stop.Token)) { IsBackground = true, Name = "Logitech bridge" };
        _poller.Start();
    }

    public void Update(ControllerState state)
    {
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

    private void PollLoop(CancellationToken token)
    {
        while (!token.WaitHandle.WaitOne(10))
        {
            try
            {
                lock (_lock)
                {
                    _session?.Poll();
                }
            }
            catch (Exception ex)
            {
                _log($"Logitech-Brücke: {ex.Message}");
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
