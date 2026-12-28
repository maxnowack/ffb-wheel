using FfbWheel.Ffb;

namespace FfbWheel.Logi;

/// <summary>Snapshot of what a game requested through the Logitech Steering Wheel SDK.</summary>
public sealed record LogiForceState
{
    public static readonly LogiForceState Idle = new();

    public bool SpringActive { get; init; }
    public int SpringOffset { get; init; }
    public int SpringSaturation { get; init; }
    public int SpringCoefficient { get; init; }
    public bool ConstantActive { get; init; }
    public int ConstantMagnitude { get; init; }
    public bool DamperActive { get; init; }
    public int DamperCoefficient { get; init; }
    public bool DirtRoadActive { get; init; }
    public int DirtRoadMagnitude { get; init; }
    public bool BumpyRoadActive { get; init; }
    public int BumpyRoadMagnitude { get; init; }
    public bool SlipperyRoadActive { get; init; }
    public int SlipperyRoadMagnitude { get; init; }
    public bool SurfaceActive { get; init; }
    public int SurfaceType { get; init; }
    public int SurfaceMagnitude { get; init; }
    public int SurfacePeriodMs { get; init; }
    public bool Airborne { get; init; }
    public bool SoftstopActive { get; init; }
    public int SoftstopRange { get; init; }
    public int SideCollisionCount { get; init; }
    public int SideCollisionMagnitude { get; init; }
    public int FrontalCollisionCount { get; init; }
    public int FrontalCollisionMagnitude { get; init; }
    public bool ForceEnabled { get; init; } = true;
    public int OverallGain { get; init; } = 100;
    public int SpringGain { get; init; } = 100;
    public int DamperGain { get; init; } = 100;
    public int OperatingRange { get; init; } = 900;

    public static LogiForceState FromFields(ReadOnlySpan<int> fields)
    {
        var f = fields.ToArray();
        int V(LogiForceField field) => f[(int)field];
        bool B(LogiForceField field) => f[(int)field] != 0;
        int Gain(LogiForceField field) => f[(int)field] is > 0 and <= 200 ? f[(int)field] : 100;

        return new LogiForceState
        {
            SpringActive = B(LogiForceField.SpringActive),
            SpringOffset = V(LogiForceField.SpringOffset),
            SpringSaturation = V(LogiForceField.SpringSaturation),
            SpringCoefficient = V(LogiForceField.SpringCoefficient),
            ConstantActive = B(LogiForceField.ConstantActive),
            ConstantMagnitude = V(LogiForceField.ConstantMagnitude),
            DamperActive = B(LogiForceField.DamperActive),
            DamperCoefficient = V(LogiForceField.DamperCoefficient),
            DirtRoadActive = B(LogiForceField.DirtRoadActive),
            DirtRoadMagnitude = V(LogiForceField.DirtRoadMagnitude),
            BumpyRoadActive = B(LogiForceField.BumpyRoadActive),
            BumpyRoadMagnitude = V(LogiForceField.BumpyRoadMagnitude),
            SlipperyRoadActive = B(LogiForceField.SlipperyRoadActive),
            SlipperyRoadMagnitude = V(LogiForceField.SlipperyRoadMagnitude),
            SurfaceActive = B(LogiForceField.SurfaceActive),
            SurfaceType = V(LogiForceField.SurfaceType),
            SurfaceMagnitude = V(LogiForceField.SurfaceMagnitude),
            SurfacePeriodMs = V(LogiForceField.SurfacePeriodMs),
            Airborne = B(LogiForceField.Airborne),
            SoftstopActive = B(LogiForceField.SoftstopActive),
            SoftstopRange = V(LogiForceField.SoftstopRange),
            SideCollisionCount = V(LogiForceField.SideCollisionCount),
            SideCollisionMagnitude = V(LogiForceField.SideCollisionMagnitude),
            FrontalCollisionCount = V(LogiForceField.FrontalCollisionCount),
            FrontalCollisionMagnitude = V(LogiForceField.FrontalCollisionMagnitude),
            // The DLL writes 1 on initialization; 0 there means "never written" only before that.
            ForceEnabled = B(LogiForceField.ForceEnabled),
            OverallGain = Gain(LogiForceField.OverallGain),
            SpringGain = Gain(LogiForceField.SpringGain),
            DamperGain = Gain(LogiForceField.DamperGain),
            OperatingRange = V(LogiForceField.OperatingRange),
        };
    }
}

/// <summary>
/// Turns Logitech SDK force requests (high-level: "spring", "dirt road", "side collision")
/// into DirectInput-style effects for <see cref="FfbEffectManager"/>. Only differences to the
/// previous state are sent, so it can be called on every poll.
/// </summary>
public sealed class LogiForceTranslator
{
    public const int FirstEffectId = 200;
    public const int CollisionDurationMs = 150;

    public const int SpringId = FirstEffectId;
    public const int ConstantId = FirstEffectId + 1;
    public const int DamperId = FirstEffectId + 2;
    private const int DirtRoadId = FirstEffectId + 3;
    private const int BumpyRoadId = FirstEffectId + 4;
    private const int SurfaceId = FirstEffectId + 5;
    public const int SoftstopId = FirstEffectId + 6;
    public const int SideCollisionId = FirstEffectId + 7;
    public const int FrontalCollisionId = FirstEffectId + 8;

    private readonly Action<FfbCommand> _send;
    private readonly Func<double> _rangeRatio;
    private readonly Dictionary<int, (FfbEffectType Type, FfbCommand Parameters)> _active = [];
    private LogiForceState? _last;

    /// <param name="rangeRatio">
    /// The rotation the game uses divided by the wheel's own. The game places the center of a spring
    /// within its own range, the wheel within its full rotation.
    /// </param>
    public LogiForceTranslator(Action<FfbCommand> send, Func<double>? rangeRatio = null)
    {
        _send = send;
        _rangeRatio = rangeRatio ?? (() => 1);
    }

    public IReadOnlyCollection<int> ActiveEffects => _active.Keys;

    public void Apply(LogiForceState s)
    {
        var last = _last;
        _last = s;

        if (!s.ForceEnabled)
        {
            StopAll();
            return;
        }

        var gain = s.OverallGain / 100.0;
        int Scale(int percent, double factor = 1) =>
            (int)Math.Round(Math.Clamp(percent * 100 * factor * gain, -10000, 10000));

        // The SDK follows DirectInput: a positive force comes from the right, so it pushes left.
        // Commands mean right with a positive value, hence the minus for constant forces below.
        // The wrong sign turns the self-centering of a car into a force that rips the wheel outwards.
        var springFactor = s.SpringGain / 100.0
                           * (s.SlipperyRoadActive ? Math.Clamp(100 - s.SlipperyRoadMagnitude, 0, 100) / 100.0 : 1);
        Want(SpringId, FfbEffectType.Spring, s.SpringActive && !s.Airborne
            ? Condition(SpringId, (int)Math.Round(s.SpringOffset * 100 * _rangeRatio()), Scale(s.SpringCoefficient, springFactor),
                Math.Clamp(s.SpringSaturation, 0, 100) * 100, 0)
            : null);

        Want(DamperId, FfbEffectType.Damper, s.DamperActive && !s.Airborne
            ? Condition(DamperId, 0, Scale(s.DamperCoefficient, s.DamperGain / 100.0), 10000, 0)
            : null);

        Want(ConstantId, FfbEffectType.Constant, s.ConstantActive
            ? new FfbSetConstant(ConstantId, -Scale(s.ConstantMagnitude))
            : null);

        Want(DirtRoadId, FfbEffectType.Sine, s.DirtRoadActive
            ? new FfbSetPeriodic(DirtRoadId, Math.Abs(Scale(s.DirtRoadMagnitude)), 0, 0, 40)
            : null);

        Want(BumpyRoadId, FfbEffectType.Square, s.BumpyRoadActive
            ? new FfbSetPeriodic(BumpyRoadId, Math.Abs(Scale(s.BumpyRoadMagnitude)), 0, 0, 100)
            : null);

        var surfaceType = s.SurfaceType switch
        {
            1 => FfbEffectType.Square,
            2 => FfbEffectType.Triangle,
            _ => FfbEffectType.Sine,
        };
        Want(SurfaceId, surfaceType, s.SurfaceActive
            ? new FfbSetPeriodic(SurfaceId, Math.Abs(Scale(s.SurfaceMagnitude)), 0, 0,
                Math.Clamp(s.SurfacePeriodMs, 10, 1000))
            : null);

        // Soft stop: a strong spring that only acts outside the usable range.
        Want(SoftstopId, FfbEffectType.Spring, s.SoftstopActive
            ? Condition(SoftstopId, 0, 10000, 10000, Math.Clamp(s.SoftstopRange, 0, 100) * 100)
            : null);

        // Collisions are one-shots: the DLL counts calls, every new call plays once.
        if (last is not null && s.SideCollisionCount != last.SideCollisionCount)
        {
            Trigger(SideCollisionId, FfbEffectType.Constant,
                new FfbSetConstant(SideCollisionId, -Scale(s.SideCollisionMagnitude)));
        }

        if (last is not null && s.FrontalCollisionCount != last.FrontalCollisionCount)
        {
            Trigger(FrontalCollisionId, FfbEffectType.Square,
                new FfbSetPeriodic(FrontalCollisionId, Math.Abs(Scale(s.FrontalCollisionMagnitude)), 0, 0, 75));
        }
    }

    /// <summary>Removes every effect from the wheel, e.g. when the game quits.</summary>
    public void Reset()
    {
        StopAll();
        _last = null;
    }

    private void StopAll()
    {
        foreach (var id in _active.Keys.ToList())
        {
            _send(new FfbFreeEffect(id));
        }

        _active.Clear();
    }

    private static FfbSetCondition Condition(int id, int center, int coefficient, int saturation, int deadBand) =>
        new(id, false, Math.Clamp(center, -10000, 10000), coefficient, coefficient, saturation, saturation, deadBand);

    private void Want(int id, FfbEffectType type, FfbCommand? parameters)
    {
        var exists = _active.TryGetValue(id, out var current);
        if (parameters is null)
        {
            if (exists)
            {
                _send(new FfbFreeEffect(id));
                _active.Remove(id);
            }

            return;
        }

        if (exists && current.Type != type)
        {
            _send(new FfbFreeEffect(id));
            exists = false;
        }

        if (!exists)
        {
            _send(new FfbCreateEffect(id, type));
            _send(parameters);
            _send(new FfbSetEffect(id, type, null, 0, 255, 1));
            _send(new FfbOperate(id, FfbEffectOperation.Start, 1));
        }
        else if (!Equals(current.Parameters, parameters))
        {
            _send(parameters);
        }

        _active[id] = (type, parameters);
    }

    private void Trigger(int id, FfbEffectType type, FfbCommand parameters)
    {
        if (!_active.ContainsKey(id))
        {
            _send(new FfbCreateEffect(id, type));
        }

        _send(parameters);
        _send(new FfbSetEffect(id, type, CollisionDurationMs, 0, 255, 1));
        _send(new FfbOperate(id, FfbEffectOperation.Start, 1));
        _active[id] = (type, parameters);
    }
}
