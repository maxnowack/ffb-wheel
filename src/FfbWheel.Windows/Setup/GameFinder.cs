using System.Security;
using FfbWheel.Setup;
using Microsoft.Win32;

namespace FfbWheel.Windows.Setup;

public sealed record FoundGame(string Name, string Folder);

/// <summary>Finds installed games that are set up automatically (EA app, Origin and Steam).</summary>
public static class GameFinder
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <param name="log">Gets the places that were searched, to explain why a game was not found.</param>
    public static IReadOnlyList<FoundGame> Find(Action<string>? log = null)
    {
        var games = new List<FoundGame>();
        foreach (var (name, candidate) in Candidates(log))
        {
            if (GameSetupPolicy.KnownGame(name) is not { } known || Normalize(candidate) is not { Length: > 0 } folder
                || games.Any(g => g.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (Directory.Exists(folder))
            {
                games.Add(new FoundGame(known, folder));
            }
            else
            {
                log?.Invoke(Loc.F($"{known}: registered, but the folder is missing: {folder}"));
            }
        }

        return games;
    }

    private static string Normalize(string folder)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim().Trim('"').Replace('/', '\\')));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return "";
        }
    }

    private static IEnumerable<(string Name, string Folder)> Candidates(Action<string>? log)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            foreach (var c in FromRegistry(view, UninstallKey, "DisplayName", "InstallLocation")) yield return c;
            foreach (var c in FromRegistry(view, @"SOFTWARE\EA Games", null, "Install Dir")) yield return c;
        }

        // Steam's own records do not depend on what the folder is called.
        var steamLibraries = SteamLibraryFolders();
        log?.Invoke(steamLibraries.Count == 0
            ? Loc.T("Steam: not found.")
            : Loc.F($"Steam libraries: {string.Join(", ", steamLibraries)}"));
        foreach (var library in steamLibraries)
        {
            foreach (var (appId, folder) in Manifests(library))
            {
                if (GameSetupPolicy.KnownSteamGame(appId) is { } known) yield return (known, folder);
            }
        }

        foreach (var parent in LibraryFolders().Concat(steamLibraries.Select(l => Path.Combine(l, "steamapps", "common"))))
        {
            foreach (var folder in Subfolders(parent))
            {
                yield return (Path.GetFileName(folder), folder);
                foreach (var exe in Files(folder, "*.exe")) yield return (Path.GetFileNameWithoutExtension(exe), folder);
            }
        }
    }

    private static List<(string Name, string Folder)> FromRegistry(
        RegistryView view, string path, string? nameValue, string folderValue)
    {
        var found = new List<(string, string)>();
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(path);
            foreach (var subName in key?.GetSubKeyNames() ?? [])
            {
                using var sub = key!.OpenSubKey(subName);
                var name = nameValue is null ? subName : sub?.GetValue(nameValue) as string;
                if (name is not null && sub?.GetValue(folderValue) is string { Length: > 0 } folder)
                {
                    found.Add((name, folder));
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Not readable: the other sources remain.
        }

        return found;
    }

    /// <summary>Folders that contain one folder per game.</summary>
    private static IEnumerable<string> LibraryFolders()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            foreach (var path in new[]
                     {
                         @"Program Files\EA Games", @"Program Files (x86)\EA Games",
                         @"Program Files (x86)\Origin Games", @"Program Files\Origin Games",
                         "EA Games", "Origin Games", "Games",
                     })
            {
                yield return Path.Combine(drive.RootDirectory.FullName, path);
            }
        }
    }

    /// <summary>All folders that contain a "steamapps" folder.</summary>
    private static List<string> SteamLibraryFolders()
    {
        var steam = SteamFolders().Select(Normalize).Where(f => f.Length > 0).ToList();
        var listed = steam.SelectMany(s => new[] { "steamapps", "config" }
            .SelectMany(sub => SteamLibraries.Parse(ReadText(Path.Combine(s, sub, "libraryfolders.vdf")))));
        return steam.Concat(listed.Select(Normalize))
            .Where(f => f.Length > 0 && Directory.Exists(Path.Combine(f, "steamapps")))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<string> SteamFolders()
    {
        foreach (var (hive, view, path, value) in new[]
                 {
                     (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath"),
                     (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Valve\Steam", "InstallPath"),
                     (RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Valve\Steam", "SteamPath"),
                 })
        {
            if (ReadValue(hive, view, path, value) is { Length: > 0 } folder) yield return folder;
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            foreach (var path in new[]
                     {
                         @"Program Files (x86)\Steam", @"Program Files\Steam", "Steam", "SteamLibrary",
                         @"Games\Steam", @"Games\SteamLibrary",
                     })
            {
                yield return Path.Combine(drive.RootDirectory.FullName, path);
            }
        }
    }

    private static string? ReadValue(RegistryHive hive, RegistryView view, string path, string value)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(path);
            return key?.GetValue(value) as string;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static IEnumerable<(int AppId, string Folder)> Manifests(string library)
    {
        foreach (var file in Files(Path.Combine(library, "steamapps"), "appmanifest_*.acf"))
        {
            if (SteamLibraries.ParseManifest(ReadText(file)) is { } app)
            {
                yield return (app.AppId, Path.Combine(library, "steamapps", "common", app.Folder));
            }
        }
    }

    private static string ReadText(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string[] Files(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetFiles(folder, pattern) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string[] Subfolders(string parent)
    {
        try
        {
            return Directory.Exists(parent) ? Directory.GetDirectories(parent) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
