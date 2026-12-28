namespace FfbWheel.Ffb;

/// <summary>
/// Finds the feel a driver likes from answers like "better" or "worse". First come very different
/// versions, then small changes of the best one. A change that helped is tried again in the same
/// direction; once nothing helps anymore, the best version has been found.
/// Not thread-safe.
/// </summary>
public sealed class FfbFinder
{
    private sealed record Change(string Name, Func<FfbSettings, double, FfbSettings> Apply);

    private static readonly Change[] Changes =
    [
        new(Loc.T("stronger"), (s, k) => s with { Strength = Math.Min(s.Strength * (1 + 0.3 * k), 1) }),
        new(Loc.T("weaker"), (s, k) => s with { Strength = s.Strength / (1 + 0.3 * k) }),
        new(Loc.T("calmer"), (s, k) => s with { Damping = Math.Min(s.Damping + 0.2 * k, 1) }),
        new(Loc.T("livelier"), (s, k) => s with { Damping = Math.Max(s.Damping - 0.2 * k, 0) }),
        new(Loc.T("softer"), (s, k) => s with { OwnShare = Math.Min(s.OwnShare + 0.25 * k, 1) }),
        new(Loc.T("closer to the game"), (s, k) => s with { OwnShare = Math.Max(s.OwnShare - 0.25 * k, 0) }),
        new(Loc.T("faster"), (s, k) => s with { SmoothingMs = (int)(s.SmoothingMs / (1 + k)) }),
        new(Loc.T("smoother"), (s, k) => s with { SmoothingMs = Math.Min((int)((s.SmoothingMs + 5) * (1 + k)), 100) }),
        new(Loc.T("more vibration"), (s, k) => s with { VibrationScale = Math.Min(s.VibrationScale + 0.4 * k, 2) }),
        new(Loc.T("less vibration"), (s, k) => s with { VibrationScale = Math.Max(s.VibrationScale - 0.4 * k, 0) }),
    ];

    private readonly Queue<FfbPreset> _versions;
    private double _size = 1;
    private int _change;
    private int _withoutSuccess;

    /// <param name="current">The settings to beat.</param>
    public FfbFinder(FfbSettings current)
    {
        Best = current;
        _versions = new Queue<FfbPreset>(FfbTuning.Presets.Where(p => current.Apply(p) != current));
        Candidate = current;
        Next();
    }

    public FfbSettings Best { get; private set; }

    public string BestName { get; private set; } = Loc.T("Previous setting");

    public FfbSettings Candidate { get; private set; }

    public string CandidateName { get; private set; } = "";

    /// <summary>Number of the version being tried, from 1.</summary>
    public int Number { get; private set; }

    public bool Finished { get; private set; }

    /// <summary>The driver compares: false plays the best version so far.</summary>
    public bool ShowsCandidate { get; private set; }

    public FfbSettings Current => ShowsCandidate && !Finished ? Candidate : Best;

    public void Toggle() => ShowsCandidate = !ShowsCandidate;

    /// <summary>Takes the driver's answer about the candidate, compared to the best version.</summary>
    public void Answer(bool better)
    {
        if (Finished)
        {
            return;
        }

        var refining = _refining;
        if (better)
        {
            Best = Candidate;
            BestName = CandidateName;
            _withoutSuccess = 0;
        }
        else if (refining)
        {
            _withoutSuccess++;
            _change = (_change + 1) % Changes.Length;
        }

        Next();
    }

    private bool _refining;

    private void Next()
    {
        ShowsCandidate = true;
        Number++;
        if (_versions.TryDequeue(out var version))
        {
            Candidate = Best.Apply(version);
            CandidateName = version.Name;
            return;
        }

        _refining = true;
        while (true)
        {
            if (_withoutSuccess >= Changes.Length)
            {
                _withoutSuccess = 0;
                _size /= 2;
                if (_size < 0.5)
                {
                    Finished = true;
                    ShowsCandidate = false;
                    return;
                }
            }

            var change = Changes[_change];
            var candidate = change.Apply(Best, _size);
            if (candidate != Best)
            {
                Candidate = candidate;
                CandidateName = Loc.F($"Slightly {change.Name}");
                return;
            }

            _withoutSuccess++; // already at the end of the range
            _change = (_change + 1) % Changes.Length;
        }
    }
}
