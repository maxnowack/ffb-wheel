using System.Diagnostics;
using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.Input;
using FfbWheel.Output;
using FfbWheel.Wheel;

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

    private readonly Func<AppConfig, IWheelTransport?> _openTransport;
    private readonly IReadOnlyList<IVirtualController> _controllers;
    private readonly List<IVirtualController> _connectedControllers = [];
    private readonly Lock _lock = new();
    private readonly InputProcessor _input;
    private AppConfig _config;
    private WheelDevice? _device;
    private FfbEffectManager? _effects;
    private Thread? _connectThread;
    private CancellationTokenSource? _stop;
    private WheelInputReport? _lastReport;
    private PositionGuard _guard = new();

    /// <param name="openTransport">Opens the wheel; returns <c>null</c> if it is not plugged in.</param>
    public WheelService(
        AppConfig config,
        Func<AppConfig, IWheelTransport?> openTransport,
        IEnumerable<IVirtualController> controllers)
    {
        _config = config;
        _openTransport = openTransport;
        _controllers = controllers.ToList();
        _input = new InputProcessor(config.Input);
        _input.CalibrationChanged += settings => CalibrationChanged?.Invoke(settings);
    }

    public WheelConnectionState State { get; private set; } = WheelConnectionState.Stopped;

    public WheelDeviceInfo? DeviceInfo => _device?.Info;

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

    /// <summary>Raw report and the processed state (raised on the wheel's read thread).</summary>
    public event Action<WheelInputReport, ControllerState>? InputChanged;

    /// <summary>Every raw packet from and to the wheel, for the diagnostics view.</summary>
    public event Action<string>? PacketLogged;

    public event Action<InputSettings>? CalibrationChanged;

    /// <summary>Raised every few milliseconds while a game drives the wheel through the Logitech interface.</summary>
    public event Action<ForceSample>? ForceSampled;

    /// <summary>Raised for every force request of a game.</summary>
    public event Action<FfbCommand>? GameForceReceived;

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
            _effects?.SetCentering(config.Output.Mode == OutputMode.Xbox360);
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

    /// <summary>
    /// Runs a <see cref="WheelMeasurement"/> and returns its summary. Blocks for about 25 seconds.
    /// Throws <see cref="InvalidOperationException"/> if no wheel is connected.
    /// </summary>
    public string Measure(Action<string> write, CancellationToken cancel)
    {
        var effects = _effects ?? throw new InvalidOperationException(Loc.T("No wheel connected."));
        StopTest();
        var measurement = new WheelMeasurement(effects, write, cancel);
        void OnMoved(WheelInputReport report, ControllerState state) => measurement.Moved(Degrees(report));
        InputChanged += OnMoved;
        try
        {
            return measurement.Run();
        }
        finally
        {
            InputChanged -= OnMoved;
        }
    }

    private double Degrees(WheelInputReport report)
    {
        var settings = _input.Settings;
        return SteeringRange.Position(report, settings.Steering) * settings.WheelDegrees / 2;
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
                Log?.Invoke(Loc.F($"{controller.Name} ready."));
            }
            catch (Exception ex)
            {
                Log?.Invoke(Loc.F($"{controller.Name} not available: {ex.Message}"));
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

        return output.Mode == OutputMode.Xbox360;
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
                        Log?.Invoke(Loc.F($"Connection failed: {ex.Message}"));
                        lastError = ex.Message;
                    }
                }
            }

            for (var i = 0; i < 8 && !token.IsCancellationRequested; i++)
            {
                _effects?.KeepDisabled();
                token.WaitHandle.WaitOne(250);
            }
        }
    }

    private void TryConnect()
    {
        var transport = _openTransport(_config);
        if (transport is null)
        {
            return;
        }

        WheelDevice device;
        try
        {
            device = new WheelDevice(transport);
        }
        catch
        {
            transport.Dispose();
            throw;
        }

        device.InputReceived += OnInput;
        device.PacketReceived += packet => PacketLogged?.Invoke($"<- {Convert.ToHexString(packet)}");
        device.PacketSent += packet => PacketLogged?.Invoke($"-> {Convert.ToHexString(packet)}");
        device.Disconnected += () =>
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
            _effects = new FfbEffectManager(device, _config.ForceFeedback, message => Log?.Invoke(message));
            _guard = new PositionGuard();
            _effects.Sampled += sample => ForceSampled?.Invoke(sample);
            device.Start();
            _effects.SetCentering(_config.Output.Mode == OutputMode.Xbox360);
        }

        Log?.Invoke(Loc.F($"Connected: {transport.Description}"));
        SetState(WheelConnectionState.Connected);
    }

    private void DisconnectDeviceLocked()
    {
        var device = _device;
        _effects?.Close();
        _device = null;
        _effects = null;
        _lastReport = null;
        device?.Dispose();

        foreach (var controller in _connectedControllers)
        {
            controller.Update(ControllerState.Neutral);
            controller.TakeEndStop(0);
        }
    }

    /// <summary>Raised when the wheel corrected its position by itself, with the number of times so far.</summary>
    public event Action<int>? PositionJumped;

    private WheelInputReport Steady(WheelInputReport report)
    {
        var settings = _input.Settings;
        var steering = settings.Steering;
        if (steering.Source == AxisSource.None)
        {
            return report;
        }

        var jumps = _guard.Jumps;
        _guard.Filter(Degrees(report), Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        if (_guard.Jumps != jumps)
        {
            PositionJumped?.Invoke(_guard.Jumps);
        }

        if (_guard.Offset == 0)
        {
            return report;
        }

        var axis = (int)steering.Source - 1;
        var perDegree = (steering.Maximum - steering.Minimum) / (double)settings.WheelDegrees;
        return report.WithAxis(axis, report.Axis(axis) + (int)Math.Round(_guard.Offset * perDegree));
    }

    private void OnInput(WheelInputReport report)
    {
        report = Steady(report);
        _lastReport = report;
        _effects?.Moved(Degrees(report));
        var state = _input.Process(report);
        _effects?.SetPedals(state.Gas, state.Brake);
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

        UpdateEndStop(report);
        InputChanged?.Invoke(report, state);
    }

    /// <summary>Resists at the end of the rotation that games use, which is less than the wheel's own.</summary>
    private void UpdateEndStop(WheelInputReport report)
    {
        var input = _input.Settings;
        var position = SteeringRange.Position(report, input.Steering);
        var force = 0;
        foreach (var controller in ConnectedControllers)
        {
            if (controller.EndStopDegrees is not { } limit)
            {
                continue;
            }

            var wanted = SteeringRange.StopForce(position, input.WheelDegrees, limit);
            if (!controller.TakeEndStop(wanted) && Math.Abs(wanted) > Math.Abs(force))
            {
                force = wanted;
            }
        }

        _effects?.SetEndStop(force);
    }

    private void OnForceFeedback(FfbCommand command)
    {
        _effects?.Handle(command);
        if (command is not FfbTick)
        {
            GameForceReceived?.Invoke(command);
        }
    }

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
