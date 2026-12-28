using System.Diagnostics;
using FfbWheel.Logi;
using FfbWheel.Setup;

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
    public const string BackupSuffix = GameFiles.BackupSuffix;
    public const string MarkerSuffix = GameFiles.MarkerSuffix;

    /// <summary>
    /// Where the DLLs to copy are. The setup program sets this to the program folder, because it
    /// runs from wherever it was downloaded to.
    /// </summary>
    public static string ContentFolder { get; set; } = AppContext.BaseDirectory;

    /// <summary>Why the last installation or removal failed, or null.</summary>
    public static string? LastError { get; private set; }

    /// <summary>The bridge DLL shipped next to FfbWheel.exe (64-bit only).</summary>
    public static string BridgeDllPath => Path.Combine(ContentFolder, "logi-bridge", DefaultDllName);

    /// <summary>The dinput8.dll adapter shipped next to FfbWheel.exe, for 64- or 32-bit games.</summary>
    public static string ProxyDllPath(bool is64Bit) =>
        Path.Combine(ContentFolder, "dinput8-adapter", is64Bit ? "x64" : "x86", ProxyDllName);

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
        GameFiles.IsInstalled(folder, dllName);

    /// <summary>Copies the bridge DLL under every name of the plan. Returns false if declined or failed.</summary>
    public static bool Install(Plan plan) =>
        Copy(plan.Folder, plan.DllNames.Select(name => (BridgeDllPath, name)).ToList());

    /// <summary>Copies the dinput8.dll adapter that matches the game (64-bit if unknown).</summary>
    public static bool InstallProxy(Plan plan) =>
        Copy(plan.Folder, [(ProxyDllPath(plan.Is64Bit ?? true), ProxyDllName)]);

    /// <summary>
    /// Installs what the choice names with a single UAC prompt at most.
    /// With <paramref name="allowElevation"/> off it fails instead of asking.
    /// </summary>
    public static bool Install(Plan plan, GameSetupChoice choice, bool allowElevation)
    {
        if (!allowElevation && !CanWrite(plan.Folder))
        {
            return false;
        }

        var files = new List<(string Source, string Name)>();
        if (choice.Bridge)
        {
            files.AddRange(plan.DllNames.Select(name => (BridgeDllPath, name)));
        }

        if (choice.Adapter)
        {
            files.Add((ProxyDllPath(plan.Is64Bit ?? true), ProxyDllName));
        }

        if (files.Count == 0 || !Copy(plan.Folder, files))
        {
            return false;
        }

        // DLLs an earlier version put here that this game does not need would never be updated again.
        if (CanWrite(plan.Folder))
        {
            try
            {
                GameFiles.RemoveAll(plan.Folder, files.Select(f => f.Name).ToArray());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastError = Loc.F($"Old files could not be removed: {ex.Message}");
                return false;
            }
        }

        if (!IsUpToDate(plan.Folder))
        {
            LastError = Loc.T("Files of an older version are still in the game folder.");
            return false;
        }

        return true;
    }

    /// <summary>Whether any DLL was put into this folder and is still there.</summary>
    public static bool IsAnythingInstalled(string folder) =>
        Directory.EnumerateFiles(folder, "*" + MarkerSuffix).Any(marker => File.Exists(marker[..^MarkerSuffix.Length]));

    /// <summary>Whether the DLLs in this folder are the ones this version ships.</summary>
    public static bool IsUpToDate(string folder) =>
        GameFiles.IsUpToDate(folder, [BridgeDllPath, ProxyDllPath(true), ProxyDllPath(false)]);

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

        return commands.Count == 0 || Run(folder, () => GameFiles.RemoveAll(folder), commands);
    }

    private static bool Copy(string folder, List<(string Source, string Name)> files)
    {
        if (files.FirstOrDefault(f => !File.Exists(f.Source)).Source is { } missing)
        {
            LastError = Loc.F($"The file {missing} is missing.");
            return false;
        }

        return Run(folder, () => files.ForEach(f => GameFiles.Put(f.Source, folder, f.Name)),
            files.SelectMany(f => CopyCommands(f.Source, folder, f.Name)).ToList());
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

    /// <summary>Runs the action if the folder is writable, otherwise the same steps as admin.</summary>
    private static bool Run(string folder, Action action, List<string> commands)
    {
        LastError = null;
        if (CanWrite(folder))
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                LastError = ex.Message;
                return false;
            }
        }

        var script = string.Join(" && ", commands);
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {script}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            process?.WaitForExit(30000);
            if (process is { HasExited: true, ExitCode: 0 })
            {
                return true;
            }

            LastError = Loc.T("Copying as administrator failed.");
            return false;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            LastError = ex.Message;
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
