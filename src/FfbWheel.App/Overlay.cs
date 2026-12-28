namespace FfbWheel.App;

/// <summary>
/// Shows a short message over the game without taking the focus. Not visible over games in exclusive
/// full screen, that is why the hotkeys also beep.
/// </summary>
internal sealed class Overlay : Form
{
    private const int NoActivate = 0x08000000;
    private const int ToolWindow = 0x00000080;
    private const int TopMostStyle = 0x00000008;
    private const int ClickThrough = 0x00000020 | 0x00080000;

    private readonly Label _text = new()
    {
        AutoSize = true,
        ForeColor = Color.White,
        Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 16),
        Padding = new Padding(18, 12, 18, 12),
    };

    private readonly System.Windows.Forms.Timer _hide = new() { Interval = 3500 };

    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(25, 25, 25);
        Opacity = 0.85;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Controls.Add(_text);
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            Hide();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= NoActivate | ToolWindow | TopMostStyle | ClickThrough;
            return p;
        }
    }

    public void ShowText(string text)
    {
        _text.Text = text;
        var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);
        Show();
        Location = new Point(screen.Left + (screen.Width - Width) / 2, screen.Top + 60);
        _hide.Stop();
        _hide.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hide.Dispose();
        }

        base.Dispose(disposing);
    }
}
