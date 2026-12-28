namespace FfbWheel.App;

/// <summary>The setup window: one button, then a list of what was done.</summary>
internal sealed class SetupForm : Form
{
    private readonly Label _text = new() { AutoSize = true, MaximumSize = new Size(500, 0), Margin = new Padding(3, 3, 3, 12) };
    private readonly TextBox _log = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 500, Height = 170, TabStop = false,
    };

    private readonly ProgressBar _progress = new() { Style = ProgressBarStyle.Marquee, Width = 500, Visible = false };
    private readonly Button _action = new() { AutoSize = true, Padding = new Padding(14, 4, 14, 4), Margin = new Padding(3, 12, 3, 3) };
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 300 };
    private readonly DateTime _opened = DateTime.UtcNow;
    private bool _busy;
    private bool _done;

    public SetupForm()
    {
        Text = $"{AppInfo.Name} – Setup";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _text.Text = "Richtet dein Force-Feedback-Lenkrad komplett ein: Programm, Treiber, Anmeldung bei Windows und " +
                     "Need for Speed Payback und Heat, falls sie installiert sind.\r\n\r\n" +
                     "Bitte das Lenkrad anstecken und den Schalter auf der Rückseite auf 900° stellen. Spiele vorher " +
                     "beenden. Windows fragt gleich einmal nach Administratorrechten.";
        _action.Text = Installation.IsInstalled() ? "Aktualisieren" : "Installieren";
        _action.Click += async (_, _) => await OnActionAsync();
        AcceptButton = _action;

        var layout = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(16),
        };
        layout.Controls.AddRange([_text, _log, _progress, _action]);
        Controls.Add(layout);
        ActiveControl = _action;

        _poll.Tick += (_, _) => ShowLog();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        e.Cancel = _busy && e.CloseReason == CloseReason.UserClosing;
        base.OnFormClosing(e);
    }

    private async Task OnActionAsync()
    {
        if (_done)
        {
            Close();
            return;
        }

        SetBusy(true);
        var first = !Installation.IsInstalled();
        var keepGames = new Config.ConfigStore().Load() is { SetUpGamesAutomatically: false } or { SkippedGameFolders.Length: > 0 };
        string? error = null;
        try
        {
            var code = await Task.Run(() =>
            {
                Signals.QuitRunningTool();

                // Before the elevated part, which restarts the wheel so that this takes effect.
                FfbWheel.Windows.Registration.WheelRegistration.RegisterForCurrentUser(24);
                List<string> arguments =
                [
                    Installation.InstallArgument, Installation.OfflineDriverArgument,
                    Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Environment.ProcessPath!)!),
                ];
                if (keepGames)
                {
                    arguments.Add(Installation.KeepGamesArgument);
                }

                return Installation.RunElevated([.. arguments]);
            });
            switch (code)
            {
                case 0:
                    Installation.FinishForUser(first);
                    break;
                case null:
                    error = "Ohne Administratorrechte geht es nicht. Bitte noch einmal versuchen und „Ja“ wählen.";
                    break;
                default:
                    error = "Die Installation hat nicht geklappt. Der Grund steht unten.";
                    break;
            }
        }
        catch (Exception ex)
        {
            error = $"Die Installation hat nicht geklappt: {ex.Message}";
        }

        SetBusy(false);
        ShowLog();
        CopyLog();
        if (error is not null)
        {
            _text.Text = error;
            _action.Text = "Noch einmal versuchen";
            return;
        }

        _done = true;
        _text.Text = "Alles eingerichtet. Das Tool läuft im Infobereich der Taskleiste und startet mit Windows.\r\n\r\n" +
                     "Einfach das Spiel starten und losfahren.";
        _action.Text = "Schließen";
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _progress.Visible = busy;
        _action.Enabled = !busy;
        _poll.Enabled = busy;
    }

    /// <summary>Shows what the elevated process has written so far.</summary>
    /// <summary>Puts the log next to the ones the games write, so that all of them are in one folder.</summary>
    private static void CopyLog()
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FfbWheel");
            Directory.CreateDirectory(folder);
            File.Copy(Installation.LogPath, Path.Combine(folder, "setup.log"), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a convenience: the original is in the program folder.
        }
    }

    private void ShowLog()
    {
        try
        {
            if (File.GetLastWriteTimeUtc(Installation.LogPath) < _opened)
            {
                return; // left over from an earlier installation
            }

            using var stream = new FileStream(
                Installation.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd().ReplaceLineEndings();
            if (text != _log.Text)
            {
                _log.Text = text;
                _log.SelectionStart = text.Length;
                _log.ScrollToCaret();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not written yet.
        }
    }
}
