using Microsoft.Win32;

namespace FfbWheel.Windows.Registration;

/// <summary>
/// Games with Logitech's steering wheel SDK (such as Need for Speed Payback) look up the SDK's DLL in
/// the registry, where G HUB enters it, and ignore every wheel if there is none. This enters the
/// replacement DLL there. 64-bit games only. Needs admin rights.
/// </summary>
public static class LogitechSdkRegistration
{
    private const string KeyPath = @"SOFTWARE\Classes\CLSID\{63BD165D-1584-4E75-AB56-08330350545F}\ServerBinary";

    /// <summary>Keeps what was entered before (by G HUB), to restore it when uninstalling.</summary>
    private const string PreviousValue = "FfbWheelPrevious";

    /// <summary>Returns the DLL that was entered before, or null.</summary>
    public static string? Register(string dllPath)
    {
        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException(Loc.F($"The file {dllPath} is missing."), dllPath);
        }

        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.CreateSubKey(KeyPath);
        var current = key.GetValue(null) as string;
        if (!string.IsNullOrEmpty(current) && !IsSame(current, dllPath))
        {
            key.SetValue(PreviousValue, current);
        }

        key.SetValue(null, dllPath);
        return key.GetValue(PreviousValue) as string;
    }

    /// <summary>Restores the previous entry. Leaves an entry alone that someone else made since.</summary>
    public static void Unregister(string dllPath)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using (var key = root.OpenSubKey(KeyPath, writable: true))
        {
            if (key is null)
            {
                return;
            }

            var previous = key.GetValue(PreviousValue) as string;
            key.DeleteValue(PreviousValue, throwOnMissingValue: false);
            if (key.GetValue(null) is not string current || !IsSame(current, dllPath))
            {
                return;
            }

            if (previous is not null)
            {
                key.SetValue(null, previous);
                return;
            }
        }

        // Nothing was there before: remove the key, and its parent if that is empty now.
        root.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);
        var parentPath = Path.GetDirectoryName(KeyPath)!;
        using var parent = root.OpenSubKey(parentPath);
        if (parent is { SubKeyCount: 0, ValueCount: 0 })
        {
            root.DeleteSubKey(parentPath, throwOnMissingSubKey: false);
        }
    }

    private static bool IsSame(string a, string b) => a.Trim('"').Equals(b, StringComparison.OrdinalIgnoreCase);
}
