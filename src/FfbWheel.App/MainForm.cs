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
    private readonly CheckBox _logPackets = new() { Text = Loc.T("Log data packets (only for troubleshooting)"), AutoSize = true };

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
        _status.Text = connected ? Loc.T("● Wheel connected") : Loc.T("○ Looking for the wheel ...");
        _status.ForeColor = connected ? Color.FromArgb(0, 130, 60) : Color.DimGray;

        var outputs = service.ConnectedControllers.Select(c => c.Name).ToList();
        _details.Text =
            (connected
                ? $"{service.DeviceInfo}\r\n"
                : Loc.T("Plug in the wheel via USB and switch it to PC mode.\r\n")) +
            Loc.F($"Games see it as: {string.Join(", ", outputs.Prepend(Loc.T("Wheel (directly)")))}");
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

        _hat.Text = state.Hat < 0 ? Loc.T("Center") : new[] { "↑", "↗", "→", "↘", "↓", "↙", "←", "↖" }[state.Hat];
        _raw.Text = _lastReport?.ToHex() ?? "";
    }

    private TabPage BuildLiveTab()
    {
        var page = new TabPage(Loc.T("Live"));
        var layout = NewLayout();

        layout.Controls.Add(_status);
        layout.SetColumnSpan(_status, 2);
        layout.Controls.Add(_details);
        layout.SetColumnSpan(_details, 2);

        AddRow(layout, Loc.T("Steering"), Row(_steering, _steeringValue));
        AddRow(layout, Loc.T("Gas"), _gas);
        AddRow(layout, Loc.T("Brake"), _brake);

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

        AddRow(layout, Loc.T("Buttons"), buttons);
        AddRow(layout, Loc.T("D-pad"), _hat);
        AddRow(layout, Loc.T("Raw data"), _raw);

        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            ForeColor = Color.DimGray,
            Text = Loc.T("Everything is preset. Set the switch on the back of the wheel to 900°."),
        };
        layout.Controls.Add(hint);
        layout.SetColumnSpan(hint, 2);

        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildSettingsTab()
    {
        var page = new TabPage(Loc.T("Settings"));
        var layout = NewLayout();
        var config = _app.Config;
        _loading = true;

        var output = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        output.Items.AddRange(
        [
            Loc.T("Wheel directly (with force feedback)"),
            Loc.T("Additional Xbox 360 controller (vibration only)"),
        ]);
        output.SelectedIndex = (int)config.Output.Mode;
        output.SelectedIndexChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { Mode = (OutputMode)output.SelectedIndex } });
        AddRow(layout, Loc.T("Output for games"), output);

        var asWheel = new CheckBox
        {
            Text = Loc.T("Register as a steering wheel with Windows (for force feedback, e.g. in NFS Heat)"),
            AutoSize = true,
            Checked = config.Output.RegisterAsWheel,
        };
        asWheel.CheckedChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { RegisterAsWheel = asWheel.Checked } });
        var machineWide = new Button { Text = Loc.T("Also register system-wide ..."), AutoSize = true };
        machineWide.Click += (_, _) =>
        {
            var ok = WheelRegistration.RegisterForMachine(24);
            MessageBox.Show(this,
                ok
                    ? Loc.T("Registered. Takes effect after restarting Windows.")
                    : Loc.T("Not registered (administrator prompt declined or failed)."),
                Loc.T("Register as a steering wheel"), MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        };
        AddRow(layout, "", asWheel);
        AddRow(layout, "", machineWide);

        AddHeading(layout, Loc.T("Games for Logitech wheels only (NFS Payback)"));
        var bridge = new CheckBox
        {
            Text = Loc.T("Present the wheel as a Logitech G29"),
            AutoSize = true,
            Checked = config.Output.LogitechBridge,
        };
        bridge.CheckedChanged += (_, _) =>
            Update(c => c with { Output = c.Output with { LogitechBridge = bridge.Checked } });
        AddRow(layout, "", bridge);
        var automatic = new CheckBox
        {
            Text = Loc.T("Set up NFS Payback and Heat automatically"),
            AutoSize = true,
            Checked = config.SetUpGamesAutomatically,
        };
        automatic.CheckedChanged += (_, _) => Update(c => c with { SetUpGamesAutomatically = automatic.Checked });
        AddRow(layout, "", automatic);
        var install = new Button { Text = Loc.T("Set up a game ..."), AutoSize = true };
        install.Click += (_, _) => InstallIntoGame();
        var adapter = new Button { Text = Loc.T("Set up the DirectInput adapter ..."), AutoSize = true };
        adapter.Click += (_, _) => InstallAdapter(null);
        var uninstall = new Button { Text = Loc.T("Remove from a game ..."), AutoSize = true };
        uninstall.Click += (_, _) => RemoveFromGame();
        AddRow(layout, "", Row(install, adapter, uninstall));

        AddHeading(layout, Loc.T("Steering"));
        AddSlider(layout, Loc.T("Dead zone"), 0, 20, config.Input.SteeringDeadZone * 100, "{0} %",
            v => Update(c => c with { Input = c.Input with { SteeringDeadZone = v / 100.0 } }));
        AddSlider(layout, Loc.T("Curve"), 50, 300, config.Input.SteeringCurve * 100, Loc.T("{0:0}% (100 = linear)"),
            v => Update(c => c with { Input = c.Input with { SteeringCurve = v / 100.0 } }));
        AddSlider(layout, Loc.T("Heat and Payback"), 180, 900, config.Input.GameSteeringDegrees, Loc.T("{0}° from stop to stop"),
            v => Update(c => c with { Input = c.Input with { GameSteeringDegrees = v } }));
        AddSlider(layout, Loc.T("Xbox mode"), 180, 900, config.Input.GamepadSteeringDegrees, Loc.T("{0}° from stop to stop"),
            v => Update(c => c with { Input = c.Input with { GamepadSteeringDegrees = v } }));
        AddSlider(layout, Loc.T("Sensitivity"), 50, 300, config.Input.SteeringSensitivity * 100, "{0} %",
            v => Update(c => c with { Input = c.Input with { SteeringSensitivity = v / 100.0 } }));

        var invert = new CheckBox { Text = Loc.T("Reverse steering direction"), AutoSize = true, Checked = config.Input.Steering.Invert };
        invert.CheckedChanged += (_, _) => Update(c => c with
        {
            Input = c.Input with { Steering = c.Input.Steering with { Invert = invert.Checked } },
        });
        AddRow(layout, "", invert);

        var calibrate = new Button { Text = Loc.T("Calibrate"), AutoSize = true };
        calibrate.Click += (_, _) =>
        {
            if (_app.Service.StartCalibration())
            {
                MessageBox.Show(this,
                    Loc.T("Now turn the wheel all the way to the left and all the way to the right once, and press both pedals all the way down once. This is saved automatically."),
                    Loc.T("Calibrate"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(this, Loc.T("The wheel is not connected."), Loc.T("Calibrate"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        AddRow(layout, "", calibrate);

        AddHeading(layout, Loc.T("Pedals"));
        var pedalMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        pedalMode.Items.AddRange([Loc.T("Separate axes (newer games)"), Loc.T("One shared axis (older games)")]);
        pedalMode.SelectedIndex = (int)config.Input.PedalMode;
        pedalMode.SelectedIndexChanged += (_, _) =>
            Update(c => c with { Input = c.Input with { PedalMode = (PedalMode)pedalMode.SelectedIndex } });
        AddRow(layout, Loc.T("Mode"), pedalMode);
        AddSlider(layout, Loc.T("Dead zone"), 0, 20, config.Input.PedalDeadZone * 100, "{0} %",
            v => Update(c => c with { Input = c.Input with { PedalDeadZone = v / 100.0 } }));
        AddSlider(layout, Loc.T("Curve"), 50, 300, config.Input.PedalCurve * 100, Loc.T("{0:0}% (100 = linear)"),
            v => Update(c => c with { Input = c.Input with { PedalCurve = v / 100.0 } }));

        AddHeading(layout, Loc.T("General"));
        var autostart = new CheckBox { Text = Loc.T("Start with Windows"), AutoSize = true, Checked = config.StartWithWindows };
        autostart.CheckedChanged += (_, _) => Update(c => c with { StartWithWindows = autostart.Checked });
        AddRow(layout, "", autostart);

        var path = new Label { AutoSize = true, ForeColor = Color.DimGray, Text = Loc.F($"Settings: {ConfigStore.DefaultPath}") };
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
            Text = Loc.T("Turn on force feedback (for all games)"),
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
        var page = new TabPage(Loc.T("Force feedback"));
        var layout = NewLayout();
        var ffb = _app.Config.ForceFeedback;
        var tuner = _app.Tuner;
        _loading = true;

        AddRow(layout, "", NewForceSwitch());
        var strength = AddSlider(layout, Loc.T("Overall strength"), 0, 100, ffb.Strength * 100, "{0} %",
            v =>
            {
                if (!_loading)
                {
                    tuner.Choose(_app.Config.ForceFeedback with { Strength = v / 100.0 });
                }
            });

        AddHeading(layout, Loc.T("Find your steering feel"));
        var status = new Label { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(3, 6, 3, 6) };
        var start = new Button { AutoSize = true };
        var better = new Button { Text = Loc.T("Better"), AutoSize = true };
        var worse = new Button { Text = Loc.T("Worse"), AutoSize = true };
        var compare = new Button { Text = Loc.T("Compare"), AutoSize = true };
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
            Loc.T("Drive a little with each version and say whether it is better or worse than the best so far. The game stays open while you do this. ") + FeelTuner.KeysHint));

        AddHeading(layout, Loc.T("Choose a version directly"));
        var versions = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        var presets = FfbTuning.Presets.Append(FfbTuning.Original).ToList();
        versions.Items.AddRange(presets.Select(p => $"{p.Name}: {p.Description}").ToArray<object>());
        versions.DropDownWidth = 560;
        versions.SelectionChangeCommitted += (_, _) =>
            tuner.Choose(_app.Config.ForceFeedback.Apply(presets[versions.SelectedIndex]));
        AddWide(layout, versions);

        var text = new TextBox { Width = 420 };
        var copy = new Button { Text = Loc.T("Copy"), AutoSize = true };
        copy.Click += (_, _) => Clipboard.SetText(FfbTuning.ToText(_app.Config.ForceFeedback));
        var take = new Button { Text = Loc.T("Apply"), AutoSize = true };
        take.Click += (_, _) =>
        {
            if (FfbTuning.TryParse(text.Text, _app.Config.ForceFeedback, out var feel))
            {
                tuner.Choose(feel);
            }
            else
            {
                MessageBox.Show(this, Loc.T("This text is not a valid setting. It has to start with FFB3."), Loc.T("Apply setting"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        AddHeading(layout, Loc.T("Setting as text"));
        AddWide(layout, text);
        AddWide(layout, Row(copy, take));

        AddHeading(layout, Loc.T("Xbox mode"));
        AddSlider(layout, Loc.T("Centering"), 0, 100, ffb.CenteringPercent, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { CenteringPercent = v } }));
        AddSlider(layout, Loc.T("Vibration"), 0, 200, ffb.RumbleScale * 100, "{0} %",
            v => Update(c => c with { ForceFeedback = c.ForceFeedback with { RumbleScale = v / 100.0 } }));

        AddHeading(layout, Loc.T("Test"));
        var tests = new FlowLayoutPanel { AutoSize = true };
        AddTest(tests, Loc.T("Push left"), TestEffect.PushLeft);
        AddTest(tests, Loc.T("Push right"), TestEffect.PushRight);
        AddTest(tests, Loc.T("Spring"), TestEffect.Spring);
        AddTest(tests, Loc.T("Vibration"), TestEffect.Vibration);
        var stop = new Button { Text = Loc.T("Stop"), AutoSize = true };
        stop.Click += (_, _) => _app.Service.StopTest();
        tests.Controls.Add(stop);
        AddWide(layout, tests);

        var measure = new Button { Text = Loc.T("Measure the wheel …"), AutoSize = true };
        measure.Click += async (_, _) => await MeasureAsync(measure);
        var pack = new Button { Text = Loc.T("Save all logs …"), AutoSize = true };
        pack.Click += (_, _) => SaveLogs();
        AddWide(layout, Row(measure, pack));
        var record = new CheckBox
        {
            Text = Loc.T("Record drives (for troubleshooting, about 5 MB per minute)"),
            AutoSize = true,
            Checked = _app.Config.RecordDrives,
        };
        record.CheckedChanged += (_, _) => Update(c => c with { RecordDrives = record.Checked });
        AddWide(layout, record);

        var invert = new CheckBox { Text = Loc.T("Reverse forces left/right"), AutoSize = true, Checked = ffb.InvertForces };
        invert.CheckedChanged += (_, _) => Update(c => c with
        {
            ForceFeedback = c.ForceFeedback with { InvertForces = invert.Checked },
        });
        AddWide(layout, invert);
        AddWide(layout, NewHint(
            Loc.T("\"Push left\" has to pull the wheel to the left. Only if it does not: check \"Reverse forces left/right\".")));

        void Refresh()
        {
            var feel = _app.Config.ForceFeedback;
            _loading = true;
            strength.Value = Math.Clamp((int)Math.Round(feel.Strength * 100), 0, 100);
            versions.SelectedIndex = presets.FindIndex(p => feel.Apply(p) == feel);
            _loading = false;
            text.Text = FfbTuning.ToText(feel);
            status.Text = tuner.Status;
            start.Text = tuner.Running ? Loc.T("Stop with the best one") : Loc.T("Start the search");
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
                Loc.T("The wheel is about to turn by itself for about 45 seconds, sometimes abruptly.\r\n\r\nPlease close the game, mount the wheel firmly and do not touch it."),
                Loc.T("Measure the wheel"), MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
        {
            return;
        }

        button.Enabled = false;
        button.Text = Loc.T("Measuring …");
        try
        {
            Directory.CreateDirectory(Logs.Folder);
            var file = Path.Combine(Logs.Folder, $"measurement-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var result = await Task.Run(() =>
            {
                using var writer = TextWriter.Synchronized(new StreamWriter(file));
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                return _app.Service.Measure(writer.WriteLine, limit.Token);
            });
            _app.Log.Add(Loc.F($"Measurement: {result}"));
            MessageBox.Show(this, result, Loc.T("Measure the wheel"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException)
        {
            _app.Log.Add(Loc.F($"Measurement canceled: {ex.Message}"));
            MessageBox.Show(this, Loc.F($"Measurement canceled: {ex.Message}"), Loc.T("Measure the wheel"));
        }
        finally
        {
            button.Enabled = true;
            button.Text = Loc.T("Measure the wheel …");
        }
    }

    private void SaveLogs()
    {
        using var dialog = new SaveFileDialog
        {
            Title = Loc.T("Save all logs"),
            FileName = $"ffbwheel-logs-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            Filter = Loc.T("Zip file|*.zip"),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            Logs.Pack(dialog.FileName, _app.Config, _app.Log.Snapshot());
            _app.Log.Add(Loc.F($"Logs saved: {dialog.FileName}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, Loc.F($"Saving failed: {ex.Message}"), Loc.T("Save logs"),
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
        var page = new TabPage(Loc.T("Log"));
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
            MessageBox.Show(this, Loc.F($"The replacement DLL is missing: {GameInstaller.BridgeDllPath}"), Loc.T("Set up a game"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        using var dialog = new FolderBrowserDialog { Description = Loc.T("Choose the installation folder of the game") };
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
                Loc.T("The game probably has the Logitech interface built in. In that case it does not load the replacement DLL, but the DirectInput adapter can help.\r\n\r\nSet up the DirectInput adapter instead?"),
                Loc.T("Set up a game"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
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
            ? Loc.F($"The game uses the Logitech interface ({string.Join(", ", plan.DllNames)}).\r\n\r\nThe replacement DLL will be copied to\r\n{plan.Folder}\r\nAn existing file is backed up.\r\n\r\nContinue?")
            : Loc.F($"There was no sign of the Logitech interface in this folder (copy-protected games sometimes hide it). Try it anyway?\r\n\r\nTarget: {plan.Folder}");
        if (plan.Is64Bit == false)
        {
            text += Loc.T("\r\n\r\nWarning: The game is 32-bit, but the replacement DLL only exists in 64-bit. The DirectInput adapter is the better choice for this game.");
        }

        if (MessageBox.Show(this, text, Loc.T("Set up a game"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var ok = GameInstaller.Install(plan);
        if (ok) _app.RememberGame(plan.Folder, installed: true);
        _app.Log.Add(ok ? Loc.F($"Logitech replacement DLL set up in {plan.Folder}.") : Loc.F($"Setting up in {plan.Folder} failed."));
        MessageBox.Show(this,
            ok
                ? Loc.T("Done. Start the game; as soon as it uses the wheel, the log says so.\r\nThe functions the game calls are listed in %LOCALAPPDATA%\\FfbWheel\\logi-bridge.log.")
                : Loc.T("Copying failed or was declined."),
            Loc.T("Set up a game"), MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    /// <summary>Puts the dinput8.dll adapter into a game folder (asks for the folder if no plan is given).</summary>
    private void InstallAdapter(GameInstaller.Plan? plan)
    {
        var title = Loc.T("Set up the DirectInput adapter");
        if (plan is null)
        {
            using var dialog = new FolderBrowserDialog { Description = Loc.T("Choose the installation folder of the game") };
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
            MessageBox.Show(this, Loc.F($"The adapter is missing: {source}"), title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var notes = new List<string>();
        if (!_app.Config.Output.LogitechBridge)
        {
            notes.Add(Loc.T("“Present the wheel as a Logitech G29” is off: the game then sees the wheel's own axes and buttons instead of those of a G29."));
        }

        var bits = plan.Is64Bit switch { true => Loc.T("64-bit"), false => Loc.T("32-bit"), null => Loc.T("unknown, using 64-bit") };
        var text = Loc.F($"The adapter (dinput8.dll) presents the wheel to the game as a Logitech G29. It is meant for games that only accept Logitech wheels and do not load the replacement DLL.\r\n\r\nTarget: {plan.Folder}\r\nGame: {bits}\r\nAn existing dinput8.dll (e.g. from a mod) is backed up and still used.") +
                   (notes.Count > 0 ? Loc.T("\r\n\r\nNotes:\r\n- ") + string.Join("\r\n- ", notes) : "") +
                   Loc.T("\r\n\r\nContinue?");
        if (MessageBox.Show(this, text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var ok = GameInstaller.InstallProxy(plan);
        if (ok) _app.RememberGame(plan.Folder, installed: true);
        _app.Log.Add(ok ? Loc.F($"DirectInput adapter set up in {plan.Folder}.") : Loc.F($"Setting up in {plan.Folder} failed."));
        MessageBox.Show(this,
            ok
                ? Loc.T("Done. Start the game; as soon as it reads the wheel through the adapter, the log says so.\r\nWhat the adapter does is listed in %LOCALAPPDATA%\\FfbWheel\\dinput8-proxy.log.")
                : Loc.T("Copying failed or was declined."),
            title, MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private void RemoveFromGame()
    {
        using var dialog = new FolderBrowserDialog { Description = Loc.T("Folder that contains the replacement DLL or the adapter") };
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
            MessageBox.Show(this, Loc.T("Neither the replacement DLL nor the adapter is set up here."), Loc.T("Remove from a game"));
            return;
        }

        var ok = folders.All(f => GameInstaller.Uninstall(f!));
        if (ok) folders.ForEach(f => _app.RememberGame(f!, installed: false));
        MessageBox.Show(this, ok ? Loc.T("Removed, original files restored.") : Loc.T("Removing failed."),
            Loc.T("Remove from a game"), MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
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
