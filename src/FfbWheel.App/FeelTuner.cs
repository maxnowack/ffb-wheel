using FfbWheel.Ffb;

namespace FfbWheel.App;

/// <summary>Lets the driver try versions of the force feedback while the game keeps running.</summary>
internal sealed class FeelTuner : IDisposable
{
    public static string KeysHint { get; } =
        Loc.T("In the game: Ctrl+Alt+F1 better · Ctrl+Alt+F2 worse · Ctrl+Alt+F3 compare with the best so far · Ctrl+Alt+F9 mark this moment in the log · Ctrl+Alt+F10 force feedback on/off");

    private readonly Func<FfbSettings> _get;
    private readonly Action<FfbSettings> _set;
    private readonly ForceRecorder _recorder;
    private readonly Action<string> _log;
    private readonly Overlay _overlay = new();
    private readonly Hotkeys _hotkeys = new();

    public FeelTuner(
        Func<FfbSettings> get, Action<FfbSettings> set, Action toggleForces, ForceRecorder recorder, Action<string> log)
    {
        _get = get;
        _set = set;
        _recorder = recorder;
        _log = log;

        var free = _hotkeys.Add(Keys.F1, () => Answer(true));
        free &= _hotkeys.Add(Keys.F2, () => Answer(false));
        free &= _hotkeys.Add(Keys.F3, Compare);
        free &= _hotkeys.Add(Keys.F9, () => Tell(
            _recorder.Mark("mark") ? Loc.T("Moment marked") : Loc.T("No recording is running"), 900));
        free &= _hotkeys.Add(Keys.F10, () =>
        {
            toggleForces();
            Tell(_get().Enabled ? Loc.T("Force feedback on") : Loc.T("Force feedback off"), 700);
        });
        if (!free)
        {
            log(Loc.T("Another program already uses some of the shortcuts (Ctrl+Alt+F1 to F10)."));
        }
    }

    public FfbFinder? Finder { get; private set; }

    /// <summary>The version or the settings changed.</summary>
    public event Action? Changed;

    public string Status => Finder switch
    {
        null => Loc.T("Not started yet."),
        { Finished: true } f => Loc.F($"Done. The best one was: {f.BestName}. The setting is saved."),
        { ShowsCandidate: true } f => Loc.F($"You are driving version {f.Number}: {f.CandidateName}. Better or worse than before?"),
        var f => Loc.F($"For comparison you are driving the best so far: {f.BestName}."),
    };

    public bool Running => Finder is { Finished: false };

    public void Start()
    {
        Finder = new FfbFinder(_get());
        ApplyCurrent(Status, 900);
    }

    /// <summary>Ends the search with the best version so far.</summary>
    public void Stop()
    {
        if (Finder is not { } finder)
        {
            return;
        }

        Finder = null;
        if (!finder.Finished)
        {
            Set(finder.Best);
        }

        Changed?.Invoke();
    }

    public void Answer(bool better)
    {
        if (!Running)
        {
            Start(); // the first press of a key in the game starts the search
            return;
        }

        var finder = Finder!;
        var answer = $"{finder.CandidateName}: {(better ? "better" : "worse")}";
        _recorder.Mark(answer);
        _log(answer);
        finder.Answer(better);
        ApplyCurrent((better ? Loc.T("Better – noted. ") : Loc.T("Worse – discarded. ")) + Status, better ? 1200 : 500);
    }

    public void Compare()
    {
        if (!Running)
        {
            Start();
            return;
        }

        Finder!.Toggle();
        ApplyCurrent(Status, Finder.ShowsCandidate ? 900 : 700);
    }

    /// <summary>Takes over settings chosen by hand. That ends a running search.</summary>
    public void Choose(FfbSettings settings)
    {
        Finder = null;
        Set(settings);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _hotkeys.Dispose();
        _overlay.Dispose();
    }

    private void ApplyCurrent(string text, int tone)
    {
        Set(Finder!.Current);
        Changed?.Invoke();
        Tell(text, tone);
    }

    private void Set(FfbSettings settings) => _set(_get().Apply(new FfbPreset("", "", settings)));

    private void Tell(string text, int tone)
    {
        _overlay.ShowText(text);
        Task.Run(() => Console.Beep(tone, 120));
    }
}
