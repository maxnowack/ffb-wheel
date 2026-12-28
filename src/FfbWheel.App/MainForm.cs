using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.Input;
using FfbWheel.Windows.Logi;
using FfbWheel.Wheel;
using FfbWheel.Windows.Registration;

namespace FfbWheel.App;

/// <summary>Status, live view, settings and force tests.</summary>
internal sealed class MainForm : Form
{
    private const int ButtonCount = 24;

    private readonly TrayContext _app;
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 33 };
    private readonly Label _status = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 11, FontStyle.Bold) };
    private readonly Label _details = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private readonly ProgressBar _steering = new() { Maximum = 200, Width = 360 };
    private readonly ProgressBar _gas = new() { Maximum = 100, Width = 360 };
    private readonly ProgressBar _brake = new() { Maximum = 100, Width = 360 };
    private readonly Label _steeringValue = new() { AutoSize = true };
    private readonly Label[] _buttons = new Label[ButtonCount];
    private readonly Label _hat = new() { AutoSize = true };
    private readonly Label _raw = new() { AutoSize = true, Font = new Font(FontFamily.GenericMonospace, 9) };
    private readonly TextBox _logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = new Font(FontFamily.GenericMonospace, 8.5f),
    };
    private readonly CheckBox _logPackets = new() { Text = "Datenpakete mitschreiben (nur zur Fehlersuche)", AutoSize = true };

    private volatile WheelInputReport? _lastReport;
    private volatile ControllerState? _lastState;
    private bool _loading;

    public MainForm(TrayContext app)
    {
        _app = app;
        Text = AppInfo.Name;
        Icon = TrayIcons.Create(Color.FromArgb(0, 150, 70));
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(640, 640);
        MinimumSize = new Size(560, 520);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildLiveTab());
        tabs.TabPages.Add(BuildSettingsTab());
        tabs.TabPages.Add(BuildForceTab());
        tabs.TabPages.Add(BuildLogTab());
        Controls.Add(tabs);

        _app.Service.InputChanged += OnInput;
        _app.Service.PacketLogged += OnPacket;
        _app.Log.Added += OnLog;
        _refresh.Tick += (_, _) => RefreshLive();
        _refresh.Start();

        OnConnectionChanged();
    }

    public void OnConnectionChanged()
    {
        if (IsDisposed)
        {
            return;
        }

        var service = _app.Service;
        var connected = service.State == WheelConnectionState.Connected;
        _status.Text = connected ? "● Lenkrad verbunden" : "○ Lenkrad wird gesucht ...";
        _status.ForeColor = connected ? Color.FromArgb(0, 130, 60) : Color.DimGray;

        var outputs = service.ConnectedControllers.Select(c => c.Name).ToList();
        _details.Text =
            (connected
                ? $"{service.DeviceInfo}\r\n"
                : "Lenkrad per USB anstecken und in den PC-Modus schalten.\r\n") +
            $"Für Spiele sichtbar als: {string.Join(", ", outputs.Prepend("Lenkrad (direkt)"))}";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closing the window keeps the tool running in the tray.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refresh.Stop();
        _app.Service.InputChanged -= OnInput;
        _app.Service.PacketLogged -= OnPacket;
        _app.Log.Added -= OnLog;
        base.OnFormClosed(e);
    }

    private void OnInput(WheelInputReport report, ControllerState state)
    {
        _lastReport = report;
        _lastState = state;
    }

    private void OnPacket(string line)
    {
        if (_logPackets.Checked)
        {
            _app.Log.Add(line);
        }
    }

    private void OnLog(string line)
    {
        if (IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(() => _logBox.AppendText(line + Environment.NewLine));
        }
    }

    private void RefreshLive()
    {
        if (!Visible || _lastState is not { } state)
        {
            return;
        }

        _steering.Value = (int)Math.Round((state.Steering + 1) * 100);
        _steeringValue.Text = $"{state.Steering:+0.00;-0.00}";
        _gas.Value = (int)Math.Round(state.Gas * 100);
        _brake.Value = (int)Math.Round(state.Brake * 100);
        for (var i = 0; i < ButtonCount; i++)
        {
            var pressed = state.IsPressed(i);
            _buttons[i].BackColor = pressed ? Color.FromArgb(0, 150, 70) : SystemColors.ControlLight;
            _buttons[i].ForeColor = pressed ? Color.White : SystemColors.ControlText;
        }

        _hat.Text = state.Hat < 0 ? "Mitte" : new[] { "↑", "↗", "→", "↘", "↓", "↙", "←", "↖" }[state.Hat];
        _raw.Text = _lastReport?.ToHex() ?? "";
    }

    private TabPage BuildLiveTab()
    {
        var page = new TabPage("Live");
        var layout = NewLayout();

        layout.Controls.Add(_status);
        layout.SetColumnSpan(_status, 2);
        layout.Controls.Add(_details);
        layout.SetColumnSpan(_details, 2);

        AddRow(layout, "Lenkung", Row(_steering, _steeringValue));
        AddRow(layout, "Gas", _gas);
        AddRow(layout, "Bremse", _brake);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(380, 0) };
        for (var i = 0; i < ButtonCount; i++)
        {
            _buttons[i] = new Label
            {
                Text = (i + 1).ToString(),
                Width = 26,
                Height = 22,
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = SystemColors.ControlLight,
                Margin = new Padding(2),
            };
            buttons.Controls.Add(_buttons[i]);
        }

        AddRow(layout, "Tasten", buttons);
        AddRow(layout, "Kreuz", _hat);
        AddRow(layout, "Rohdaten", _raw);

        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            ForeColor = Color.DimGray,
            Text = "Alles ist voreingestellt. Der Schalter auf der Rückseite des Lenkrads gehört auf 900°.",
        };
        layout.Controls.Add(hint);
        layout.SetColumnSpan(hint, 2);

        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildSettingsTab()
    {
        var page = new TabPage("Einstellungen");
        var layout = NewLayout();
        var config = _app.Config;
        _loading = true;

        var output = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        output.Items.AddRange(
        [
            "Lenkrad direkt (mit Force Feedback)",
            "Zusätzlich Xbox-360-Controller (nur Vibration)",
        ]);
        output.SelectedIndex = (int)config.Output.Mode;
        output.SelectedIndexChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { Mode = (OutputMode)output.SelectedIndex } });
        AddRow(layout, "Ausgabe für Spiele", output);

        var asWheel = new CheckBox
        {
            Text = "Bei Windows als Lenkrad anmelden (für Force Feedback z. B. in NFS Heat)",
            AutoSize = true,
            Checked = config.Output.RegisterAsWheel,
        };
        asWheel.CheckedChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { RegisterAsWheel = asWheel.Checked } });
        var machineWide = new Button { Text = "Auch systemweit eintragen ...", AutoSize = true };
        machineWide.Click += (_, _) =>
        {
            var ok = WheelRegistration.RegisterForMachine(24);
            MessageBox.Show(this,
                ok
                    ? "Eingetragen. Wirksam nach einem Neustart von Windows."
                    : "Nicht eingetragen (Administrator-Abfrage abgelehnt oder fehlgeschlagen).",
                "Als Lenkrad anmelden", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        };
        AddRow(layout, "", asWheel);
        AddRow(layout, "", machineWide);

        AddHeading(layout, "Spiele nur für Logitech-Lenkräder (NFS Payback)");
        var bridge = new CheckBox
        {
            Text = "Lenkrad als Logitech G29 anbieten",
            AutoSize = true,
            Checked = config.Output.LogitechBridge,
        };
        bridge.CheckedChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { LogitechBridge = bridge.Checked } });
        AddRow(layout, "", bridge);
        var automatic = new CheckBox
        {
            Text = "NFS Payback und Heat automatisch einrichten",
            AutoSize = true,
            Checked = config.SetUpGamesAutomatically,
        };
        automatic.CheckedChanged += (_, _) => Update(c => c with { SetUpGamesAutomatically = automatic.Checked });
        AddRow(layout, "", automatic);
        var install = new Button { Text = "Spiel einrichten ...", AutoSize = true };
        install.Click += (_, _) => InstallIntoGame();
        var adapter = new Button { Text = "DirectInput-Adapter einrichten ...", AutoSize = true };
        adapter.Click += (_, _) => InstallAdapter(null);
        var uninstall = new Button { Text = "Aus Spiel entfernen ...", AutoSize = true };
        uninstall.Click += (_, _) => RemoveFromGame();
        AddRow(layout, "", Row(install, adapter, uninstall));

        AddHeading(layout, "Lenkung");
        AddSlider(layout, "Totzone", 0, 20, config.Input.SteeringDeadZone * 100, "{0} %",
            v => Update(c => c with { Input = c.Input with { SteeringDeadZone = v / 100.0 } }));
        AddSlider(layout, "Kurve", 50, 300, config.Input.SteeringCurve * 100, "{0:0} % (100 = linear)",
            v => Update(c => c with { Input = c.Input with { SteeringCurve = v / 100.0 } }));
        AddSlider(layout, "Heat und Payback", 180, 900, config.Input.GameSteeringDegrees, "{0}° von Anschlag zu Anschlag",
            v => Update(c => c with { Input = c.Input with { GameSteeringDegrees = v } }));
        AddSlider(layout, "Xbox-Modus", 180, 900, config.Input.GamepadSteeringDegrees, "{0}° von Anschlag zu Anschlag",
            v => Update(c => c with { Input = c.Input with { GamepadSteeringDegrees = v } }));
        AddSlider(layout, "Empfindlichkeit", 50, 300, config.Input.SteeringSensitivity * 100, "{0} %",
            v => Update(c => c with { Input = c.Input with { SteeringSensitivity = v / 100.0 } }));

        var invert = new CheckBox { Text = "Lenkrichtung umkehren", AutoSize = true, Checked = config.Input.Steering.Invert };
        invert.CheckedChanged += (_, _) => Update(c => c with
        {
            Input = c.Input with { Steering = c.Input.Steering with { Invert = invert.Checked } },
        });
        AddRow(layout, "", invert);

        var calibrate = new Button { Text = "Kalibrieren", AutoSize = true };
        calibrate.Click += (_, _) =>
        {
            if (_app.Service.StartCalibration())
            {
                MessageBox.Show(this,
                    "Jetzt das Lenkrad einmal ganz nach links und ganz nach rechts drehen " +
                    "und beide Pedale einmal ganz durchtreten. Das wird automatisch gespeichert.",
                    "Kalibrieren", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(this, "Das Lenkrad ist nicht verbunden.", "Kalibrieren",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        AddRow(layout, "", calibrate);

        AddHeading(layout, "Pedale");
        var pedalMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        pedalMode.Items.AddRange(["Getrennte Achsen (neuere Spiele)", "Eine gemeinsame Achse (ältere Spiele)"]);
        pedalMode.SelectedIndex = (int)config.Input.PedalMode;
        pedalMode.SelectedIndexChanged += (_, _) =>
            Update(c => c with { Input = c.Input with { PedalMode = (PedalMode)pedalMode.SelectedIndex } });
        AddRow(layout, "Modus", pedalMode);
        AddSlider(layout, "Totzone", 0, 20, config.Input.PedalDeadZone * 100, "{0} %",
            v => Update(c => c with { Input = c.Input with { PedalDeadZone = v / 100.0 } }));
        AddSlider(layout, "Kurve", 50, 300, config.Input.PedalCurve * 100, "{0:0} % (100 = linear)",
            v => Update(c => c with { Input = c.Input with { PedalCurve = v / 100.0 } }));

        AddHeading(layout, "Allgemein");
        var autostart = new CheckBox { Text = "Mit Windows starten", AutoSize = true, Checked = config.StartWithWindows };
        autostart.CheckedChanged += (_, _) => Update(c => c with { StartWithWindows = autostart.Checked });
        AddRow(layout, "", autostart);

        var path = new Label { AutoSize = true, ForeColor = Color.DimGray, Text = $"Einstellungen: {ConfigStore.DefaultPath}" };
        layout.Controls.Add(path);
        layout.SetColumnSpan(path, 2);

        _loading = false;
        page.AutoScroll = true;
        page.Controls.Add(layout);
        return page;
    }

    private CheckBox NewForceSwitch()
    {
        var enabled = new CheckBox
        {
            Text = "Force Feedback einschalten (gilt für alle Spiele)",
            AutoSize = true,
            Checked = _app.Config.ForceFeedback.Enabled,
        };
        enabled.CheckedChanged += (_, _) => _app.SetForceFeedback(enabled.Checked);
        void Follow(bool on) => enabled.Checked = on;
        _app.ForceFeedbackChanged += Follow; // also switched in the tray menu
        enabled.Disposed += (_, _) => _app.ForceFeedbackChanged -= Follow;
        return enabled;
    }

    private TabPage BuildForceTab()
    {
        var page = new TabPage("Force Feedback");
        var layout = NewLayout();
        var ffb = _app.Config.ForceFeedback;
        var tuner = _app.Tuner;
        _loading = true;

        AddRow(layout, "", NewForceSwitch());
        var strength = AddSlider(layout, "Gesamtstärke", 0, 100, ffb.Strength * 100, "{0} %",
            v =>
            {
                if (!_loading)
                {
                    tuner.Choose(_app.Config.ForceFeedback with { Strength = v / 100.0 });
                }
            });

        AddHeading(layout, "Fahrgefühl finden");
        var status = new Label { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(3, 6, 3, 6) };
        var start = new Button { AutoSize = true };
        var better = new Button { Text = "Besser", AutoSize = true };
        var worse = new Button { Text = "Schlechter", AutoSize = true };
        var compare = new Button { Text = "Vergleichen", AutoSize = true };
        start.Click += (_, _) =>
        {
            if (tuner.Running)
            {
                tuner.Stop();
            }
            else
            {
                tuner.Start();
            }
        };
        better.Click += (_, _) => tuner.Answer(better: true);
        worse.Click += (_, _) => tuner.Answer(better: false);
        compare.Click += (_, _) => tuner.Compare();
        AddWide(layout, status);
        AddWide(layout, Row(start, better, worse, compare));
        AddWide(layout, NewHint(
            "Fahr mit jeder Version ein Stück und sag, ob sie besser oder schlechter ist als die bisher beste. " +
            "Das Spiel bleibt dabei offen. " + FeelTuner.KeysHint));

        AddHeading(layout, "Eine Version direkt wählen");
        var versions = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        var presets = FfbTuning.Presets.Append(FfbTuning.Original).ToList();
        versions.Items.AddRange(presets.Select(p => $"{p.Name}: {p.Description}").ToArray<object>());
        versions.DropDownWidth = 560;
        versions.SelectionChangeCommitted += (_, _) =>
            tuner.Choose(_app.Config.ForceFeedback.Apply(presets[versions.SelectedIndex]));
        AddWide(layout, versions);

        var text = new TextBox { Width = 420 };
        var copy = new Button { Text = "Kopieren", AutoSize = true };
        copy.Click += (_, _) => Clipboard.SetText(FfbTuning.ToText(_app.Config.ForceFeedback));
        var take = new Button { Text = "Übernehmen", AutoSize = true };
        take.Click += (_, _) =>
        {
            if (FfbTuning.TryParse(text.Text, _app.Config.ForceFeedback, out var feel))
            {
                tuner.Choose(feel);
            }
            else
            {
                MessageBox.Show(this, "Dieser Text ist keine gültige Einstellung. Er beginnt mit FFB2.", "Einstellung übernehmen",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        AddHeading(layout, "Einstellung als Text");
        AddWide(layout, text);
        AddWide(layout, Row(copy, take));

        AddHeading(layout, "Xbox-Modus");
        AddSlider(layout, "Zentrierung", 0, 100, ffb.CenteringPercent, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { CenteringPercent = v } }));
        AddSlider(layout, "Vibration", 0, 200, ffb.RumbleScale * 100, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { RumbleScale = v / 100.0 } }));

        AddHeading(layout, "Test");
        var tests = new FlowLayoutPanel { AutoSize = true };
        AddTest(tests, "Drücken links", TestEffect.PushLeft);
        AddTest(tests, "Drücken rechts", TestEffect.PushRight);
        AddTest(tests, "Feder", TestEffect.Spring);
        AddTest(tests, "Vibration", TestEffect.Vibration);
        var stop = new Button { Text = "Stopp", AutoSize = true };
        stop.Click += (_, _) => _app.Service.StopTest();
        tests.Controls.Add(stop);
        AddWide(layout, tests);

        var measure = new Button { Text = "Lenkrad vermessen …", AutoSize = true };
        measure.Click += async (_, _) => await MeasureAsync(measure);
        var pack = new Button { Text = "Alle Protokolle speichern …", AutoSize = true };
        pack.Click += (_, _) => SaveLogs();
        AddWide(layout, Row(measure, pack));
        var record = new CheckBox
        {
            Text = "Fahrten aufzeichnen (für die Fehlersuche, etwa 5 MB pro Minute)",
            AutoSize = true,
            Checked = _app.Config.RecordDrives,
        };
        record.CheckedChanged += (_, _) => Update(c => c with { RecordDrives = record.Checked });
        AddWide(layout, record);

        var invert = new CheckBox { Text = "Kräfte links/rechts umkehren", AutoSize = true, Checked = ffb.InvertForces };
        invert.CheckedChanged += (_, _) => Update(c => c with
        {
            ForceFeedback = c.ForceFeedback with { InvertForces = invert.Checked },
        });
        AddWide(layout, invert);
        AddWide(layout, NewHint(
            "\"Drücken links\" muss das Lenkrad nach links ziehen. Nur wenn nicht: \"Kräfte links/rechts umkehren\" anhaken."));

        void Refresh()
        {
            var feel = _app.Config.ForceFeedback;
            _loading = true;
            strength.Value = Math.Clamp((int)Math.Round(feel.Strength * 100), 0, 100);
            versions.SelectedIndex = presets.FindIndex(p => feel.Apply(p) == feel);
            _loading = false;
            text.Text = FfbTuning.ToText(feel);
            status.Text = tuner.Status;
            start.Text = tuner.Running ? "Mit der besten aufhören" : "Suche starten";
            better.Enabled = worse.Enabled = compare.Enabled = tuner.Running;
        }

        Refresh();
        tuner.Changed += Refresh;
        layout.Disposed += (_, _) => tuner.Changed -= Refresh;

        _loading = false;
        page.AutoScroll = true;
        page.Controls.Add(layout);
        return page;
    }

    private async Task MeasureAsync(Button button)
    {
        if (MessageBox.Show(this,
                "Das Lenkrad dreht sich gleich etwa 45 Sekunden lang von selbst, auch ruckartig.\r\n\r\n" +
                "Bitte das Spiel beenden, das Lenkrad gut befestigen und nicht anfassen.",
                "Lenkrad vermessen", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
        {
            return;
        }

        button.Enabled = false;
        button.Text = "Misst …";
        try
        {
            Directory.CreateDirectory(Logs.Folder);
            var file = Path.Combine(Logs.Folder, $"messung-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var result = await Task.Run(() =>
            {
                using var writer = TextWriter.Synchronized(new StreamWriter(file));
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                return _app.Service.Measure(writer.WriteLine, limit.Token);
            });
            _app.Log.Add($"Messung: {result}");
            MessageBox.Show(this, result, "Lenkrad vermessen");
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException)
        {
            _app.Log.Add($"Messung abgebrochen: {ex.Message}");
            MessageBox.Show(this, $"Messung abgebrochen: {ex.Message}", "Lenkrad vermessen");
        }
        finally
        {
            button.Enabled = true;
            button.Text = "Lenkrad vermessen …";
        }
    }

    private void SaveLogs()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Alle Protokolle speichern",
            FileName = $"ffbwheel-protokolle-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            Filter = "Zip-Datei|*.zip",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            Logs.Pack(dialog.FileName, _app.Config, _app.Log.Snapshot());
            _app.Log.Add($"Protokolle gespeichert: {dialog.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Speichern fehlgeschlagen: {ex.Message}", "Protokolle speichern",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static Label NewHint(string text) => new()
    {
        AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.DimGray, Text = text,
    };

    private static void AddWide(TableLayoutPanel layout, Control control)
    {
        layout.Controls.Add(control);
        layout.SetColumnSpan(control, 2);
    }

    private TabPage BuildLogTab()
    {
        var page = new TabPage("Protokoll");
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(_logPackets);
        panel.Controls.Add(_logBox);
        _logBox.Text = string.Join(Environment.NewLine, _app.Log.Snapshot()) + Environment.NewLine;
        page.Controls.Add(panel);
        return page;
    }

    private void InstallIntoGame()
    {
        if (!File.Exists(GameInstaller.BridgeDllPath))
        {
            MessageBox.Show(this, $"Die Ersatz-DLL fehlt: {GameInstaller.BridgeDllPath}", "Spiel einrichten",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        using var dialog = new FolderBrowserDialog { Description = "Installationsordner des Spiels wählen" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        GameInstaller.Plan plan;
        UseWaitCursor = true;
        try
        {
            plan = GameInstaller.PlanFor(dialog.SelectedPath);
        }
        finally
        {
            UseWaitCursor = false;
        }

        if (plan.SdkBuiltIn)
        {
            var answer = MessageBox.Show(this,
                "Das Spiel enthält die Logitech-Schnittstelle vermutlich fest eingebaut. Dann lädt es die Ersatz-DLL " +
                "nicht, aber der DirectInput-Adapter kann helfen.\r\n\r\nStattdessen den DirectInput-Adapter einrichten?",
                "Spiel einrichten", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes)
            {
                InstallAdapter(plan);
                return;
            }

            if (answer != DialogResult.No)
            {
                return;
            }
        }

        var text = plan.GameMentionsLogitech
            ? $"Das Spiel nutzt die Logitech-Schnittstelle ({string.Join(", ", plan.DllNames)}).\r\n\r\n" +
              $"Die Ersatz-DLL wird nach\r\n{plan.Folder}\r\nkopiert. Eine vorhandene Datei wird gesichert.\r\n\r\nFortfahren?"
            : "In diesem Ordner war kein Hinweis auf die Logitech-Schnittstelle zu finden (kopiergeschützte " +
              "Spiele verbergen das manchmal). Trotzdem ausprobieren?\r\n\r\n" + $"Ziel: {plan.Folder}";
        if (plan.Is64Bit == false)
        {
            text += "\r\n\r\nAchtung: Das Spiel ist 32-bit, die Ersatz-DLL gibt es nur in 64-bit. " +
                    "Für dieses Spiel besser den DirectInput-Adapter nehmen.";
        }

        if (MessageBox.Show(this, text, "Spiel einrichten", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var ok = GameInstaller.Install(plan);
        if (ok) _app.RememberGame(plan.Folder, installed: true);
        _app.Log.Add(ok ? $"Logitech-Ersatz-DLL eingerichtet in {plan.Folder}." : $"Einrichten in {plan.Folder} fehlgeschlagen.");
        MessageBox.Show(this,
            ok
                ? "Fertig. Spiel starten; sobald es das Lenkrad nutzt, steht das im Protokoll.\r\n" +
                  "Welche Funktionen das Spiel aufruft, steht in %LOCALAPPDATA%\\FfbWheel\\logi-bridge.log."
                : "Kopieren fehlgeschlagen oder abgelehnt.",
            "Spiel einrichten", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    /// <summary>Puts the dinput8.dll adapter into a game folder (asks for the folder if no plan is given).</summary>
    private void InstallAdapter(GameInstaller.Plan? plan)
    {
        const string title = "DirectInput-Adapter einrichten";
        if (plan is null)
        {
            using var dialog = new FolderBrowserDialog { Description = "Installationsordner des Spiels wählen" };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            UseWaitCursor = true;
            try
            {
                plan = GameInstaller.PlanFor(dialog.SelectedPath);
            }
            finally
            {
                UseWaitCursor = false;
            }
        }

        var source = GameInstaller.ProxyDllPath(plan.Is64Bit ?? true);
        if (!File.Exists(source))
        {
            MessageBox.Show(this, $"Der Adapter fehlt: {source}", title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var notes = new List<string>();
        if (!_app.Config.Output.LogitechBridge)
        {
            notes.Add("„Lenkrad als Logitech G29 anbieten“ ist aus: Dann sieht das Spiel die Achsen und " +
                      "Tasten in der eigenen Belegung des Lenkrads statt wie bei einem G29.");
        }

        var bits = plan.Is64Bit switch { true => "64-bit", false => "32-bit", null => "unbekannt, nehme 64-bit" };
        var text = "Der Adapter (dinput8.dll) gibt das Lenkrad im Spiel als Logitech G29 aus. Er ist für Spiele " +
                   "gedacht, die nur Logitech-Lenkräder annehmen und die Ersatz-DLL nicht laden.\r\n\r\n" +
                   $"Ziel: {plan.Folder}\r\nSpiel: {bits}\r\n" +
                   "Eine vorhandene dinput8.dll (z. B. von einem Mod) wird gesichert und weiter mitbenutzt." +
                   (notes.Count > 0 ? "\r\n\r\nHinweis:\r\n- " + string.Join("\r\n- ", notes) : "") +
                   "\r\n\r\nFortfahren?";
        if (MessageBox.Show(this, text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var ok = GameInstaller.InstallProxy(plan);
        if (ok) _app.RememberGame(plan.Folder, installed: true);
        _app.Log.Add(ok ? $"DirectInput-Adapter eingerichtet in {plan.Folder}." : $"Einrichten in {plan.Folder} fehlgeschlagen.");
        MessageBox.Show(this,
            ok
                ? "Fertig. Spiel starten; sobald es das Lenkrad über den Adapter liest, steht das im Protokoll.\r\n" +
                  "Was der Adapter tut, steht in %LOCALAPPDATA%\\FfbWheel\\dinput8-proxy.log."
                : "Kopieren fehlgeschlagen oder abgelehnt.",
            title, MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private void RemoveFromGame()
    {
        using var dialog = new FolderBrowserDialog { Description = "Ordner, in dem die Ersatz-DLL oder der Adapter liegt" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var folders = Directory.EnumerateFiles(dialog.SelectedPath, "*" + GameInstaller.MarkerSuffix, SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName)
            .Distinct()
            .ToList();
        if (folders.Count == 0)
        {
            MessageBox.Show(this, "Hier ist weder Ersatz-DLL noch Adapter eingerichtet.", "Aus Spiel entfernen");
            return;
        }

        var ok = folders.All(f => GameInstaller.Uninstall(f!));
        if (ok) folders.ForEach(f => _app.RememberGame(f!, installed: false));
        MessageBox.Show(this, ok ? "Entfernt, Originaldateien wiederhergestellt." : "Entfernen fehlgeschlagen.",
            "Aus Spiel entfernen", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private void AddTest(FlowLayoutPanel panel, string text, TestEffect effect)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => _app.Service.PlayTest(effect);
        panel.Controls.Add(button);
    }

    private void Update(Func<AppConfig, AppConfig> change)
    {
        if (_loading)
        {
            return;
        }

        _app.UpdateConfig(change(_app.Config));
        OnConnectionChanged();
    }

    private static TableLayoutPanel NewLayout()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Padding = new Padding(12),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return layout;
    }

    private static Control Row(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private static void AddRow(TableLayoutPanel layout, string label, Control control)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) });
        layout.Controls.Add(control);
    }

    private static void AddHeading(TableLayoutPanel layout, string text)
    {
        var heading = new Label
        {
            Text = text,
            AutoSize = true,
            Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 10, FontStyle.Bold),
            Margin = new Padding(3, 14, 3, 3),
        };
        layout.Controls.Add(heading);
        layout.SetColumnSpan(heading, 2);
    }

    private static TrackBar AddSlider(
        TableLayoutPanel layout, string label, int min, int max, double value, string format, Action<int> changed)
    {
        var slider = new TrackBar
        {
            Minimum = min,
            Maximum = max,
            Value = Math.Clamp((int)Math.Round(value), min, max),
            TickStyle = TickStyle.None,
            Width = 260,
        };
        var text = new Label { AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        text.Text = string.Format(format, slider.Value);
        slider.ValueChanged += (_, _) =>
        {
            text.Text = string.Format(format, slider.Value);
            changed(slider.Value);
        };
        AddRow(layout, label, Row(slider, text));
        return slider;
    }
}
