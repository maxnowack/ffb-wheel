using System.IO.Compression;
using FfbWheel.Config;

namespace FfbWheel.App;

/// <summary>All files that help to find out why something felt or went wrong.</summary>
internal static class Logs
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FfbWheel");

    /// <summary>Packs all logs, the settings and the log shown in the window into one file.</summary>
    public static void Pack(string target, AppConfig config, IEnumerable<string> windowLog)
    {
        using var zip = new ZipArchive(File.Create(target), ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }

        Add("einstellungen.json", ConfigStore.Serialize(config));
        Add("protokoll.txt", string.Join(Environment.NewLine, windowLog));
        Add("version.txt", $"{Application.ProductVersion}, {Environment.OSVersion}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        if (!Directory.Exists(Folder))
        {
            return;
        }

        foreach (var path in Directory.GetFiles(Folder, "*.log"))
        {
            // The game and this tool may still be writing to it.
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var entry = zip.CreateEntry(Path.GetFileName(path)).Open();
            source.CopyTo(entry);
        }
    }
}
