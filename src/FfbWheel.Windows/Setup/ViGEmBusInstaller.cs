using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace FfbWheel.Windows.Setup;

/// <summary>
/// Installs the ViGEmBus driver (virtual Xbox controller, for games that only support gamepads).
/// The final release 1.22.0 is downloaded from its official page and only run if its SHA-256
/// matches the value published in Microsoft's winget repository.
/// </summary>
public static class ViGEmBusInstaller
{
    public const string FileName = "ViGEmBus_1.22.0_x64_x86_arm64.exe";
    private const string Url = "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/" + FileName;
    private const string Sha256 = "89220A7865076B342892F98865F3499FB7C4CFD673159E89D352C360FD014C6A";

    public static bool IsInstalled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ViGEmBus");
        return key is not null;
    }

    /// <summary>Needs admin rights. Throws if the driver could not be installed.</summary>
    /// <param name="workFolder">Folder only administrators can write to.</param>
    /// <param name="offlineCopy">Driver installer next to the setup program, used instead of downloading.</param>
    /// <returns>True if Windows has to be restarted.</returns>
    public static bool Install(string workFolder, string? offlineCopy)
    {
        var installer = Path.Combine(workFolder, FileName);
        try
        {
            if (offlineCopy is not null && File.Exists(offlineCopy))
            {
                File.Copy(offlineCopy, installer, overwrite: true);
            }
            else
            {
                Download(installer);
            }

            using (var stream = File.OpenRead(installer))
            {
                if (Convert.ToHexString(SHA256.HashData(stream)) != Sha256)
                {
                    throw new InvalidDataException(Loc.T("The driver's checksum does not match, not run."));
                }
            }

            using var process = Process.Start(new ProcessStartInfo(installer, "/exenoui /qn /norestart")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
            {
                throw new TimeoutException(Loc.T("The driver installation does not respond."));
            }

            return process.ExitCode switch
            {
                0 => false,
                1641 or 3010 => true,
                var code => throw new InvalidOperationException(Loc.F($"Driver installation reports error {code}.")),
            };
        }
        finally
        {
            try
            {
                File.Delete(installer);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Removed together with the program folder.
            }
        }
    }

    private static void Download(string target)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FfbWheel-Setup");
        File.WriteAllBytes(target, client.GetByteArrayAsync(Url).GetAwaiter().GetResult());
    }
}
