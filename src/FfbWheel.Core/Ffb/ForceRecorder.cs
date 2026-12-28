using System.Globalization;

namespace FfbWheel.Ffb;

/// <param name="GameForce">What the game asked for, -1 .. 1, positive pushes right.</param>
/// <param name="Force">What the wheel plays after shaping.</param>
/// <param name="SendMs">How long the last transfer to the wheel took.</param>
/// <param name="Reports">Position reports from the wheel so far.</param>
/// <param name="Rebuilt">The game's force as <see cref="ForceReconstructor"/> computes it for this moment.</param>
/// <param name="Stiffness">Force per degree the model has learned.</param>
/// <param name="DelayMs">Delay of the game the model has found.</param>
/// <param name="Rolling">Estimated speed of the car, 0 = stands.</param>
/// <param name="Shake">Vibration and collisions, part of <paramref name="Force"/>.</param>
public readonly record struct ForceSample(
    double TimeMs, double Degrees, double Speed, double GameForce, double Force, double SendMs, int Reports,
    double Rebuilt = 0, double Stiffness = 0, double DelayMs = 0, double EndStop = 0, int Rpm = 0,
    double Rolling = 1, double Shake = 0);

/// <summary>
/// Writes wheel movement and forces to a file while a game drives the wheel, to find out afterwards
/// why something felt wrong. One file per session; only the newest few are kept.
/// </summary>
public sealed class ForceRecorder : IDisposable
{
    public const string FilePrefix = "kraefte-";

    /// <summary>Written by the DLL inside the game: every call with its time.</summary>
    public const string GameFilePrefix = "spiel-";

    /// <summary>While this file exists, the DLL inside the game does not record (see logi_bridge.c).</summary>
    public const string OffFile = "aufzeichnung-aus";

    private const int KeepFiles = 5;
    private const long MaxBytes = 80_000_000;
    private const double SampleIntervalMs = 7.5;

    /// <summary>After a longer pause a new file starts; shorter ones happen when switching windows.</summary>
    private const double NewFileAfterMs = 10 * 60 * 1000;

    private readonly string _folder;
    private readonly string _version;
    private readonly Lock _lock = new();
    private StreamWriter? _writer;
    private bool _enabled = true;
    private string _tuning = "";
    private double _gas, _brake;
    private uint _buttons;
    private double _lastSampleMs = double.NegativeInfinity;

    public ForceRecorder(string folder, string version)
    {
        _folder = folder;
        _version = version;
    }

    /// <summary>Turning it off ends the current recording.</summary>
    public bool Enabled
    {
        set
        {
            lock (_lock)
            {
                _enabled = value;
                var off = Path.Combine(_folder, OffFile);
                Try(() =>
                {
                    if (value)
                    {
                        File.Delete(off);
                    }
                    else
                    {
                        Directory.CreateDirectory(_folder);
                        File.WriteAllText(off, "");
                    }
                });
                if (!value && _writer is { } writer)
                {
                    Try(writer.Dispose);
                    _writer = null;
                }
            }
        }
    }

    public void Add(ForceSample s)
    {
        lock (_lock)
        {
            if (s.TimeMs - _lastSampleMs < SampleIntervalMs)
            {
                return;
            }

            if (s.TimeMs - _lastSampleMs > NewFileAfterMs)
            {
                Finish();
            }

            _lastSampleMs = s.TimeMs;
            Write(string.Create(CultureInfo.InvariantCulture,
                $"S;{s.TimeMs:F0};{s.Degrees:F1};{s.Speed:F0};{s.GameForce:F3};{s.Force:F3};{s.SendMs:F1};{s.Reports};{s.Rebuilt:F3};{s.Stiffness:F5};{s.DelayMs:F0};{s.EndStop:F2};{s.Rpm};{_gas:F2};{_brake:F2};{_buttons:X};{s.Rolling:F2};{s.Shake:F3}"), open: true);
        }
    }

    /// <summary>What the driver does; written with the next sample.</summary>
    public void SetInput(double gas, double brake, uint buttons)
    {
        lock (_lock)
        {
            (_gas, _brake, _buttons) = (gas, brake, buttons);
        }
    }

    /// <summary>Any other effect of the game: springs, road, collisions.</summary>
    public void Add(FfbCommand command)
    {
        lock (_lock)
        {
            Write($"C;{Time()};{command}", open: false);
        }
    }

    public void SetTuning(FfbSettings settings)
    {
        lock (_lock)
        {
            var text = $"{(settings.Enabled ? "an" : "aus")} {FfbTuning.ToText(settings)}";
            if (text != _tuning)
            {
                _tuning = text;
                Write($"T;{Time()};{text}", open: false);
            }
        }
    }

    /// <summary>The driver marks a moment or judges a version. Returns false if nothing is being recorded.</summary>
    public bool Mark(string text)
    {
        lock (_lock)
        {
            Write($"M;{Time()};{text}", open: false);
            return _writer is not null;
        }
    }

    /// <summary>Ends the file.</summary>
    public void Finish()
    {
        lock (_lock)
        {
            Try(() => _writer?.Dispose());
            _writer = null;
        }
    }

    public void Dispose() => Finish();

    private string Time() => _lastSampleMs.ToString("F0", CultureInfo.InvariantCulture);

    private void Write(string line, bool open)
    {
        if (_writer is null && open && _enabled)
        {
            Try(Open);
        }

        if (_writer is { BaseStream.Length: < MaxBytes } writer)
        {
            Try(() => writer.WriteLine(line));
        }
    }

    private void Open()
    {
        Directory.CreateDirectory(_folder);
        foreach (var (prefix, keep) in new[] { (FilePrefix, KeepFiles - 1), (GameFilePrefix, KeepFiles) })
        {
            foreach (var old in Directory.GetFiles(_folder, prefix + "*.log")
                         .OrderByDescending(f => f, StringComparer.Ordinal).Skip(keep))
            {
                Try(() => File.Delete(old));
            }
        }

        var path = Path.Combine(_folder, $"{FilePrefix}{DateTime.Now:yyyyMMdd-HHmmss}.log");
        _writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            AutoFlush = true, // so that the file can be copied at any time
        };
        _writer.WriteLine($"FFB Wheel {_version}; S;ms;degrees;degrees/s;game force;played force (positive = right);ms to send;reports;rebuilt force;force per degree;delay ms;end stop;rpm;gas;brake;buttons");
        _writer.WriteLine($"T;{Time()};{_tuning}");
    }

    /// <summary>A full or locked disk must never disturb the forces.</summary>
    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
