using FfbWheel.Config;
using FfbWheel.Windows.Logi;
using FfbWheel.Windows.Registration;

namespace FfbWheel.App;

/// <summary>Started from "Installed apps" in the Windows settings.</summary>
internal static class Uninstaller
{
    public static void Run()
    {
        if (MessageBox.Show(
                $"{AppInfo.Name} entfernen? Eingerichtete Spiele bekommen ihre Originaldateien zurück.\r\n\r\n" +
                "Der Treiber ViGEmBus bleibt, weil andere Programme ihn benutzen könnten. Er steht als eigener " +
                "Eintrag in der App-Liste.",
                Installation.UninstallTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        Signals.QuitRunningTool();

        // Games the user set up by hand are only known to the user's settings.
        var failedFolders = new ConfigStore().Load().GameFolders
            .Where(f => Directory.Exists(f) && !RemoveFrom(f))
            .ToList();
        if (failedFolders.Count > 0 || Installation.RunElevated(Installation.UninstallArgument) != 0)
        {
            var folders = failedFolders.Count > 0 ? "\r\n\r\n" + string.Join("\r\n", failedFolders) : "";
            MessageBox.Show(
                "Entfernen abgebrochen oder fehlgeschlagen. Bitte Spiele beenden und noch einmal versuchen." + folders,
                Installation.UninstallTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        Autostart.Apply(false, Installation.ProgramPath);
        WheelRegistration.UnregisterForCurrentUser();
        if (MessageBox.Show(
                $"{AppInfo.Name} ist entfernt.\r\n\r\nAuch die Einstellungen, Protokolle und aufgezeichneten Fahrten löschen?",
                Installation.UninstallTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            DeleteUserFiles();
        }
    }

    private static void DeleteUserFiles()
    {
        foreach (var folder in new[] { Logs.Folder, Path.GetDirectoryName(new ConfigStore().Path)! })
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show($"{folder} konnte nicht ganz gelöscht werden.", Installation.UninstallTitle,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    private static bool RemoveFrom(string folder)
    {
        try
        {
            return GameInstaller.Uninstall(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
