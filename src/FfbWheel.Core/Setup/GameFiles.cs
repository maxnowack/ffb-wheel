namespace FfbWheel.Setup;

/// <summary>
/// Puts DLLs into a game folder and takes them out again. A DLL of the same name that the game
/// shipped is kept next to it and restored on removal.
/// </summary>
public static class GameFiles
{
    public const string BackupSuffix = ".ffbwheel-original";
    public const string MarkerSuffix = ".ffbwheel";

    public static bool IsInstalled(string folder, string name) =>
        File.Exists(Path.Combine(folder, name + MarkerSuffix)) && File.Exists(Path.Combine(folder, name));

    /// <summary>
    /// Whether every DLL that was put into the folder is the same as one that would be put there now.
    /// An adapter and a bridge from different versions do not work together.
    /// </summary>
    public static bool IsUpToDate(string folder, IEnumerable<string> sources)
    {
        var current = sources.Where(File.Exists).Select(File.ReadAllBytes).ToList();
        return Directory.GetFiles(folder, "*" + MarkerSuffix)
            .Select(marker => marker[..^MarkerSuffix.Length])
            .Where(File.Exists)
            .All(target => File.ReadAllBytes(target) is var bytes && current.Any(c => bytes.AsSpan().SequenceEqual(c)));
    }

    /// <summary>
    /// Writes a file of this tool. Leaves an identical one alone, so that an update works while a game
    /// has it loaded.
    /// </summary>
    public static void Replace(string target, byte[] content)
    {
        var old = target + ".alt";
        if (File.Exists(target))
        {
            if (File.ReadAllBytes(target).AsSpan().SequenceEqual(content))
            {
                return;
            }

            try
            {
                File.Delete(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Loaded by a running game: Windows allows renaming it, the game keeps using the old one.
                File.Delete(old);
                File.Move(target, old);
            }
        }

        File.WriteAllBytes(target, content);
    }

    /// <summary>Throws before changing anything if <paramref name="source"/> is missing.</summary>
    public static void Put(string source, string folder, string name)
    {
        if (!File.Exists(source))
        {
            throw new FileNotFoundException(Loc.F($"The file {source} is missing."), source);
        }

        var target = Path.Combine(folder, name);
        if (File.Exists(target))
        {
            if (!IsInstalled(folder, name) && !File.Exists(target + BackupSuffix))
            {
                File.Move(target, target + BackupSuffix);
            }
            else
            {
                File.SetAttributes(target, FileAttributes.Normal);
            }
        }

        File.Copy(source, target, overwrite: true);
        File.WriteAllText(target + MarkerSuffix, "FfbWheel");
    }

    /// <summary>Removes every DLL that was put here and restores what the game shipped.</summary>
    /// <param name="keep">Names of DLLs to leave in place.</param>
    public static void RemoveAll(string folder, params string[] keep)
    {
        foreach (var marker in Directory.GetFiles(folder, "*" + MarkerSuffix))
        {
            var target = marker[..^MarkerSuffix.Length];
            if (keep.Contains(Path.GetFileName(target), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Delete(target);
            if (File.Exists(target + BackupSuffix))
            {
                File.Move(target + BackupSuffix, target);
            }

            File.Delete(marker);
        }
    }
}
