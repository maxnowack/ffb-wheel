using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.IForce;
using FfbWheel.Input;
using FfbWheel.Output;

namespace FfbWheel;

public enum WheelConnectionState
{
    Stopped,
    Searching,
    Connected,
}

/// <summary>Force tests for the settings window and the CLI.</summary>
public enum TestEffect
{
    Spring,
    PushLeft,
    PushRight,
    Vibration,
}

/// <summary>
/// Ties everything together: keeps the wheel connected (also across unplugging),
/// feeds its inputs to the virtual controllers and their force feedback back to the wheel.
/// </summary>
public sealed class WheelService : IDisposable
{
    private const int TestEffectId = -10;

    private readonly Func<AppConfig, IIForceTransport?> _openTransport;
    private readonly IReadOnlyList<IVirtualController> _controllers;
    private readonly List<IVirtualController> _connectedControllers = [];
    private readonly Lock _lock = new();
    private readonly InputProcessor _input;
    private AppConfig _config;
    private IForceDevice? _device;
    private FfbEffectManager? _effects;
    private Thread? _connectThread;
    private CancellationTokenSource? _stop;
    private IForceInputReport? _lastReport;

    /// <param name="openTransport">Opens the wheel; returns <c>null</c> if it is not plugged in.</param>
    public WheelService(
        AppConfig config,
        Func<AppConfig, IIForceTransport?> openTransport,
        IEnumerable<IVirtualController> controllers)
    {
        _config = config;
        _openTransport = openTransport;
        _controllers = controllers.ToList();
        _input = new InputProcessor(config.Input);
        _input.CalibrationChanged += settings => CalibrationChanged?.Invoke(settings);
    }

    public WheelConnectionState State { get; private set; } = WheelConnectionState.Stopped;

    public IForceDeviceInfo? DeviceInfo => _device?.Info;

    public string? TransportDescription { get; private set; }

    public IReadOnlyList<IVirtualController> ConnectedControllers
    {
        get
        {
            lock (_lock)
            {
                return _connectedControllers.ToList();
            }
        }
    }

    public AppConfig Config
    {
        get
        {
            lock (_lock)
            {
                return _config with { Input = _input.Settings };
            }
        }
    }

    public event Action<WheelConnectionState>? StateChanged;

    /// <summary>Raw report and the processed state (raised on the USB read thread).</summary>
    public event Action<IForceInputReport, ControllerState>? InputChanged;

    /// <summary>Every raw packet from and to the wheel, for the diagnostics view.</summary>
    public event Action<string>? PacketLogged;

    public event Action<InputSettings>? CalibrationChanged;

    public event Action<string>? Log;

    public void Start()
    {
        lock (_lock)
        {
            if (_connectThread is not null)
            {
                return;
            }

            ConnectControllersLocked();
            _stop = new CancellationTokenSource();
            _connectThread = new Thread(() => ConnectLoop(_stop.Token))
            {
                IsBackground = true,
                Name = "Wheel connect",
            };
            _connectThread.Start();
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_lock)
        {
            _stop?.Cancel();
            thread = _connectThread;
            _connectThread = null;
        }

        thread?.Join(2000);

        lock (_lock)
        {
            DisconnectDeviceLocked();
            DisconnectControllersLocked();
        }

        SetState(WheelConnectionState.Stopped);
    }

    /// <summary>Applies new settings without reconnecting (unless the output mode changed).</summary>
    public void ApplyConfig(AppConfig config)
    {
        bool outputsChanged;
        lock (_lock)
        {
            outputsChanged = config.Output != _config.Output;
            _config = config;
            _input.UpdateSettings(config.Input);
            _effects?.UpdateSettings(config.ForceFeedback);
        }

        if (outputsChanged && _connectThread is not null)
        {
            lock (_lock)
            {
                DisconnectControllersLocked();
                ConnectControllersLocked();
            }
        }
    }

    /// <summary>See <see cref="InputProcessor.StartCalibration"/>.</summary>
    public bool StartCalibration()
    {
        var report = _lastReport;
        if (report is null)
        {
            return false;
        }

        _input.StartCalibration(report);
        return true;
    }

    public void PlayTest(TestEffect test)
    {
        var effects = _effects;
        if (effects is null)
        {
            return;
        }

        StopTest();
        switch (test)
        {
            case TestEffect.Spring:
                effects.Handle(new FfbCreateEffect(TestEffectId, FfbEffectType.Spring));
                effects.Handle(new FfbSetCondition(TestEffectId, false, 0, 6000, 6000, 10000, 10000, 0));
                effects.Handle(new FfbSetEffect(TestEffectId, FfbEffectType.Spring, null, 0, 255, 1));
                break;

            case TestEffect.PushLeft:
            case TestEffect.PushRight:
                effects.Handle(new FfbCreateEffect(TestEffectId, FfbEffectType.Constant));
                effects.Handle(new FfbSetConstant(TestEffectId, test == TestEffect.PushLeft ? -6000 : 6000));
                effects.Handle(new FfbSetEffect(TestEffectId, FfbEffectType.Constant, 1500, 0, 255, 1));
                break;

            case TestEffect.Vibration:
                effects.Handle(new FfbCreateEffect(TestEffectId, FfbEffectType.Sine));
                effects.Handle(new FfbSetPeriodic(TestEffectId, 6000, 0, 0, 80));
                effects.Handle(new FfbSetEffect(TestEffectId, FfbEffectType.Sine, 1500, 0, 255, 1));
                break;
        }

        effects.Handle(new FfbOperate(TestEffectId, FfbEffectOperation.Start, 1));
    }

    public void StopTest() => _effects?.Handle(new FfbFreeEffect(TestEffectId));

    public void Dispose() => Stop();

    private void ConnectControllersLocked()
    {
        foreach (var controller in _controllers.Where(c => IsEnabled(c, _config.Output)))
        {
            try
            {
                controller.Connect();
                controller.ForceFeedback += OnForceFeedback;
                controller.Rumble += OnRumble;
                _connectedControllers.Add(controller);
                Log?.Invoke($"{controller.Name} bereit.");
            }
            catch (Exception ex)
            {
                Log?.Invoke($"{controller.Name} nicht verfügbar: {ex.Message}");
            }
        }
    }

    private void DisconnectControllersLocked()
    {
        foreach (var controller in _connectedControllers)
        {
            controller.ForceFeedback -= OnForceFeedback;
            controller.Rumble -= OnRumble;
            SafeDispose(controller);
        }

        _connectedControllers.Clear();
    }

    private static bool IsEnabled(IVirtualController controller, OutputSettings output)
    {
        if (controller.Name.Contains("Logitech", StringComparison.OrdinalIgnoreCase))
        {
            // Independent of the mode: only games with the replacement DLL use it.
            return output.LogitechBridge;
        }

        var mode = output.Mode;
        return mode == OutputMode.Both
               || (mode == OutputMode.VJoy && controller.Name.Contains("vJoy", StringComparison.OrdinalIgnoreCase))
               || (mode == OutputMode.Xbox360 && controller.Name.Contains("Xbox", StringComparison.OrdinalIgnoreCase));
    }

    private void ConnectLoop(CancellationToken token)
    {
        var lastError = "";
        while (!token.IsCancellationRequested)
        {
            if (_device is null)
            {
                SetState(WheelConnectionState.Searching);
                try
                {
                    TryConnect();
                    lastError = "";
                }
                catch (Exception ex)
                {
                    if (ex.Message != lastError)
                    {
                        Log?.Invoke($"Verbindung fehlgeschlagen: {ex.Message}");
                        lastError = ex.Message;
                    }
                }
            }

            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(2));
        }
    }

    private void TryConnect()
    {
        var transport = _openTransport(_config);
        if (transport is null)
        {
            return;
        }

        var device = new IForceDevice(transport, message => Log?.Invoke(message));
        try
        {
            device.Initialize();
        }
        catch
        {
            device.Dispose();
            throw;
        }

        device.InputReceived += OnInput;
        device.PacketReceived += packet => PacketLogged?.Invoke($"<- {Convert.ToHexString(packet)}");
        device.PacketSent += packet => PacketLogged?.Invoke($"-> {packet}");
        device.Disconnected += _ =>
        {
            // Called on a device thread: clean up from the outside.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (_lock)
                {
                    if (_device == device)
                    {
                        DisconnectDeviceLocked();
                    }
                }

                SetState(WheelConnectionState.Searching);
            });
        };

        lock (_lock)
        {
            _device = device;
            TransportDescription = transport.Description;
            _effects = new FfbEffectManager(
                new IForceDeviceEffectTarget(device), _config.ForceFeedback, message => Log?.Invoke(message));
            device.Start();
            _effects.Initialize();
        }

        Log?.Invoke($"Verbunden über {transport.Description}");
        SetState(WheelConnectionState.Connected);
    }

    private void DisconnectDeviceLocked()
    {
        var device = _device;
        _device = null;
        _effects = null;
        _lastReport = null;
        device?.Dispose();

        foreach (var controller in _connectedControllers)
        {
            controller.Update(ControllerState.Neutral);
        }
    }

    private void OnInput(IForceInputReport report)
    {
        _lastReport = report;
        var state = _input.Process(report);
        foreach (var controller in ConnectedControllers)
        {
            try
            {
                controller.Update(state);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"{controller.Name}: {ex.Message}");
            }
        }

        InputChanged?.Invoke(report, state);
    }

    private void OnForceFeedback(FfbCommand command) => _effects?.Handle(command);

    private void OnRumble(byte large, byte small) => _effects?.SetRumble(large, small);

    private void SetState(WheelConnectionState state)
    {
        if (State == state)
        {
            return;
        }

        State = state;
        StateChanged?.Invoke(state);
    }

    private static void SafeDispose(IVirtualController controller)
    {
        try
        {
            controller.Dispose();
        }
        catch (Exception)
        {
            // Shutting down anyway.
        }
    }
}
