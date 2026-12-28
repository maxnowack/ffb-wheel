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
                Loc.F($"Remove {AppInfo.Name}? Games that were set up get their original files back.\r\n\r\nThe ViGEmBus driver stays because other programs might use it. It has its own entry in the list of apps."),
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
                Loc.T("Removing was canceled or failed. Please close all games and try again.") + folders,
                Installation.UninstallTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        Autostart.Apply(false, Installation.ProgramPath);
        WheelRegistration.UnregisterForCurrentUser();
        if (MessageBox.Show(
                Loc.F($"{AppInfo.Name} has been removed.\r\n\r\nAlso delete the settings, logs and recorded drives?"),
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
                MessageBox.Show(Loc.F($"{folder} could not be deleted completely."), Installation.UninstallTitle,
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
