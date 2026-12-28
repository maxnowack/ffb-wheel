using System.Text.RegularExpressions;

namespace FfbWheel.Setup;

/// <summary>Reads Steam's own files about libraries and installed games.</summary>
public static partial class SteamLibraries
{
    /// <summary>The library folders in libraryfolders.vdf, in the current and the pre-2021 format.</summary>
    public static IReadOnlyList<string> Parse(string vdf) =>
        PathEntry().Matches(vdf).Select(m => m.Groups[1].Value.Replace(@"\\", @"\")).ToList();

    /// <summary>The app id and folder name (below steamapps/common) in an appmanifest_*.acf, or null.</summary>
    public static (int AppId, string Folder)? ParseManifest(string acf)
    {
        var folder = InstallDir().Match(acf);
        return folder.Success && int.TryParse(AppId().Match(acf).Groups[1].Value, out var id)
            ? (id, folder.Groups[1].Value.Replace(@"\\", @"\"))
            : null;
    }

    // Entries with a number as the name are paths in the old format, but app sizes in the new one.
    [GeneratedRegex("\"(?:path|\\d+)\"\\s+\"([^\"]*[\\\\/][^\"]*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex PathEntry();

    [GeneratedRegex("\"appid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AppId();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex InstallDir();
}
