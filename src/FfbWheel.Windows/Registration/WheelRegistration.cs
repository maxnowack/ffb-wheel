using System.Diagnostics;
using Microsoft.Win32;

namespace FfbWheel.Windows.Registration;

/// <summary>
/// Makes DirectInput report the FR-TEC wheel as a driving wheel (DI8DEVTYPE_DRIVING) instead
/// of a joystick. Some games, e.g. NFS Heat, only send force feedback to devices of that type.
///
/// DirectInput reads the device class from the legacy "OEMData" value
/// (JOYREGHWSETTINGS: flags, button count) under the joystick OEM key of the device.
/// The flag JOY_HWS_ISCARCTRL marks a car controller. "OEMName" changes the name games show.
/// </summary>
public static class WheelRegistration
{
    public const string HardwareKey = @"VID_11FF&PID_FF47";

    public const string DisplayName = "FR-TEC FR-Force Racing Wheel";

    private const string OemPath =
        @"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\" + HardwareKey;

    private const uint JoyHwsIsCarCtrl = 0x40;

    public static byte[] OemData(int buttonCount)
    {
        var data = new byte[8];
        BitConverter.GetBytes(JoyHwsIsCarCtrl).CopyTo(data, 0);
        BitConverter.GetBytes((uint)buttonCount).CopyTo(data, 4);
        return data;
    }

    /// <summary>Whether the current user's entry marks the device as a wheel.</summary>
    public static bool IsRegistered(RegistryKey root)
    {
        using var key = root.OpenSubKey(OemPath);
        return key?.GetValue("OEMData") is byte[] { Length: >= 4 } data
               && (BitConverter.ToUInt32(data, 0) & JoyHwsIsCarCtrl) != 0;
    }

    /// <summary>
    /// Writes the entry for the current user (no admin rights needed).
    /// Returns true if something changed, which takes effect after plugging the
    /// wheel in again or a restart.
    /// </summary>
    public static bool RegisterForCurrentUser(int buttonCount)
    {
        if (IsRegistered(Registry.CurrentUser))
        {
            return false;
        }

        using var key = Registry.CurrentUser.CreateSubKey(OemPath);
        key.SetValue("OEMData", OemData(buttonCount), RegistryValueKind.Binary);
        key.SetValue("OEMName", DisplayName, RegistryValueKind.String);
        return true;
    }

    public static void UnregisterForCurrentUser()
    {
        using var key = Registry.CurrentUser.OpenSubKey(OemPath, writable: true);
        key?.DeleteValue("OEMData", throwOnMissingValue: false);
        key?.DeleteValue("OEMName", throwOnMissingValue: false);
    }

    /// <summary>Writes the machine-wide entry directly. Only for processes that already have admin rights.</summary>
    public static void WriteForMachine(int buttonCount)
    {
        using var key = Registry.LocalMachine.CreateSubKey(OemPath);
        key.SetValue("OEMData", OemData(buttonCount), RegistryValueKind.Binary);
        key.SetValue("OEMName", DisplayName, RegistryValueKind.String);
    }

    /// <summary>Removes the machine-wide entry. Only for processes that already have admin rights.</summary>
    public static void RemoveForMachine()
    {
        using var key = Registry.LocalMachine.OpenSubKey(OemPath, writable: true);
        key?.DeleteValue("OEMData", throwOnMissingValue: false);
        key?.DeleteValue("OEMName", throwOnMissingValue: false);
    }

    public static bool IsRegisteredForMachine() => IsRegistered(Registry.LocalMachine);

    /// <summary>
    /// Writes the same entry machine-wide (HKLM), where older games look. Asks for admin rights
    /// via a UAC prompt; only these two values are added.
    /// </summary>
    public static bool RegisterForMachine(int buttonCount)
    {
        var hex = Convert.ToHexString(OemData(buttonCount));
        var key = $@"HKLM\{OemPath.Replace(@"System\", @"SYSTEM\", StringComparison.Ordinal)}";
        var script =
            $"reg add \"{key}\" /v OEMData /t REG_BINARY /d {hex} /f && " +
            $"reg add \"{key}\" /v OEMName /t REG_SZ /d \"{DisplayName}\" /f";
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {script}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            process?.WaitForExit(15000);
            return process?.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // UAC prompt declined
        }
    }
}
