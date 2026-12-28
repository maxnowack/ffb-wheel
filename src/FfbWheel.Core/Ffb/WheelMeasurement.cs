using System.Diagnostics;
using System.Globalization;

namespace FfbWheel.Ffb;

/// <summary>
/// Finds out how the wheel itself behaves: how late it moves, how much force it takes to move it at
/// all, how strong it is and how it coasts. Takes about 45 seconds, nobody may hold the wheel.
/// </summary>
public sealed class WheelMeasurement
{
    /// <summary>Stops pushing outwards beyond this angle.</summary>
    private const double SafeDegrees = 150;

    private readonly FfbEffectManager _effects;
    private readonly Action<string> _write;
    private readonly CancellationToken _cancel;
    private readonly double[] _pushes;
    private readonly Lock _lock = new();
    private readonly List<(double Ms, double Degrees)> _positions = [];

    public WheelMeasurement(FfbEffectManager effects, Action<string> write, CancellationToken cancel, double[]? pushes = null)
    {
        _pushes = pushes ?? [0.003, 0.01, 0.03, 0.1, 0.2, 0.4, 0.6, 1];
        _effects = effects;
        _write = write;
        _cancel = cancel;
    }

    private static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>Call for every input report.</summary>
    public void Moved(double degrees)
    {
        lock (_lock)
        {
            _positions.Add((Now, degrees));
        }

        Write($"P;{Now:F1};{degrees:F2}");
    }

    /// <summary>Returns a summary for the user. Throws <see cref="OperationCanceledException"/> if canceled.</summary>
    public string Run()
    {
        try
        {
            Push(0);
            Wait(300);

            var transfers = new List<double>();
            for (var i = 0; i < 60; i++)
            {
                transfers.Add(Push(0));
                _cancel.ThrowIfCancellationRequested();
            }

            var transfer = transfers.Order().ElementAt(transfers.Count / 2);
            Write($"R;{Now:F1};transfer median {transfer:F2} max {transfers.Max():F2}");

            var least = new[] { Breakaway(1), Breakaway(-1) };
            var delays = new List<double>();
            foreach (var force in _pushes.SelectMany(f => new[] { f, -f }))
            {
                if (Pulse(force) is { } delay)
                {
                    delays.Add(delay);
                }
            }

            Center();
            int reports;
            lock (_lock)
            {
                var gaps = _positions.Zip(_positions.Skip(1), (a, b) => b.Ms - a.Ms).Where(g => g < 50).Order().ToList();
                reports = gaps.Count == 0 ? 0 : (int)Math.Round(1000 / Math.Max(gaps[gaps.Count / 2], 0.1));
            }

            string Percent(double? f) => f is { } v ? $"{v * 100:F1} %" : "nicht gefunden";
            var late = delays.Count == 0 ? "nicht gefunden" : $"{delays.Order().ElementAt(delays.Count / 2):F0} ms";
            var summary = string.Create(CultureInfo.GetCultureInfo("de-DE"),
                $"Meldungen pro Sekunde: {reports}, Übertragung: {transfer:F1} ms, reagiert nach: {late}, " +
                $"kleinste Kraft rechts/links: {Percent(least[0])} / {Percent(least[1])}");
            Write($"R;{Now:F1};{summary}");
            return summary;
        }
        finally
        {
            _effects.StopPushing();
        }
    }

    /// <summary>The smallest force that moves the wheel.</summary>
    private double? Breakaway(int side)
    {
        Center();
        var start = Degrees;
        for (var force = 0.002; force <= 0.5; force *= 1.4)
        {
            Push(side * force);
            Wait(150);
            if (Math.Abs(Degrees - start) > 1.5)
            {
                Push(0);
                Write($"R;{Now:F1};breakaway {side * force:F4}");
                return force;
            }
        }

        Push(0);
        return null;
    }

    /// <summary>A short push from rest, then coasting. Returns the time until the wheel moved.</summary>
    private double? Pulse(double force)
    {
        Center();
        var start = Degrees;
        var began = Now;
        Push(force);
        double? moved = null;
        while (Now - began < 180 && Math.Abs(Degrees) < SafeDegrees)
        {
            Wait(1);
            lock (_lock)
            {
                var first = _positions.FindLastIndex(p => p.Ms < began) + 1;
                var hit = _positions.FindIndex(first, p => Math.Abs(p.Degrees - start) > 0.3);
                moved ??= hit < 0 ? null : _positions[hit].Ms - began;
            }
        }

        Push(0);
        Write($"R;{Now:F1};pulse {force:F3} moved after {moved?.ToString("F1", CultureInfo.InvariantCulture) ?? "-"}");
        Wait(700); // coasting shows the friction
        return moved;
    }

    /// <summary>Brings the wheel back near the center, slowly and with little force.</summary>
    private void Center()
    {
        var end = Now + 4000;
        var last = Degrees;
        while (Now < end)
        {
            var degrees = Degrees;
            var speed = (degrees - last) / 0.01;
            last = degrees;
            if (Math.Abs(degrees) < 4 && Math.Abs(speed) < 20)
            {
                break;
            }

            var pull = -Math.Clamp(degrees / 60, -1, 1) * 0.35 - Math.Sign(degrees) * 0.2 - speed / 1000;
            Push(WheelResponse.Command(Math.Clamp(pull, -0.7, 0.7)), log: false);
            Wait(10);
        }

        Push(0);
        Wait(300);
    }

    private double Degrees
    {
        get
        {
            lock (_lock)
            {
                return _positions.Count == 0 ? 0 : _positions[^1].Degrees;
            }
        }
    }

    private double Push(double force, bool log = true)
    {
        var ms = _effects.Push(force);
        if (log)
        {
            Write($"F;{Now:F1};{force:F4};{ms:F2}");
        }

        return ms;
    }

    private void Wait(int ms)
    {
        if (_cancel.WaitHandle.WaitOne(ms))
        {
            _cancel.ThrowIfCancellationRequested();
        }
    }

    private void Write(FormattableString line) => _write(line.ToString(CultureInfo.InvariantCulture));
}
