using System.Diagnostics;
using FfbWheel.Logi;

namespace FfbWheel.Windows.Logi;

/// <summary>
/// Puts the replacement Logitech SDK DLL into a game folder and takes it out again.
/// A DLL of the same name that the game shipped is kept as "*.ffbwheel-original" and restored
/// on removal. Game folders under Program Files need admin rights; then a UAC prompt appears.
/// </summary>
public static class GameInstaller
{
    public const string DefaultDllName = "LogitechSteeringWheelEnginesWrapper.dll";
    public const string BackupSuffix = ".ffbwheel-original";
    public const string MarkerSuffix = ".ffbwheel";

    /// <summary>The bridge DLL shipped next to FfbWheel.exe.</summary>
    public static string BridgeDllPath => Path.Combine(AppContext.BaseDirectory, "logi-bridge", DefaultDllName);

    public sealed record Plan(string Folder, IReadOnlyList<string> DllNames, bool GameMentionsLogitech, GameScanResult Scan);

    /// <summary>Finds where and under which names the DLL has to go.</summary>
    public static Plan PlanFor(string gameFolder)
    {
        var scan = GameScanner.Scan(gameFolder);
        var names = scan.LogitechDlls
            .Where(n => n.Contains("Steering", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("Wheel", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var mentions = names.Count > 0;
        if (!mentions)
        {
            names.Add(DefaultDllName);
        }

        // Next to the program that references the SDK, otherwise next to the largest program.
        var exe = scan.Files.FirstOrDefault(f => f.Markers.Concat(f.Imports)
                      .Any(m => names.Contains(m, StringComparer.OrdinalIgnoreCase)))?.Path
                  ?? Directory.EnumerateFiles(gameFolder, "*.exe", SearchOption.AllDirectories)
                      .OrderByDescending(f => new FileInfo(f).Length)
                      .FirstOrDefault();
        var folder = exe is null ? gameFolder : Path.GetDirectoryName(exe)!;
        return new Plan(folder, names, mentions, scan);
    }

    public static bool IsInstalled(string folder, string dllName = DefaultDllName) =>
        File.Exists(Path.Combine(folder, dllName + MarkerSuffix));

    /// <summary>Copies the bridge DLL under every name of the plan. Returns false if declined or failed.</summary>
    public static bool Install(Plan plan)
    {
        var commands = new List<string>();
        foreach (var name in plan.DllNames)
        {
            var target = Path.Combine(plan.Folder, name);
            if (File.Exists(target) && !IsInstalled(plan.Folder, name) && !File.Exists(target + BackupSuffix))
            {
                commands.Add($"move /y \"{target}\" \"{target}{BackupSuffix}\"");
            }

            commands.Add($"copy /y \"{BridgeDllPath}\" \"{target}\"");
            commands.Add($"echo FfbWheel> \"{target}{MarkerSuffix}\"");
        }

        return Run(plan.Folder, commands);
    }

    /// <summary>Removes the bridge DLL and restores what the game shipped.</summary>
    public static bool Uninstall(string folder)
    {
        var commands = new List<string>();
        foreach (var marker in Directory.EnumerateFiles(folder, "*" + MarkerSuffix))
        {
            var target = marker[..^MarkerSuffix.Length];
            commands.Add($"del /f /q \"{target}\"");
            if (File.Exists(target + BackupSuffix))
            {
                commands.Add($"move /y \"{target}{BackupSuffix}\" \"{target}\"");
            }

            commands.Add($"del /f /q \"{marker}\"");
        }

        return commands.Count == 0 || Run(folder, commands);
    }

    private static bool Run(string folder, List<string> commands)
    {
        var script = string.Join(" && ", commands);
        var elevated = !CanWrite(folder);
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {script}")
            {
                UseShellExecute = elevated,
                Verb = elevated ? "runas" : "",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            process?.WaitForExit(30000);
            return process?.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // UAC prompt declined
        }
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, $".ffbwheel-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
