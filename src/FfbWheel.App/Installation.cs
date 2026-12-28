using System.Diagnostics;
using System.Reflection;
using FfbWheel.Config;
using FfbWheel.Setup;
using FfbWheel.Wheel;
using FfbWheel.Windows.Logi;
using FfbWheel.Windows.Registration;
using FfbWheel.Windows.Setup;
using Microsoft.Win32;

namespace FfbWheel.App;

/// <summary>
/// Installs and removes the tool. The parts that need admin rights run in a second, elevated
/// process of the same program; what belongs to the user (settings, autostart) stays in the
/// normal process, because the administrator may be a different account.
/// </summary>
internal static class Installation
{
    public const string InstallArgument = "--install-elevated";
    public const string UninstallArgument = "--uninstall-elevated";
    public const string KeepGamesArgument = "--keep-games";
    public const string OfflineDriverArgument = "--driver-folder";
    private const string ParentArgument = "--parent";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\FfbWheel";
    private const string PayloadPrefix = "payload/";

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FfbWheel");

    public static string ProgramPath => Path.Combine(Folder, "FfbWheel.exe");

    public static string LogPath => Path.Combine(Folder, "setup.log");

    private static string ShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppInfo.Name + ".lnk");

    /// <summary>
    /// Runs this program again with admin rights and waits for it.
    /// Returns its exit code, or null if the user declined.
    /// </summary>
    public static int? RunElevated(params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        foreach (var argument in arguments.Concat([ParentArgument, Environment.ProcessId.ToString()]))
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The user's part after installing. A first installation also turns on the autostart.</summary>
    public static void FinishForUser(bool firstInstallation)
    {
        var store = new ConfigStore();
        var config = store.Load();
        if (firstInstallation)
        {
            config = config with { StartWithWindows = true, RecordDrives = false };
            store.Save(config);
        }

        Autostart.Apply(config.StartWithWindows, ProgramPath);
        Process.Start(new ProcessStartInfo(ProgramPath, "--minimized") { UseShellExecute = true })?.Dispose();
    }

    public static int InstallElevated(string[] args)
    {
        Directory.CreateDirectory(Folder);
        using var log = OpenLog();
        try
        {
            log.WriteLine($"{AppInfo.Name} {Application.ProductVersion.Split('+')[0]}, {DateTime.Now:yyyy-MM-dd HH:mm}");
            log.WriteLine(Loc.T("Installing the program ..."));
            StopRunningTool(ParentId(args));
            CopyProgram();
            GameInstaller.ContentFolder = Folder; // this program runs from the download folder
            CreateShortcut();
            WriteUninstallEntry();
        }
        catch (Exception ex)
        {
            log.WriteLine(Loc.F($"Error: {ex.Message}"));
            return 1;
        }

        // From here on, a failure leaves a working tool behind. Report it and go on.
        var restart = false;
        Step(log, Loc.T("Registering the wheel with Windows ..."), () =>
        {
            var known = WheelRegistration.IsRegisteredForMachine();
            WheelRegistration.WriteForMachine(24);
            if (HidWheelTransport.ListDevices().All(d => (d.VendorId, d.ProductId) != (HidWheelTransport.DefaultVendorId, HidWheelTransport.DefaultProductId)))
            {
                log.WriteLine(Loc.T("Note: No FR-TEC FR-Force found. Is it plugged in? Other wheels are not supported yet."));
            }

            // A game that is running would lose the wheel, so only restart it if that is necessary.
            if (known)
            {
                log.WriteLine(Loc.T("Already registered."));
            }
            else if (WheelRestart.TryRestart())
            {
                log.WriteLine(Loc.T("The connected wheel is ready."));
            }
        });
        Step(log, Loc.T("Registering the wheel interface for games ..."), () =>
        {
            var previous = LogitechSdkRegistration.Register(GameInstaller.BridgeDllPath);
            log.WriteLine($"  {GameInstaller.BridgeDllPath}" + (previous is null ? "" : Loc.F($" (previously: {previous})")));
        });
        Step(log, Loc.T("Driver for the virtual Xbox controller ..."), () =>
        {
            if (ViGEmBusInstaller.IsInstalled())
            {
                log.WriteLine(Loc.T("Already installed."));
                return;
            }

            var index = Array.IndexOf(args, OfflineDriverArgument);
            var offline = index >= 0 && index + 1 < args.Length
                ? Path.Combine(args[index + 1], ViGEmBusInstaller.FileName)
                : null;
            restart = ViGEmBusInstaller.Install(Folder, offline);
            log.WriteLine(Loc.T("Installed."));
        });
        // The user took a game out or switched this off: only update what is still set up.
        var onlyExisting = args.Contains(KeepGamesArgument);
        Step(log, Loc.T("Looking for games and setting them up ..."), () =>
        {
            var results = AutoGameSetup.Run(allowElevation: true, refresh: true, skippedFolders: [], log.WriteLine, onlyExisting);
            foreach (var result in results)
            {
                log.WriteLine(Describe(result));
                if (result.Outcome == GameSetupOutcome.Done)
                {
                    log.WriteLine(Loc.F($"  in {result.Folder}: ") + string.Join(", ",
                        Directory.GetFiles(result.Folder, "*" + GameInstaller.MarkerSuffix).Select(Path.GetFileNameWithoutExtension)));
                    log.WriteLine(Loc.F($"  Analysis: {result.ScanSummary}"));
                }
            }

            if (onlyExisting)
            {
                log.WriteLine(Loc.T("Only updated games that were already set up (as set in the tool)."));
            }
            else if (results.Count == 0)
            {
                log.WriteLine(Loc.T("Need for Speed Payback or Heat was not found. If you install them later, the tool sets them up by itself. If they are already installed, choose “Set up a game” in the tool."));
            }
        });

        log.WriteLine(restart ? Loc.T("Done. Please restart Windows once.") : Loc.T("Done."));
        return 0;
    }

    public static int UninstallElevated(string[] args)
    {
        using (var log = OpenLog())
        {
            var failed = false;
            void Try(string text, Action action) => failed |= !Step(log, text, action);

            Try(Loc.T("Closing the tool ..."), () => StopRunningTool(ParentId(args)));
            Try(Loc.T("Restoring the games ..."), () =>
            {
                foreach (var game in GameFinder.Find())
                {
                    foreach (var folder in FoldersWithMarkers(game.Folder))
                    {
                        if (!GameInstaller.Uninstall(folder))
                        {
                            throw new IOException(Loc.F($"{folder} could not be restored. Is the game still running?"));
                        }
                    }
                }
            });
            if (failed)
            {
                return 1; // Keep the tool so that removing it can be tried again.
            }

            Try(Loc.T("Removing the wheel registration ..."), WheelRegistration.RemoveForMachine);
            Try(Loc.T("Removing the wheel interface for games ..."), () =>
            {
                GameInstaller.ContentFolder = Folder;
                LogitechSdkRegistration.Unregister(GameInstaller.BridgeDllPath);
            });
            Try(Loc.T("Removing the program ..."), () =>
            {
                File.Delete(ShortcutPath);
                Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
            });
        }

        DeleteFolderAfterExit();
        return 0;
    }

    public static bool IsInstalled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        return key is not null;
    }

    public static string Describe(GameSetupResult result) => result.Outcome switch
    {
        GameSetupOutcome.Done => Loc.F($"{result.Game.Name}: set up."),
        GameSetupOutcome.AlreadyDone => Loc.F($"{result.Game.Name}: is already set up."),
        GameSetupOutcome.NeedsAdmin => Loc.F($"{result.Game.Name}: needs administrator rights."),
        GameSetupOutcome.SkippedAntiCheat => Loc.F($"{result.Game.Name}: has anti-cheat protection and stays unchanged."),
        _ => Loc.F($"{result.Game.Name}: could not be set up. Is the game running? ({result.Folder}: {result.Error})"),
    };

    private static IEnumerable<string> FoldersWithMarkers(string gameFolder) =>
        Directory.EnumerateFiles(gameFolder, "*" + GameInstaller.MarkerSuffix, new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 3,
                IgnoreInaccessible = true,
            })
            .Select(f => Path.GetDirectoryName(f)!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static StreamWriter OpenLog() =>
        new(new FileStream(LogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            AutoFlush = true,
        };

    private static bool Step(TextWriter log, string text, Action action)
    {
        log.WriteLine(text);
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            log.WriteLine(Loc.F($"That did not work: {ex.Message}"));
            return false;
        }
    }

    /// <summary>Ends the installed tool; normally it has already quit after <see cref="Signals.Quit"/>.</summary>
    /// <param name="parentId">Waits for this process; when uninstalling it runs from the program folder, too.</param>
    private static void StopRunningTool(int parentId)
    {
        foreach (var process in Process.GetProcessesByName("FfbWheel"))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId
                    || !string.Equals(PathOf(process), ProgramPath, StringComparison.OrdinalIgnoreCase)
                    || process.Id == parentId)
                {
                    continue;
                }

                process.Kill();
                process.WaitForExit(5000);
            }
        }
    }

    public static string UninstallTitle { get; } = Loc.F($"Remove {AppInfo.Name}");

    private static int ParentId(string[] args)
    {
        var index = Array.IndexOf(args, ParentArgument);
        return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var id) ? id : -1;
    }

    private static string? PathOf(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static void CopyProgram()
    {
        if (!string.Equals(Environment.ProcessPath, ProgramPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(Environment.ProcessPath!, ProgramPath, overwrite: true);
        }

        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(PayloadPrefix, StringComparison.Ordinal)))
        {
            var target = Path.Combine(Folder, name[PayloadPrefix.Length..].Replace('/', '\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = assembly.GetManifestResourceStream(name)!;
            using var content = new MemoryStream();
            source.CopyTo(content);
            GameFiles.Replace(target, content.ToArray());
        }
    }

    private static void CreateShortcut()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        var shortcut = shell.CreateShortcut(ShortcutPath);
        shortcut.TargetPath = ProgramPath;
        shortcut.WorkingDirectory = Folder;
        shortcut.Save();
    }

    private static void WriteUninstallEntry()
    {
        using var key = Registry.LocalMachine.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", AppInfo.Name);
        key.SetValue("DisplayVersion", Application.ProductVersion.Split('+')[0]);
        key.SetValue("Publisher", "Max Nowack");
        key.SetValue("InstallLocation", Folder);
        key.SetValue("DisplayIcon", ProgramPath);
        key.SetValue("UninstallString", $"\"{ProgramPath}\" --uninstall");
        key.SetValue("NoModify", 1);
        key.SetValue("NoRepair", 1);
    }

    /// <summary>A running program cannot delete itself, so a command prompt retries for ten minutes.</summary>
    private static void DeleteFolderAfterExit() =>
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c for /l %i in (1,1,600) do @(rmdir /s /q \"{Folder}\" 2>nul & " +
            $"if not exist \"{Folder}\" (exit) else (ping -n 2 127.0.0.1 >nul))")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
        })?.Dispose();
}
