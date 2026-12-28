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
        MessageBox.Show($"{AppInfo.Name} ist entfernt.", Installation.UninstallTitle,
            MessageBoxButtons.OK, MessageBoxIcon.Information);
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
