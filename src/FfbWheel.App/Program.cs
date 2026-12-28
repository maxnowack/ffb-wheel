namespace FfbWheel.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains(Installation.InstallArgument))
        {
            return Installation.InstallElevated(args);
        }

        if (args.Contains(Installation.UninstallArgument))
        {
            return Installation.UninstallElevated(args);
        }

        ApplicationConfiguration.Initialize();
        if (args.Contains("--uninstall"))
        {
            Uninstaller.Run();
            return 0;
        }

        // The setup program is this same file under another name.
        if (Path.GetFileName(Environment.ProcessPath!).Contains("Setup", StringComparison.OrdinalIgnoreCase))
        {
            Application.Run(new SetupForm());
            return 0;
        }

        using var mutex = new Mutex(initiallyOwned: true, Signals.InstanceMutex, out var isFirstInstance);
        if (!isFirstInstance)
        {
            Signals.Send(Signals.Show);
            return 0;
        }

        var startHidden = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        Application.Run(new TrayContext(startHidden));
        return 0;
    }
}
