using FfbWheel.Config;
using FfbWheel.IForce;
using FfbWheel.Input;
using FfbWheel.Windows.Logi;
using FfbWheel.Windows.VJoy;

namespace FfbWheel.App;

/// <summary>Status, live view, settings and force tests.</summary>
internal sealed class MainForm : Form
{
    private const int ButtonCount = 12;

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
    private readonly CheckBox _logPackets = new() { Text = "USB-Pakete mitschreiben (nur zur Fehlersuche)", AutoSize = true };

    private volatile IForceInputReport? _lastReport;
    private volatile ControllerState? _lastState;
    private bool _loading;

    public MainForm(TrayContext app)
    {
        _app = app;
        Text = "FFB Wheel – Thrustmaster Force Feedback Racing Wheel";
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
                : "Lenkrad anstecken. Unter Windows muss es einmalig mit Zadig auf WinUSB umgestellt sein.\r\n") +
            $"Für Spiele sichtbar als: {(outputs.Count > 0 ? string.Join(", ", outputs) : "– (siehe Protokoll)")}";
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

    private void OnInput(IForceInputReport report, ControllerState state)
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
            Text = "Erste Benutzung: \"Kalibrieren\" unter Einstellungen drücken, dann das Lenkrad einmal " +
                   "ganz nach links und rechts drehen und beide Pedale ganz durchtreten.",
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
            "vJoy-Lenkrad (mit Force Feedback)",
            "Xbox-360-Controller (Vibration statt Force Feedback)",
            "Beides",
        ]);
        output.SelectedIndex = (int)config.Output.Mode;
        output.SelectedIndexChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { Mode = (OutputMode)output.SelectedIndex } });
        AddRow(layout, "Ausgabe für Spiele", output);

        var vjoyId = new NumericUpDown { Minimum = 1, Maximum = 16, Value = config.Output.VJoyDeviceId, Width = 60 };
        vjoyId.ValueChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { VJoyDeviceId = (uint)vjoyId.Value } });
        AddRow(layout, "vJoy-Gerät", vjoyId);

        var asWheel = new CheckBox
        {
            Text = "vJoy als Lenkrad anmelden (für Force Feedback z. B. in NFS Heat)",
            AutoSize = true,
            Checked = config.Output.RegisterVJoyAsWheel,
        };
        asWheel.CheckedChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { RegisterVJoyAsWheel = asWheel.Checked } });
        var machineWide = new Button { Text = "Auch systemweit eintragen ...", AutoSize = true };
        machineWide.Click += (_, _) =>
        {
            var ok = VJoyWheelRegistration.RegisterForMachine(12);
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

    private TabPage BuildForceTab()
    {
        var page = new TabPage("Force Feedback");
        var layout = NewLayout();
        var ffb = _app.Config.ForceFeedback;
        _loading = true;

        AddSlider(layout, "Gesamtstärke", 0, 100, ffb.Strength * 100, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { Strength = v / 100.0 } }));
        AddSlider(layout, "Zentrierung ohne Spiel", 0, 100, ffb.IdleCenteringPercent, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { IdleCenteringPercent = v } }));
        AddSlider(layout, "Zentrierung im Spiel", 0, 100, ffb.GameCenteringPercent, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { GameCenteringPercent = v } }));
        AddSlider(layout, "Federkräfte", 0, 200, ffb.SpringScale * 100, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { SpringScale = v / 100.0 } }));
        AddSlider(layout, "Dämpfung/Reibung", 0, 200, ffb.DamperScale * 100, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { DamperScale = v / 100.0 } }));
        AddSlider(layout, "Vibration (Xbox)", 0, 200, ffb.RumbleScale * 100, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { RumbleScale = v / 100.0 } }));

        var invert = new CheckBox { Text = "Kräfte links/rechts umkehren", AutoSize = true, Checked = ffb.InvertForces };
        invert.CheckedChanged += (_, _) => Update(c => c with
        {
            ForceFeedback = c.ForceFeedback with { InvertForces = invert.Checked },
        });
        AddRow(layout, "", invert);

        AddHeading(layout, "Test");
        var tests = new FlowLayoutPanel { AutoSize = true };
        AddTest(tests, "Drücken links", TestEffect.PushLeft);
        AddTest(tests, "Drücken rechts", TestEffect.PushRight);
        AddTest(tests, "Feder", TestEffect.Spring);
        AddTest(tests, "Vibration", TestEffect.Vibration);
        var stop = new Button { Text = "Stopp", AutoSize = true };
        stop.Click += (_, _) => _app.Service.StopTest();
        tests.Controls.Add(stop);
        layout.Controls.Add(tests);
        layout.SetColumnSpan(tests, 2);

        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            ForeColor = Color.DimGray,
            Text = "\"Drücken links\" muss das Lenkrad nach links ziehen. Wenn nicht: \"Kräfte links/rechts umkehren\" " +
                   "anhaken. Die Feder sollte das Lenkrad in die Mitte ziehen.",
        };
        layout.Controls.Add(hint);
        layout.SetColumnSpan(hint, 2);

        _loading = false;
        page.Controls.Add(layout);
        return page;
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
        if (_app.Config.Output.Mode != OutputMode.VJoy)
        {
            notes.Add("Der Adapter braucht die Ausgabe „vJoy“ (Einstellungen oben): Er gibt das vJoy-Gerät " +
                      "als Logitech-Lenkrad aus.");
        }

        if (!_app.Config.Output.LogitechBridge)
        {
            notes.Add("„Lenkrad als Logitech G29 anbieten“ ist aus: Dann sieht das Spiel die Achsen in " +
                      "vJoy-Belegung statt wie bei einem G29.");
        }

        var bits = plan.Is64Bit switch { true => "64-bit", false => "32-bit", null => "unbekannt, nehme 64-bit" };
        var text = "Der Adapter (dinput8.dll) gibt das vJoy-Gerät im Spiel als Logitech G29 aus. Er ist für Spiele " +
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

        _app.UpdateConfig(change(_app.Service.Config with
        {
            Output = _app.Config.Output,
            ForceFeedback = _app.Config.ForceFeedback,
            StartWithWindows = _app.Config.StartWithWindows,
        }));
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

    private static void AddSlider(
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
    }
}
