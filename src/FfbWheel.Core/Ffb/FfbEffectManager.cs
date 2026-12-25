using FfbWheel.Wheel;

namespace FfbWheel.Ffb;

/// <summary>
/// Plays force feedback commands on the wheel. Used for forces that do not reach the wheel on their
/// own: the Logitech bridge, Xbox rumble and the test buttons. Games with DirectInput force feedback
/// talk to the wheel directly, so this class sends nothing until a command arrives and never resets
/// the wheel.
///
/// Thread-safe: commands may arrive from several threads.
/// </summary>
public sealed class FfbEffectManager
{
    /// <summary>Effect id used for Xbox rumble.</summary>
    public const int RumbleEffectId = -1;

    private const int CenteringEffectId = -2;

    private readonly WheelDevice _device;
    private readonly Action<string> _log;
    private readonly Dictionary<int, Slot> _slots = [];
    private readonly Lock _lock = new();
    private FfbSettings _settings;
    private double _gameGain = 1;
    private bool _centering;
    private bool _ready;

    public FfbEffectManager(WheelDevice device, FfbSettings settings, Action<string>? log = null)
    {
        _device = device;
        _settings = settings;
        _log = log ?? (_ => { });
    }

    public int EffectCount
    {
        get
        {
            lock (_lock)
            {
                return _slots.Count;
            }
        }
    }

    public void UpdateSettings(FfbSettings settings) => Guarded("Einstellungen", () =>
    {
        _settings = settings;
        UpdateCentering();
        SyncAll();
    });

    /// <summary>
    /// Turns the centering spring on or off. Only wanted while games see an Xbox controller, because
    /// then nothing else pulls the wheel back to the center.
    /// </summary>
    public void SetCentering(bool enabled) => Guarded("Zentrierung", () =>
    {
        _centering = enabled;
        UpdateCentering();
    });

    public void Handle(FfbCommand command) => Guarded(command.GetType().Name, () => HandleLocked(command));

    /// <summary>Plays Xbox controller rumble as a vibration on the wheel.</summary>
    /// <param name="largeMotor">0 .. 255 (low frequency)</param>
    /// <param name="smallMotor">0 .. 255 (high frequency)</param>
    public void SetRumble(byte largeMotor, byte smallMotor) => Guarded("Vibration", () =>
    {
        var strength = Math.Clamp(Math.Max(largeMotor, smallMotor * 0.6) / 255.0 * _settings.RumbleScale, 0, 1);
        if (strength < 0.02)
        {
            HandleLocked(new FfbFreeEffect(RumbleEffectId));
            return;
        }

        // Low frequency rumble feels best as a slow shake, high frequency as a buzz.
        var periodic = new FfbSetPeriodic(
            RumbleEffectId, (int)(strength * 10000), 0, 0, largeMotor >= smallMotor ? 60 : 30);
        if (_slots.ContainsKey(RumbleEffectId))
        {
            HandleLocked(periodic);
            return;
        }

        Play(RumbleEffectId, FfbEffectType.Sine, periodic);
    });

    /// <summary>Removes this tool's effects from the wheel; effects of games stay.</summary>
    public void Clear() => Guarded("Aufräumen", () =>
    {
        foreach (var id in _slots.Keys.ToList())
        {
            HandleLocked(new FfbFreeEffect(id));
        }
    });

    private void Guarded(string what, Action action)
    {
        lock (_lock)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
            {
                _log($"Force Feedback ({what}) fehlgeschlagen: {ex.Message}");
            }
        }
    }

    private void Play(int id, FfbEffectType type, FfbCommand parameters)
    {
        HandleLocked(new FfbCreateEffect(id, type));
        HandleLocked(parameters);
        HandleLocked(new FfbSetEffect(id, type, null, 0, 255, 1));
        HandleLocked(new FfbOperate(id, FfbEffectOperation.Start, 1));
    }

    private void UpdateCentering()
    {
        var strength = _centering ? Math.Clamp(_settings.CenteringPercent, 0, 100) * 100 : 0;
        if (strength == 0)
        {
            HandleLocked(new FfbFreeEffect(CenteringEffectId));
            return;
        }

        var condition = new FfbSetCondition(CenteringEffectId, false, 0, strength, strength, 10000, 10000, 0);
        if (_slots.ContainsKey(CenteringEffectId))
        {
            HandleLocked(condition);
        }
        else
        {
            Play(CenteringEffectId, FfbEffectType.Spring, condition);
        }
    }

    private void HandleLocked(FfbCommand command)
    {
        switch (command)
        {
            case FfbCreateEffect c:
                Free(c.EffectId);
                Create(c.EffectId, c.Type);
                break;

            case FfbSetEffect c when _slots.TryGetValue(c.EffectId, out var slot):
                slot.Effect = c;
                Sync(slot);
                break;

            case FfbSetConstant c when _slots.TryGetValue(c.EffectId, out var slot):
                slot.Parameters = c;
                Sync(slot);
                break;

            case FfbSetRamp c when _slots.TryGetValue(c.EffectId, out var slot):
                slot.Parameters = c;
                Sync(slot);
                break;

            case FfbSetPeriodic c when _slots.TryGetValue(c.EffectId, out var slot):
                slot.Parameters = c;
                Sync(slot);
                break;

            case FfbSetCondition { IsY: false } c when _slots.TryGetValue(c.EffectId, out var slot):
                slot.Parameters = c;
                Sync(slot);
                break;

            case FfbSetEnvelope c when _slots.TryGetValue(c.EffectId, out var slot):
                slot.Envelope = c;
                Sync(slot);
                break;

            case FfbOperate c when _slots.TryGetValue(c.EffectId, out var slot):
                Sync(slot);
                var loops = c.LoopCount is <= 0 or > 255 ? (byte)255 : (byte)c.LoopCount;
                _device.Send(PidReports.Operate(slot.Block, c.Operation, loops));
                break;

            case FfbFreeEffect c:
                Free(c.EffectId);
                break;

            case FfbControl { Control: FfbDeviceControl.StopAll or FfbDeviceControl.Reset }:
                foreach (var slot in _slots.Values)
                {
                    _device.Send(PidReports.Operate(slot.Block, FfbEffectOperation.Stop, 0));
                }

                break;

            case FfbSetDeviceGain c:
                _gameGain = c.Gain / 255.0;
                SyncAll();
                break;
        }
    }

    private void Create(int id, FfbEffectType type)
    {
        if (!_ready)
        {
            _device.Send(PidReports.Control(FfbDeviceControl.EnableActuators));
            _device.Send(PidReports.DeviceGain(255));
            _ready = true;
        }

        if (_device.CreateEffect(type) is { } block)
        {
            _slots[id] = new Slot(block, type);
        }
        else
        {
            _log($"Kein Platz mehr im Lenkrad für Effekt {type}.");
        }
    }

    private void Free(int id)
    {
        if (_slots.Remove(id, out var slot))
        {
            _device.Send(PidReports.Operate(slot.Block, FfbEffectOperation.Stop, 0));
            _device.Send(PidReports.FreeBlock(slot.Block));
        }
    }

    private void SyncAll()
    {
        foreach (var slot in _slots.Values)
        {
            Sync(slot);
        }
    }

    /// <summary>Sends whatever changed since the last time.</summary>
    private void Sync(Slot slot)
    {
        var block = slot.Block;
        var direction = (slot.Effect?.DirectionX ?? 1) * (_settings.InvertForces ? -1 : 1);

        // On this wheel a positive force pushes left; commands mean right with a positive value.
        int Force(int value) => (int)Math.Round(-value * direction);

        switch (slot.Parameters)
        {
            case FfbSetConstant p:
                Send(slot, PidReports.Constant(block, Force(p.Magnitude)));
                break;

            case FfbSetRamp p:
                Send(slot, PidReports.Ramp(block, Force(p.Start), Force(p.End)));
                break;

            case FfbSetPeriodic p:
                Send(slot, PidReports.Periodic(
                    block, (int)Math.Abs(p.Magnitude * direction), Force(p.Offset), p.PhaseHundredthsDeg, p.PeriodMs));
                break;

            case FfbSetCondition p:
                var scale = slot.Type == FfbEffectType.Spring ? _settings.SpringScale : _settings.DamperScale;
                Send(slot, PidReports.Condition(
                    block,
                    p.CenterOffset,
                    (int)Math.Round(p.PositiveCoefficient * scale),
                    (int)Math.Round(p.NegativeCoefficient * scale),
                    p.PositiveSaturation,
                    p.NegativeSaturation,
                    p.DeadBand));
                break;
        }

        if (slot.Envelope is { } e)
        {
            Send(slot, PidReports.Envelope(block, e.AttackLevel, e.FadeLevel, e.AttackTimeMs, e.FadeTimeMs));
        }

        if (slot.Effect is { } effect)
        {
            var gain = effect.Gain * Math.Clamp(_settings.Strength, 0, 1) * _gameGain;
            Send(slot, PidReports.SetEffect(block, slot.Type, effect.DurationMs, (byte)Math.Round(gain)));
        }
    }

    private void Send(Slot slot, byte[] report)
    {
        if (slot.Sent.TryGetValue(report[0], out var last) && last.AsSpan().SequenceEqual(report))
        {
            return;
        }

        _device.Send(report);
        slot.Sent[report[0]] = report;
    }

    private sealed class Slot(byte block, FfbEffectType type)
    {
        public byte Block { get; } = block;

        public FfbEffectType Type { get; } = type;

        public FfbSetEffect? Effect { get; set; }

        /// <summary>The type-specific parameters (constant, ramp, periodic or condition).</summary>
        public FfbCommand? Parameters { get; set; }

        public FfbSetEnvelope? Envelope { get; set; }

        /// <summary>Last report sent per report id.</summary>
        public Dictionary<byte, byte[]> Sent { get; } = [];
    }
}
