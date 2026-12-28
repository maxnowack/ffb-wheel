using FfbWheel.Logi;

namespace FfbWheel.Setup;

/// <summary>What a game folder gets so that the wheel works without any configuration.</summary>
/// <param name="Bridge">The replacement Logitech SDK DLL.</param>
/// <param name="Adapter">The dinput8.dll adapter that presents the wheel as a Logitech G29.</param>
public sealed record GameSetupChoice(bool Bridge, bool Adapter);

/// <summary>Which games are set up automatically, and how.</summary>
public static class GameSetupPolicy
{
    private static readonly (string Key, string ShortKey, int SteamId, string Name)[] Games =
    [
        ("needforspeedpayback", "nfspayback", 1262580, "NFS Payback"),
        ("needforspeedheat", "nfsheat", 1222680, "NFS Heat"),
    ];

    /// <summary>The short name of the game with this Steam app id, or null.</summary>
    public static string? KnownSteamGame(int appId) => Games.FirstOrDefault(g => g.SteamId == appId).Name;

    /// <summary>
    /// The short name of a game that is set up automatically, or null. Accepts folder and
    /// display names, including ones with a trademark sign.
    /// </summary>
    public static string? KnownGame(string name)
    {
        var key = new string(name.Replace("(TM)", "", StringComparison.OrdinalIgnoreCase).Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return Games.FirstOrDefault(g => key.Contains(g.Key, StringComparison.Ordinal)
                                         || key.Contains(g.ShortKey, StringComparison.Ordinal)).Name;
    }

    /// <summary>Games with an anti-cheat are left alone: a foreign DLL could get the player banned.</summary>
    public static bool HasAntiCheat(string gameFolder) =>
        Directory.EnumerateFileSystemEntries(gameFolder)
            .Any(p => Path.GetFileName(p).Contains("AntiCheat", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A game that loads the SDK as a DLL only needs the bridge. One with the SDK built in only
    /// needs the adapter. If the scan found neither (copy protection hides it), it gets both;
    /// the game simply does not load what it does not use.
    /// </summary>
    public static GameSetupChoice Choose(bool mentionsSdkDll, GameScanResult scan, bool? is64Bit)
    {
        var bridgePossible = is64Bit != false; // the bridge exists in 64-bit only
        if (mentionsSdkDll && bridgePossible)
        {
            return new GameSetupChoice(Bridge: true, Adapter: false);
        }

        return new GameSetupChoice(Bridge: bridgePossible && !scan.HasSdkFunctionNames, Adapter: true);
    }
}
