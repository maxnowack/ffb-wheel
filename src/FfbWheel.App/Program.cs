namespace FfbWheel.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, @"Local\FfbWheelBridge", out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "FFB Wheel läuft bereits (Symbol im Infobereich der Taskleiste).",
                "FFB Wheel",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        var startHidden = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        Application.Run(new TrayContext(startHidden));
    }
}
