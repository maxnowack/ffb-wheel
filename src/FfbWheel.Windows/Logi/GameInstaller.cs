using System.Diagnostics;
using FfbWheel.Logi;

namespace FfbWheel.Windows.Logi;

/// <summary>
/// Puts the replacement Logitech SDK DLL or the dinput8.dll adapter into a game folder and takes
/// them out again. A DLL of the same name that the game shipped is kept as "*.ffbwheel-original"
/// and restored on removal (the dinput8.dll adapter also passes calls on to such a kept DLL).
/// Game folders under Program Files need admin rights; then a UAC prompt appears.
/// </summary>
public static class GameInstaller
{
    public const string DefaultDllName = "LogitechSteeringWheelEnginesWrapper.dll";
    public const string ProxyDllName = "dinput8.dll";
    public const string BackupSuffix = ".ffbwheel-original";
    public const string MarkerSuffix = ".ffbwheel";

    /// <summary>The bridge DLL shipped next to FfbWheel.exe (64-bit only).</summary>
    public static string BridgeDllPath => Path.Combine(AppContext.BaseDirectory, "logi-bridge", DefaultDllName);

    /// <summary>The dinput8.dll adapter shipped next to FfbWheel.exe, for 64- or 32-bit games.</summary>
    public static string ProxyDllPath(bool is64Bit) =>
        Path.Combine(AppContext.BaseDirectory, "dinput8-adapter", is64Bit ? "x64" : "x86", ProxyDllName);

    /// <param name="Folder">Where the DLL goes: next to the game's program.</param>
    /// <param name="DllNames">Names the bridge DLL is copied under.</param>
    /// <param name="GameMentionsLogitech">The game names a Logitech SDK DLL.</param>
    /// <param name="Scan">What the scan of the game folder found.</param>
    /// <param name="Is64Bit">The game's program is 64-bit (null if unknown).</param>
    public sealed record Plan(
        string Folder, IReadOnlyList<string> DllNames, bool GameMentionsLogitech, GameScanResult Scan, bool? Is64Bit)
    {
        /// <summary>The SDK is probably built into the game: only the dinput8.dll adapter can help.</summary>
        public bool SdkBuiltIn => !GameMentionsLogitech && Scan.HasSdkFunctionNames;
    }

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
        var exe = scan.Files.FirstOrDefault(f => f.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                                 && f.Markers.Concat(f.Imports)
                                                     .Any(m => names.Contains(m, StringComparer.OrdinalIgnoreCase)
                                                               || m == GameScanner.SdkFunctionMarker))?.Path
                  ?? scan.Files.FirstOrDefault(f => f.Markers.Concat(f.Imports)
                      .Any(m => names.Contains(m, StringComparer.OrdinalIgnoreCase)))?.Path
                  ?? Directory.EnumerateFiles(gameFolder, "*.exe", SearchOption.AllDirectories)
                      .OrderByDescending(f => new FileInfo(f).Length)
                      .FirstOrDefault();
        var folder = exe is null ? gameFolder : Path.GetDirectoryName(exe)!;
        var is64Bit = exe is not null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? GameScanner.Is64Bit(exe)
            : null;
        return new Plan(folder, names, mentions, scan, is64Bit);
    }

    public static bool IsInstalled(string folder, string dllName = DefaultDllName) =>
        File.Exists(Path.Combine(folder, dllName + MarkerSuffix));

    /// <summary>Copies the bridge DLL under every name of the plan. Returns false if declined or failed.</summary>
    public static bool Install(Plan plan) =>
        Run(plan.Folder, plan.DllNames.SelectMany(name => CopyCommands(BridgeDllPath, plan.Folder, name)).ToList());

    /// <summary>Copies the dinput8.dll adapter that matches the game (64-bit if unknown).</summary>
    public static bool InstallProxy(Plan plan) =>
        Run(plan.Folder, CopyCommands(ProxyDllPath(plan.Is64Bit ?? true), plan.Folder, ProxyDllName).ToList());

    /// <summary>Removes every DLL installed here and restores what the game shipped.</summary>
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

    private static IEnumerable<string> CopyCommands(string source, string folder, string name)
    {
        var target = Path.Combine(folder, name);
        if (File.Exists(target) && !IsInstalled(folder, name) && !File.Exists(target + BackupSuffix))
        {
            yield return $"move /y \"{target}\" \"{target}{BackupSuffix}\"";
        }

        yield return $"copy /y \"{source}\" \"{target}\"";
        yield return $"echo FfbWheel> \"{target}{MarkerSuffix}\"";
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
