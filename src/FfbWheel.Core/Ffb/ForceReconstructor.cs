namespace FfbWheel.Ffb;

/// <summary>
/// Rebuilds a continuous steering force from what a game sends: few, coarse steps that belong to a
/// wheel position from some time ago.
///
/// Around the current driving state, the force is roughly a straight line over the steering angle:
/// force = base - stiffness * angle. The stiffness is how strongly the tires pull back right now, the
/// base holds everything else, like the pull of a slide. Both change slowly and are learned from
/// the game's own forces. The angle changes quickly, but the tool knows it without delay. So this
/// computes the force the game would send if it knew the angle right now. That is how haptic
/// devices are driven by slow simulations, too.
/// </summary>
public sealed class ForceReconstructor
{
    /// <summary>Delays that are compared to find the game's own.</summary>
    private const int DelayStepMs = 15;
    private const int DelayCount = 13;

    /// <summary>How much driving the stiffness is learned from.</summary>
    private const double LearnMs = 500;

    /// <summary>Only changes quicker than this count for learning.</summary>
    private const double QuickMs = 100;

    /// <summary>The same for choosing the delay, which hardly changes.</summary>
    private const double DelayLearnMs = 6000;

    /// <summary>Angles varying less than this (degrees) say little about the stiffness.</summary>
    private const double CertainDegrees = 1;

    /// <summary>Full force within this many degrees is as stiff as it gets.</summary>
    private const double StiffestDegrees = 45;

    private const double SampleMs = 4;
    private const int HistorySize = 256;

    private readonly double[] _angles = new double[HistorySize]; // one per sample
    private readonly Fit[] _fits = Enumerable.Range(0, DelayCount).Select(_ => new Fit()).ToArray();
    private long _samples;
    private double _sampleMs = double.NaN;
    private double _base;
    private double _usual = 1.0 / 180;

    /// <summary>Force per degree, never negative.</summary>
    public double Stiffness { get; private set; }

    public double Base => _base;

    public double DelayMs { get; private set; } = 60;

    /// <param name="degrees">Where the wheel is now.</param>
    /// <param name="game">What the game asked for last, positive pushes right.</param>
    /// <param name="smoothingMs">How long steps of the game are spread. Does not delay the reaction to the wheel.</param>
    /// <param name="fixedDelayMs">0 finds the delay itself.</param>
    public double Step(double degrees, double game, double nowMs, double smoothingMs, int fixedDelayMs = 0, bool hold = false)
    {
        if (double.IsNaN(_sampleMs) || nowMs - _sampleMs > 500)
        {
            Reset();
            _sampleMs = nowMs;
            Array.Fill(_angles, degrees);
            _base = game;
        }

        while (nowMs - _sampleMs >= SampleMs)
        {
            _sampleMs += SampleMs;
            Learn(degrees, game, smoothingMs, fixedDelayMs, hold);
        }

        return Math.Clamp(_base - Stiffness * degrees, -1, 1);
    }

    public void Reset()
    {
        foreach (var fit in _fits)
        {
            fit.Clear();
        }

        _samples = 0;
        _sampleMs = double.NaN;
        _base = 0;
        Stiffness = 0;
    }

    private void Learn(double degrees, double game, double smoothingMs, int fixedDelayMs, bool hold)
    {
        _angles[_samples++ % HistorySize] = degrees;
        if (hold)
        {
            return; // nothing to learn from a value that the game did not mean
        }

        for (var i = 0; i < DelayCount; i++)
        {
            _fits[i].Add(AngleAgo(i * DelayStepMs), game);
        }

        if (fixedDelayMs > 0)
        {
            DelayMs = Math.Min(fixedDelayMs, (DelayCount - 1) * DelayStepMs);
        }
        else
        {
            var best = 0;
            for (var i = 1; i < DelayCount; i++)
            {
                if (_fits[i].Quality > _fits[best].Quality)
                {
                    best = i;
                }
            }

            if (_fits[best].Quality > 0.3)
            {
                DelayMs += SampleMs / 1000 * (best * DelayStepMs - DelayMs);
            }
        }

        var now = _fits[Math.Clamp((int)Math.Round(DelayMs / DelayStepMs), 0, DelayCount - 1)];
        var wanted = Math.Clamp(now.Stiffness(_usual, CertainDegrees), 0, 1 / StiffestDegrees);
        Stiffness += SampleMs / (80 + SampleMs) * (wanted - Stiffness);
        if (now.Variance > CertainDegrees * CertainDegrees)
        {
            _usual += SampleMs / 15000 * (wanted - _usual);
        }

        // What the straight line does not explain. Filtering only this keeps the reaction to the wheel immediate.
        var rest = game + Stiffness * AngleAgo(DelayMs);
        _base += SampleMs / (Math.Max(smoothingMs, 0) + SampleMs) * (rest - _base);
    }

    private double AngleAgo(double ms)
    {
        var back = Math.Clamp(ms / SampleMs, 0, HistorySize - 2);
        var whole = (int)back;
        double At(int n) => _samples - 1 - n >= 0 ? _angles[(_samples - 1 - n) % HistorySize] : _angles[0];
        return At(whole) + (back - whole) * (At(whole + 1) - At(whole));
    }

    /// <summary>Straight line through recent pairs of angle and force; older ones fade out.</summary>
    private sealed class Fit
    {
        private Window _short, _long;
        private double _slowAngle, _slowForce;
        private bool _started;

        public double Variance => _short.AngleVariance;

        /// <summary>How well angles explain forces, 0 .. 1; only pulling back counts.</summary>
        public double Quality => _long.Covariance >= 0 || _long.AngleVariance < 0.1 || _long.ForceVariance < 1e-4
            ? 0
            : _long.Covariance * _long.Covariance / (_long.AngleVariance * _long.ForceVariance);

        public void Add(double angle, double force)
        {
            // Slow changes come from the car settling into the turn and say little about the tires.
            if (!_started)
            {
                (_slowAngle, _slowForce, _started) = (angle, force, true);
            }

            _slowAngle += SampleMs / QuickMs * (angle - _slowAngle);
            _slowForce += SampleMs / QuickMs * (force - _slowForce);
            angle -= _slowAngle;
            force -= _slowForce;
            _short.Add(angle, force, SampleMs / LearnMs);
            _long.Add(angle, force, SampleMs / DelayLearnMs);
        }

        public double Stiffness(double usual, double certainDegrees)
        {
            var weight = certainDegrees * certainDegrees;
            return (-_short.Covariance + weight * usual) / (_short.AngleVariance + weight);
        }

        public void Clear() => (_short, _long, _started) = (default, default, false);

        private struct Window
        {
            private double _angle, _force;

            public double AngleVariance { get; private set; }

            public double ForceVariance { get; private set; }

            public double Covariance { get; private set; }

            public void Add(double angle, double force, double share)
            {
                var a = angle - _angle;
                var f = force - _force;
                _angle += share * a;
                _force += share * f;
                AngleVariance = (1 - share) * (AngleVariance + share * a * a);
                ForceVariance = (1 - share) * (ForceVariance + share * f * f);
                Covariance = (1 - share) * (Covariance + share * a * f);
            }
        }
    }
}
