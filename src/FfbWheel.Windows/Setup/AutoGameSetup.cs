using FfbWheel.Setup;
using FfbWheel.Windows.Logi;

namespace FfbWheel.Windows.Setup;

public enum GameSetupOutcome
{
    AlreadyDone,
    Done,

    /// <summary>The game folder is protected and asking for admin rights was not allowed.</summary>
    NeedsAdmin,
    SkippedAntiCheat,
    Failed,
}

/// <param name="Folder">Where the DLLs are: next to the game's program.</param>
public sealed record GameSetupResult(FoundGame Game, string Folder, GameSetupOutcome Outcome, string? Error = null,
    string? ScanSummary = null);

/// <summary>Sets up every known game that is installed.</summary>
public static class AutoGameSetup
{
    /// <param name="onlyExisting">Only update games that are set up already.</param>
    /// <param name="refresh">Copy the DLLs again even if they are there (after an update of the tool).</param>
    public static IReadOnlyList<GameSetupResult> Run(
        bool allowElevation, bool refresh, IReadOnlyCollection<string> skippedFolders, Action<string>? log = null,
        bool onlyExisting = false)
    {
        var results = new List<GameSetupResult>();
        foreach (var game in GameFinder.Find(log))
        {
            try
            {
                if (SetUp(game, allowElevation, refresh, skippedFolders, onlyExisting) is { } result)
                {
                    results.Add(result);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(new GameSetupResult(game, game.Folder, GameSetupOutcome.Failed, ex.Message));
            }
        }

        return results;
    }

    private static GameSetupResult? SetUp(
        FoundGame game, bool allowElevation, bool refresh, IReadOnlyCollection<string> skippedFolders,
        bool onlyExisting)
    {
        if (GameSetupPolicy.HasAntiCheat(game.Folder))
        {
            return new GameSetupResult(game, game.Folder, GameSetupOutcome.SkippedAntiCheat);
        }

        if (IsSkipped(game.Folder, skippedFolders))
        {
            return null;
        }

        // The scan below reads the whole program, so check the usual place first.
        if (!refresh && GameInstaller.IsAnythingInstalled(game.Folder) && GameInstaller.IsUpToDate(game.Folder))
        {
            return new GameSetupResult(game, game.Folder, GameSetupOutcome.AlreadyDone);
        }

        var plan = GameInstaller.PlanFor(game.Folder);
        if (!refresh && GameInstaller.IsAnythingInstalled(plan.Folder) && GameInstaller.IsUpToDate(plan.Folder))
        {
            return new GameSetupResult(game, plan.Folder, GameSetupOutcome.AlreadyDone);
        }

        if (onlyExisting && !GameInstaller.IsAnythingInstalled(plan.Folder))
        {
            return null;
        }

        var choice = GameSetupPolicy.Choose(plan.GameMentionsLogitech, plan.Scan, plan.Is64Bit);
        if (GameInstaller.Install(plan, choice, allowElevation))
        {
            return new GameSetupResult(game, plan.Folder, GameSetupOutcome.Done, ScanSummary:
                Loc.F($"SDK DLL: {(plan.GameMentionsLogitech ? string.Join(", ", plan.Scan.LogitechDlls) : Loc.T("no"))}, SDK built in: {(plan.Scan.HasSdkFunctionNames ? Loc.T("yes") : Loc.T("no"))}, DirectInput: {(plan.Scan.UsesDirectInput ? Loc.T("yes") : Loc.T("no"))}, XInput: {(plan.Scan.UsesXInput ? Loc.T("yes") : Loc.T("no"))}"));
        }

        return new GameSetupResult(game, plan.Folder,
            allowElevation ? GameSetupOutcome.Failed : GameSetupOutcome.NeedsAdmin, GameInstaller.LastError);
    }

    private static bool IsSkipped(string gameFolder, IEnumerable<string> skippedFolders) =>
        skippedFolders.Any(s => (s + @"\").StartsWith(gameFolder + @"\", StringComparison.OrdinalIgnoreCase));
}
