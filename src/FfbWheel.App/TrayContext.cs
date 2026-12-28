using FfbWheel.Ffb;
using FfbWheel.Config;
using FfbWheel.Output;
using FfbWheel.Wheel;
using FfbWheel.Windows.ViGEm;
using FfbWheel.Windows.Logi;
using FfbWheel.Windows.Registration;
using FfbWheel.Windows.Setup;

namespace FfbWheel.App;

/// <summary>
/// The tool lives in the notification area. It connects the wheel on its own,
/// including after unplugging, so after the one-time setup there is nothing to do.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly ConfigStore _store = new();
    private readonly WheelService _service;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _forceItem;
    private readonly Icon _iconSearching = TrayIcons.Create(Color.Gray);
    private readonly Icon _iconConnected = TrayIcons.Create(Color.FromArgb(0, 150, 70));
    private readonly SynchronizationContext _ui;
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 1500 };
    private readonly LogBuffer _log = new();
    private readonly ForceRecorder _recorder = new(
        Logs.Folder,
        typeof(TrayContext).Assembly.GetName().Version?.ToString(3) ?? "");
    private readonly System.Windows.Forms.Timer _gameTimer = new() { Interval = 10 * 60 * 1000 };
    private readonly HashSet<string> _announcedGames = new(StringComparer.OrdinalIgnoreCase);
    private AppConfig _config;
    private bool _settingUpGames;
    private bool _balloonOffersGameSetup;
    private MainForm? _window;

    public TrayContext(bool startHidden)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _config = _store.Load();

        var controllers = new List<IVirtualController>
        {
            new Xbox360Controller(() => _config.Output, () => _config.Input),
            new LogitechBridgeController(() => _config.Output.LogitechButtonMap, () => _config.Input, _log.Add),
        };

        _service = new WheelService(
            _config,
            config => HidWheelTransport.TryOpen(config.VendorId, config.ProductId),
            controllers);
        _service.ForceSampled += _recorder.Add;
        _service.GameForceReceived += _recorder.Add;
        _service.PositionJumped += n => _recorder.Mark($"Positionssprung {n}");
        _service.InputChanged += (_, state) => _recorder.SetInput(state.Gas, state.Brake, (uint)state.Buttons);
        _recorder.SetTuning(_config.ForceFeedback);
        _recorder.Enabled = _config.RecordDrives;
        Tuner = new FeelTuner(
            () => _config.ForceFeedback,
            feel => UpdateConfig(Config with { ForceFeedback = feel }),
            () => SetForceFeedback(!_config.ForceFeedback.Enabled),
            _recorder,
            _log.Add);
        _service.Log += _log.Add;
        _service.StateChanged += state => _ui.Post(_ => OnStateChanged(state), null);
        _service.CalibrationChanged += _ => _ui.Post(_ => ScheduleSave(), null);

        _statusItem = new ToolStripMenuItem("Lenkrad wird gesucht ...") { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Fenster öffnen", null, (_, _) => ShowWindow());
        _forceItem = new ToolStripMenuItem("Force Feedback", null, (_, _) => SetForceFeedback(!_config.ForceFeedback.Enabled))
        {
            Checked = _config.ForceFeedback.Enabled,
        };
        menu.Items.Add(_forceItem);
        menu.Items.Add("Need for Speed einrichten", null, (_, _) => SetUpGames(allowElevation: true));
        menu.Items.Add("Beenden", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = _iconSearching,
            Text = $"{AppInfo.Name} – Lenkrad wird gesucht",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_balloonOffersGameSetup)
            {
                SetUpGames(allowElevation: true);
            }
        };

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };

        ApplyRegistration();
        _service.Start();

        Signals.Listen(Signals.Show, () => _ui.Post(_ => ShowWindow(), null));
        Signals.Listen(Signals.Quit, () => _ui.Post(_ => ExitThread(), null));

        // Also finds games that are installed later or lost the DLLs through an update.
        _gameTimer.Tick += (_, _) => SetUpGames(allowElevation: false);
        _gameTimer.Start();
        SetUpGames(allowElevation: false);

        if (!startHidden)
        {
            ShowWindow();
        }
    }

    /// <summary>All settings, including the calibration learned while driving.</summary>
    public AppConfig Config => _config with { Input = _service.Config.Input };

    public WheelService Service => _service;

    public LogBuffer Log => _log;

    public FeelTuner Tuner { get; }

    public event Action<bool>? ForceFeedbackChanged;

    /// <summary>Turns all forces of the wheel on or off, for every game.</summary>
    public void SetForceFeedback(bool enabled)
    {
        if (enabled == _config.ForceFeedback.Enabled)
        {
            return;
        }

        var config = Config;
        UpdateConfig(config with { ForceFeedback = config.ForceFeedback with { Enabled = enabled } });
        _forceItem.Checked = enabled;
        ForceFeedbackChanged?.Invoke(enabled);
    }

    /// <summary>Called by the window when a setting changed.</summary>
    public void UpdateConfig(AppConfig config)
    {
        var autostartChanged = config.StartWithWindows != _config.StartWithWindows;
        _config = config;
        _recorder.SetTuning(config.ForceFeedback);
        _recorder.Enabled = config.RecordDrives;
        _service.ApplyConfig(config);
        ApplyRegistration();
        if (autostartChanged)
        {
            try
            {
                Autostart.Apply(config.StartWithWindows, Environment.ProcessPath!);
            }
            catch (Exception ex)
            {
                _log.Add($"Autostart konnte nicht geändert werden: {ex.Message}");
            }
        }

        ScheduleSave();
    }

    protected override void ExitThreadCore()
    {
        Tuner.Stop();
        _gameTimer.Stop();
        _saveTimer.Stop();
        SaveNow();
        _tray.Visible = false;
        _service.Dispose();
        Tuner.Dispose();
        _recorder.Dispose();
        _window?.Close();
        _tray.Dispose();
        base.ExitThreadCore();
    }

    /// <summary>Lists the wheel as a driving wheel in DirectInput (or stops doing so).</summary>
    private void ApplyRegistration()
    {
        try
        {
            if (!_config.Output.RegisterAsWheel)
            {
                WheelRegistration.UnregisterForCurrentUser();
            }
            else if (WheelRegistration.RegisterForCurrentUser(24))
            {
                _log.Add("Als Lenkrad angemeldet. Wirksam nach erneutem Anstecken oder einem Neustart.");
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            _log.Add($"Anmeldung als Lenkrad fehlgeschlagen: {ex.Message}");
        }
    }

    /// <summary>Remembers where DLLs were installed or removed, for uninstalling and the automatic setup.</summary>
    public void RememberGame(string folder, bool installed)
    {
        string[] Without(string[] list) =>
            list.Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)).ToArray();

        _config = _config with
        {
            GameFolders = installed ? [.. Without(_config.GameFolders), folder] : Without(_config.GameFolders),
            SkippedGameFolders = installed ? Without(_config.SkippedGameFolders) : [.. Without(_config.SkippedGameFolders), folder],
        };
        ScheduleSave();
    }

    /// <summary>
    /// Sets up known games. Without <paramref name="allowElevation"/> (in the background) it never
    /// asks for admin rights but shows a notification to click on.
    /// </summary>
    public async void SetUpGames(bool allowElevation)
    {
        if (_settingUpGames || (!allowElevation && !_config.SetUpGamesAutomatically))
        {
            return;
        }

        _settingUpGames = true;
        try
        {
            // Asking for it explicitly also covers games the user had removed.
            string[] skipped = allowElevation ? [] : _config.SkippedGameFolders;
            var results = await Task.Run(() => AutoGameSetup.Run(allowElevation, refresh: false, skipped));
            foreach (var result in results)
            {
                if (result.Outcome == GameSetupOutcome.Done
                    || (result.Outcome == GameSetupOutcome.AlreadyDone && !_config.GameFolders.Contains(result.Folder)))
                {
                    RememberGame(result.Folder, installed: true);
                }

                if (allowElevation || result.Outcome == GameSetupOutcome.Done || _announcedGames.Add(result.Folder))
                {
                    _log.Add(Installation.Describe(result));
                    if (!allowElevation && result.Outcome == GameSetupOutcome.NeedsAdmin)
                    {
                        ShowBalloon($"{result.Game.Name} gefunden. Hier klicken, um das Lenkrad dafür einzurichten.", offersGameSetup: true);
                    }
                }
            }

            if (allowElevation)
            {
                ShowBalloon(results.Count == 0
                    ? "Need for Speed Payback oder Heat wurde nicht gefunden."
                    : string.Join("\r\n", results.Select(Installation.Describe)));
            }
        }
        catch (Exception ex)
        {
            _log.Add($"Spiele konnten nicht eingerichtet werden: {ex.Message}");
        }
        finally
        {
            _settingUpGames = false;
        }
    }

    private void ShowBalloon(string text, bool offersGameSetup = false)
    {
        _balloonOffersGameSetup = offersGameSetup;
        _tray.ShowBalloonTip(4000, AppInfo.Name, text, ToolTipIcon.Info);
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        try
        {
            _config = Config;
            _store.Save(_config);
        }
        catch (Exception ex)
        {
            _log.Add($"Einstellungen konnten nicht gespeichert werden: {ex.Message}");
        }
    }

    private void ShowWindow()
    {
        if (_window is null || _window.IsDisposed)
        {
            _window = new MainForm(this);
        }

        _window.Show();
        _window.WindowState = FormWindowState.Normal;
        _window.Activate();
    }

    private void OnStateChanged(WheelConnectionState state)
    {
        var connected = state == WheelConnectionState.Connected;
        _tray.Icon = connected ? _iconConnected : _iconSearching;
        var text = connected ? "Lenkrad verbunden" : "Lenkrad wird gesucht ...";
        _statusItem.Text = text;
        _tray.Text = $"{AppInfo.Name} – {text}";

        if (connected)
        {
            ShowBalloon("Lenkrad verbunden – bereit zum Spielen.");
        }

        _window?.OnConnectionChanged();
    }
}

/// <summary>Thread-safe log for the log tab.</summary>
internal sealed class LogBuffer
{
    private const int MaxLines = 500;
    private readonly LinkedList<string> _lines = new();
    private readonly Lock _lock = new();

    public event Action<string>? Added;

    public void Add(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        lock (_lock)
        {
            _lines.AddLast(line);
            while (_lines.Count > MaxLines)
            {
                _lines.RemoveFirst();
            }
        }

        Added?.Invoke(line);
    }

    public string[] Snapshot()
    {
        lock (_lock)
        {
            return _lines.ToArray();
        }
    }
}
