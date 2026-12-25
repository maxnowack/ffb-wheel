using FfbWheel.Config;
using FfbWheel.Output;
using FfbWheel.Wheel;
using FfbWheel.Windows.ViGEm;
using FfbWheel.Windows.Logi;
using FfbWheel.Windows.Registration;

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
    private readonly Icon _iconSearching = TrayIcons.Create(Color.Gray);
    private readonly Icon _iconConnected = TrayIcons.Create(Color.FromArgb(0, 150, 70));
    private readonly SynchronizationContext _ui;
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 1500 };
    private readonly LogBuffer _log = new();
    private AppConfig _config;
    private MainForm? _window;

    public TrayContext(bool startHidden)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _config = _store.Load();

        var controllers = new List<IVirtualController>
        {
            new Xbox360Controller(() => _config.Output),
            new LogitechBridgeController(() => _config.Output.LogitechButtonMap, _log.Add),
        };

        _service = new WheelService(
            _config,
            config => HidWheelTransport.TryOpen(config.VendorId, config.ProductId),
            controllers);
        _service.Log += _log.Add;
        _service.StateChanged += state => _ui.Post(_ => OnStateChanged(state), null);
        _service.CalibrationChanged += _ => _ui.Post(_ => ScheduleSave(), null);

        _statusItem = new ToolStripMenuItem("Lenkrad wird gesucht ...") { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Fenster öffnen", null, (_, _) => ShowWindow());
        menu.Items.Add("Beenden", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = _iconSearching,
            Text = "FFB Wheel – Lenkrad wird gesucht",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };

        ApplyRegistration();
        _service.Start();

        if (!startHidden)
        {
            ShowWindow();
        }
    }

    public AppConfig Config => _config;

    public WheelService Service => _service;

    public LogBuffer Log => _log;

    /// <summary>Called by the window when a setting changed.</summary>
    public void UpdateConfig(AppConfig config)
    {
        var autostartChanged = config.StartWithWindows != _config.StartWithWindows;
        _config = config;
        _service.ApplyConfig(config);
        ApplyRegistration();
        if (autostartChanged)
        {
            try
            {
                Autostart.Apply(config.StartWithWindows);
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
        _saveTimer.Stop();
        SaveNow();
        _tray.Visible = false;
        _service.Dispose();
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

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        try
        {
            // Includes the calibration learned while driving.
            _config = _service.Config with
            {
                Output = _config.Output,
                ForceFeedback = _config.ForceFeedback,
                StartWithWindows = _config.StartWithWindows,
            };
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
        _tray.Text = $"FFB Wheel – {text}";

        if (connected)
        {
            _tray.ShowBalloonTip(2000, "FFB Wheel", "Lenkrad verbunden – bereit zum Spielen.", ToolTipIcon.Info);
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
