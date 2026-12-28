using System.Diagnostics;
using Microsoft.Win32;

namespace FfbWheel.Windows.Setup;

/// <summary>Restarts the wheel in Windows, which has the same effect as plugging it in again.</summary>
public static class WheelRestart
{
    private const string HardwareId = "VID_11FF&PID_FF47";

    /// <summary>Needs admin rights. Does nothing if the wheel is not plugged in.</summary>
    public static bool TryRestart()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\USB\{HardwareId}");
        var restarted = false;
        foreach (var instance in key?.GetSubKeyNames() ?? [])
        {
            var pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            var start = new ProcessStartInfo(pnputil) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("/restart-device");
            start.ArgumentList.Add($@"USB\{HardwareId}\{instance}");
            using var process = Process.Start(start)!;
            restarted |= process.WaitForExit(20000) && process.ExitCode == 0;
        }

        return restarted;
    }
}
