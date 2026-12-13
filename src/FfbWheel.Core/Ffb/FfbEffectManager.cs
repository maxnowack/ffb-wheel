using FfbWheel.IForce;

namespace FfbWheel.Ffb;

/// <summary>
/// Turns DirectInput-style force feedback commands into I-Force packets.
///
/// Effects are stored and played by the wheel itself (like with the original
/// driver): each effect gets a channel plus up to two parameter blocks in the
/// wheel's memory. Later changes only resend the parameter block that changed,
/// which keeps the slow USB link free for fast updates.
///
/// Thread-safe: commands may arrive from several threads.
/// </summary>
public sealed class FfbEffectManager
{
    /// <summary>Effect id used for Xbox rumble.</summary>
    public const int RumbleEffectId = -1;

    private readonly IIForceEffectTarget _target;
    private readonly Action<string> _log;
    private readonly Dictionary<int, EffectSlot> _slots = new();
    private readonly Lock _lock = new();
    private FfbSettings _settings;
    private byte _deviceGain = 255;
    private int? _sentCentering;
    private byte? _sentGain;

    public FfbEffectManager(IIForceEffectTarget target, FfbSettings settings, Action<string>? log = null)
    {
        _target = target;
        _settings = settings;
        _log = log ?? (_ => { });
    }

    /// <summary>Whether a game currently has effects on the wheel.</summary>
    public bool GameActive
    {
        get
        {
            lock (_lock)
            {
                return _slots.Keys.Any(id => id > 0);
            }
        }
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

    /// <summary>Sends gain and centering spring. Call once after connecting.</summary>
    public void Initialize()
    {
        lock (_lock)
        {
            _sentCentering = null;
            _sentGain = null;
            UpdateGainLocked();
            UpdateCenteringLocked();
        }
    }

    public void UpdateSettings(FfbSettings settings)
    {
        lock (_lock)
        {
            _settings = settings;
            UpdateGainLocked();
            UpdateCenteringLocked();
            foreach (var slot in _slots.Values)
            {
                SyncLocked(slot);
            }
        }
    }

    public void Handle(FfbCommand command)
    {
        lock (_lock)
        {
            try
            {
                HandleLocked(command);
            }
            catch (Exception ex)
            {
                _log($"Force-Feedback-Befehl {command.GetType().Name} fehlgeschlagen: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Plays Xbox controller rumble as a vibration on the wheel.
    /// </summary>
    /// <param name="largeMotor">0 .. 255 (low frequency)</param>
    /// <param name="smallMotor">0 .. 255 (high frequency)</param>
    public void SetRumble(byte largeMotor, byte smallMotor)
    {
        var strength = Math.Max(largeMotor, smallMotor * 0.6) / 255.0 * _settings.RumbleScale;
        strength = Math.Clamp(strength, 0, 1);

        lock (_lock)
        {
            if (strength < 0.02)
            {
                if (_slots.ContainsKey(RumbleEffectId))
                {
                    HandleLocked(new FfbOperate(RumbleEffectId, FfbEffectOperation.Stop, 1));
                }

                return;
            }

            // Low frequency rumble feels best as a slow shake, high frequency as a buzz.
            var period = largeMotor >= smallMotor ? 60 : 30;
            var periodic = new FfbSetPeriodic(RumbleEffectId, (int)(strength * 10000), 0, 0, period);

            if (!_slots.ContainsKey(RumbleEffectId))
            {
                HandleLocked(new FfbCreateEffect(RumbleEffectId, FfbEffectType.Sine));
                HandleLocked(periodic);
                HandleLocked(new FfbSetEffect(RumbleEffectId, FfbEffectType.Sine, null, 0, 255, 1.0));
            }
            else
            {
                HandleLocked(periodic);
            }

            if (!_slots[RumbleEffectId].Playing)
            {
                HandleLocked(new FfbOperate(RumbleEffectId, FfbEffectOperation.Start, 1));
            }
        }
    }

    private void HandleLocked(FfbCommand command)
    {
        switch (command)
        {
            case FfbCreateEffect create:
                if (_slots.TryGetValue(create.EffectId, out var existing))
                {
                    ReleaseLocked(existing);
                }

                _slots[create.EffectId] = new EffectSlot(create.EffectId, create.Type);
                UpdateCenteringLocked();
                break;

            case FfbSetEffect set:
            {
                var slot = GetOrCreate(set.EffectId, set.Type);
                if (set.Type != FfbEffectType.None && set.Type != slot.Type)
                {
                    ChangeTypeLocked(slot, set.Type);
                }

                slot.Report = set;
                SyncLocked(slot);
                break;
            }

            case FfbSetConstant constant:
            {
                var slot = GetOrCreate(constant.EffectId, FfbEffectType.Constant);
                slot.ConstantMagnitude = constant.Magnitude;
                slot.Ramp = null;
                SyncLocked(slot);
                break;
            }

            case FfbSetRamp ramp:
            {
                var slot = GetOrCreate(ramp.EffectId, FfbEffectType.Ramp);
                slot.Ramp = (ramp.Start, ramp.End);
                SyncLocked(slot);
                break;
            }

            case FfbSetPeriodic periodic:
            {
                var slot = GetOrCreate(periodic.EffectId, FfbEffectType.Sine);
                slot.Periodic = periodic;
                SyncLocked(slot);
                break;
            }

            case FfbSetCondition condition:
            {
                var slot = GetOrCreate(condition.EffectId, FfbEffectType.Spring);
                if (condition.IsY)
                {
                    slot.ConditionY = condition;
                }
                else
                {
                    slot.ConditionX = condition;
                }

                SyncLocked(slot);
                break;
            }

            case FfbSetEnvelope envelope:
            {
                var slot = GetOrCreate(envelope.EffectId, FfbEffectType.Constant);
                slot.Envelope = envelope;
                SyncLocked(slot);
                break;
            }

            case FfbOperate operate:
                OperateLocked(operate);
                break;

            case FfbFreeEffect free:
                if (_slots.Remove(free.EffectId, out var freed))
                {
                    ReleaseLocked(freed);
                }

                UpdateCenteringLocked();
                break;

            case FfbControl control:
                ControlLocked(control.Control);
                break;

            case FfbSetDeviceGain gain:
                _deviceGain = gain.Gain;
                UpdateGainLocked();
                break;
        }
    }

    private void OperateLocked(FfbOperate operate)
    {
        if (!_slots.TryGetValue(operate.EffectId, out var slot))
        {
            return;
        }

        switch (operate.Operation)
        {
            case FfbEffectOperation.Stop:
                slot.WantsToPlay = false;
                if (slot.Playing && slot.Channel is { } channel)
                {
                    _target.Send(IForceProtocol.Stop(channel));
                }

                slot.Playing = false;
                break;

            case FfbEffectOperation.StartSolo:
                foreach (var other in _slots.Values.Where(s => s != slot && s.Playing))
                {
                    OperateLocked(new FfbOperate(other.Id, FfbEffectOperation.Stop, 0));
                }

                goto case FfbEffectOperation.Start;

            case FfbEffectOperation.Start:
                // Sync starts an effect that is not playing yet; a running one is restarted.
                var wasPlaying = slot.Playing;
                slot.WantsToPlay = true;
                slot.LoopCount = operate.LoopCount;
                SyncLocked(slot);
                if (wasPlaying && slot.IsUploaded)
                {
                    StartLocked(slot);
                }

                break;
        }
    }

    private void ControlLocked(FfbDeviceControl control)
    {
        switch (control)
        {
            case FfbDeviceControl.EnableActuators:
            case FfbDeviceControl.Continue:
                _target.Send(IForceProtocol.EffectState(IForceProtocol.StateEnable));
                break;

            case FfbDeviceControl.DisableActuators:
                StopAllLocked();
                _target.Send(IForceProtocol.EffectState(IForceProtocol.StateStopAll));
                break;

            case FfbDeviceControl.StopAll:
                StopAllLocked();
                break;

            case FfbDeviceControl.Pause:
                _target.Send(IForceProtocol.EffectState(
                    IForceProtocol.StateEnable | IForceProtocol.StatePause));
                break;

            case FfbDeviceControl.Reset:
                StopAllLocked();
                foreach (var slot in _slots.Values.Where(s => s.Id > 0).ToList())
                {
                    _slots.Remove(slot.Id);
                    ReleaseLocked(slot);
                }

                _target.Send(IForceProtocol.EffectState(IForceProtocol.StateEnable));
                UpdateCenteringLocked();
                break;
        }
    }

    private void StopAllLocked()
    {
        foreach (var slot in _slots.Values.Where(s => s.Playing))
        {
            OperateLocked(new FfbOperate(slot.Id, FfbEffectOperation.Stop, 0));
        }
    }

    private EffectSlot GetOrCreate(int id, FfbEffectType fallbackType)
    {
        if (!_slots.TryGetValue(id, out var slot))
        {
            slot = new EffectSlot(id, fallbackType);
            _slots[id] = slot;
            UpdateCenteringLocked();
        }

        return slot;
    }

    private void ChangeTypeLocked(EffectSlot slot, FfbEffectType type)
    {
        if (Classify(slot.Type) != Classify(type))
        {
            FreeModifiersLocked(slot);
        }

        slot.Type = type;
        slot.SentCore = null;
    }

    private void SyncLocked(EffectSlot slot)
    {
        if (slot.Report is not { } report)
        {
            // DirectInput sends the general effect report together with the parameters;
            // until it arrives we do not know duration, gain and direction yet.
            return;
        }

        var kind = Classify(slot.Type);
        if (kind == EffectKind.Unsupported)
        {
            if (!slot.WarnedUnsupported)
            {
                _log($"Effekttyp {slot.Type} wird vom Lenkrad nicht unterstützt und ignoriert.");
                slot.WarnedUnsupported = true;
            }

            return;
        }

        if (slot.Channel is null)
        {
            slot.Channel = _target.AllocateChannel();
            if (slot.Channel is null)
            {
                _log("Alle Effektkanäle des Lenkrads sind belegt, Effekt wird ignoriert.");
                return;
            }
        }

        if (!AllocateModifiersLocked(slot, kind))
        {
            _log("Effektspeicher des Lenkrads ist voll, Effekt wird ignoriert.");
            return;
        }

        var channel = slot.Channel.Value;
        var mod1 = slot.Modifier1!.Value;
        var mod2 = slot.Modifier2!.Value;
        var gain = report.Gain / 255.0;
        var direction = report.DirectionX * (_settings.InvertForces ? -1 : 1);

        IForcePacket modifier1;
        IForcePacket modifier2;
        IForceWaveform waveform;
        byte axes;
        byte directionByte;

        switch (kind)
        {
            case EffectKind.Constant:
            {
                var magnitude = slot.Ramp is { } ramp
                    ? (ramp.Start + ramp.End) / 2.0 // the wheel has no ramp; use the average force
                    : slot.ConstantMagnitude;
                modifier1 = IForceProtocol.Magnitude(mod1, ToSByte(magnitude / 10000.0 * gain * direction));
                modifier2 = BuildEnvelope(mod2, slot.Envelope, gain);
                waveform = IForceWaveform.Constant;
                axes = IForceProtocol.AxesDirectional;
                directionByte = _settings.DirectionByte;
                break;
            }

            case EffectKind.Periodic:
            {
                var p = slot.Periodic ?? new FfbSetPeriodic(slot.Id, 0, 0, 0, 100);
                modifier1 = IForceProtocol.Period(
                    mod1,
                    ToSByte(p.Magnitude / 10000.0 * gain * direction),
                    ToSByte(p.Offset / 10000.0 * gain * direction),
                    (byte)((int)Math.Round(p.PhaseHundredthsDeg / 36000.0 * 256) & 0xFF),
                    (ushort)Math.Clamp(p.PeriodMs, 1, ushort.MaxValue));
                modifier2 = BuildEnvelope(mod2, slot.Envelope, gain);
                waveform = slot.Type switch
                {
                    FfbEffectType.Square => IForceWaveform.Square,
                    FfbEffectType.Triangle => IForceWaveform.Triangle,
                    FfbEffectType.SawtoothUp => IForceWaveform.SawtoothUp,
                    FfbEffectType.SawtoothDown => IForceWaveform.SawtoothDown,
                    _ => IForceWaveform.Sine,
                };
                axes = IForceProtocol.AxesDirectional;
                directionByte = _settings.DirectionByte;
                break;
            }

            default: // Condition
            {
                var scale = slot.Type == FfbEffectType.Spring ? _settings.SpringScale : _settings.DamperScale;
                modifier1 = BuildCondition(mod1, slot.ConditionX, gain * scale);
                modifier2 = BuildCondition(mod2, slot.ConditionY, gain * scale);
                waveform = slot.Type == FfbEffectType.Spring ? IForceWaveform.Spring : IForceWaveform.Damper;
                axes = IForceProtocol.AxesXAndY;
                directionByte = 0;
                break;
            }
        }

        SendIfChanged(modifier1, ref slot.SentModifier1);
        SendIfChanged(modifier2, ref slot.SentModifier2);

        var core = IForceProtocol.Effect(
            channel,
            waveform,
            axes,
            report.DurationMs is { } duration
                ? (ushort)Math.Clamp(duration, 1, ushort.MaxValue)
                : IForceProtocol.InfiniteDuration,
            directionByte,
            0,
            mod1,
            mod2,
            (ushort)Math.Clamp(report.StartDelayMs, 0, ushort.MaxValue));

        if (SendIfChanged(core, ref slot.SentCore) && slot.Playing)
        {
            // Rewriting the core of a running effect may stop it on the device.
            StartLocked(slot);
        }

        slot.IsUploaded = true;

        if (slot.WantsToPlay && !slot.Playing)
        {
            StartLocked(slot);
        }
    }

    private void StartLocked(EffectSlot slot)
    {
        if (slot.Channel is not { } channel)
        {
            return;
        }

        var loops = slot.LoopCount is <= 1 or >= 255 ? (byte)1 : (byte)slot.LoopCount;
        _target.Send(IForceProtocol.StartRepeated(channel, loops));
        slot.Playing = true;
        slot.WantsToPlay = true;
    }

    private bool AllocateModifiersLocked(EffectSlot slot, EffectKind kind)
    {
        if (slot.Modifier1 is not null && slot.Modifier2 is not null)
        {
            return true;
        }

        var (size1, size2) = kind switch
        {
            EffectKind.Constant => (IForceProtocol.MagnitudeBlockSize, IForceProtocol.EnvelopeBlockSize),
            EffectKind.Periodic => (IForceProtocol.PeriodBlockSize, IForceProtocol.EnvelopeBlockSize),
            _ => (IForceProtocol.ConditionBlockSize, IForceProtocol.ConditionBlockSize),
        };

        slot.Modifier1 ??= _target.Memory.Allocate(size1);
        slot.Modifier2 ??= _target.Memory.Allocate(size2);
        if (slot.Modifier1 is null || slot.Modifier2 is null)
        {
            FreeModifiersLocked(slot);
            return false;
        }

        return true;
    }

    private void FreeModifiersLocked(EffectSlot slot)
    {
        if (slot.Modifier1 is { } m1)
        {
            _target.Memory.Free(m1);
        }

        if (slot.Modifier2 is { } m2)
        {
            _target.Memory.Free(m2);
        }

        slot.Modifier1 = null;
        slot.Modifier2 = null;
        slot.SentModifier1 = null;
        slot.SentModifier2 = null;
        slot.SentCore = null;
        slot.IsUploaded = false;
    }

    private void ReleaseLocked(EffectSlot slot)
    {
        if (slot.Channel is { } channel)
        {
            if (slot.Playing)
            {
                _target.Send(IForceProtocol.Stop(channel));
            }

            _target.FreeChannel(channel);
        }

        FreeModifiersLocked(slot);
        slot.Channel = null;
        slot.Playing = false;
    }

    private void UpdateGainLocked()
    {
        var gain = (byte)Math.Round(
            _deviceGain / 255.0 * Math.Clamp(_settings.Strength, 0, 1) * IForceProtocol.MaxGain);
        if (gain != _sentGain)
        {
            _target.Send(IForceProtocol.Gain(gain));
            _sentGain = gain;
        }
    }

    private void UpdateCenteringLocked()
    {
        var gameActive = _slots.Keys.Any(id => id > 0);
        var percent = gameActive ? _settings.GameCenteringPercent : _settings.IdleCenteringPercent;
        if (percent != _sentCentering)
        {
            foreach (var packet in IForceProtocol.AutoCenter(percent))
            {
                _target.Send(packet);
            }

            _sentCentering = percent;
        }
    }

    private bool SendIfChanged(IForcePacket packet, ref IForcePacket? lastSent)
    {
        if (packet.Equals(lastSent))
        {
            return false;
        }

        _target.Send(packet);
        lastSent = packet;
        return true;
    }

    private static IForcePacket BuildEnvelope(ushort address, FfbSetEnvelope? envelope, double gain)
    {
        if (envelope is null)
        {
            return IForceProtocol.Envelope(address, 0, 0, 0, 0);
        }

        return IForceProtocol.Envelope(
            address,
            (ushort)Math.Clamp(envelope.AttackTimeMs, 0, ushort.MaxValue),
            ToSByte(envelope.AttackLevel / 10000.0 * gain),
            (ushort)Math.Clamp(envelope.FadeTimeMs, 0, ushort.MaxValue),
            ToSByte(envelope.FadeLevel / 10000.0 * gain));
    }

    private static IForcePacket BuildCondition(ushort address, FfbSetCondition? c, double gain)
    {
        if (c is null)
        {
            return IForceProtocol.Condition(address, 0, 0, 0, 0, 0, 0);
        }

        return IForceProtocol.Condition(
            address,
            (sbyte)Math.Clamp(Math.Round(c.PositiveCoefficient / 100.0 * gain), -100, 100),
            (sbyte)Math.Clamp(Math.Round(c.NegativeCoefficient / 100.0 * gain), -100, 100),
            (short)Math.Clamp(Math.Round(c.CenterOffset / 20.0), -500, 500),
            (ushort)Math.Clamp(Math.Round(c.DeadBand / 10.0), 0, 1000),
            (byte)Math.Clamp(Math.Round(c.PositiveSaturation / 100.0), 0, 100),
            (byte)Math.Clamp(Math.Round(c.NegativeSaturation / 100.0), 0, 100));
    }

    /// <summary>Maps -1 .. 1 to a signed byte, avoiding 0x80.</summary>
    internal static sbyte ToSByte(double value) =>
        (sbyte)Math.Clamp(Math.Round(value * 127), -127, 127);

    private static EffectKind Classify(FfbEffectType type) => type switch
    {
        FfbEffectType.Constant or FfbEffectType.Ramp => EffectKind.Constant,
        FfbEffectType.Square or FfbEffectType.Sine or FfbEffectType.Triangle
            or FfbEffectType.SawtoothUp or FfbEffectType.SawtoothDown => EffectKind.Periodic,
        FfbEffectType.Spring or FfbEffectType.Damper or FfbEffectType.Inertia
            or FfbEffectType.Friction => EffectKind.Condition,
        _ => EffectKind.Unsupported,
    };

    private enum EffectKind
    {
        Unsupported,
        Constant,
        Periodic,
        Condition,
    }

    private sealed class EffectSlot(int id, FfbEffectType type)
    {
        public IForcePacket? SentModifier1;
        public IForcePacket? SentModifier2;
        public IForcePacket? SentCore;

        public int Id { get; } = id;

        public FfbEffectType Type { get; set; } = type;

        public FfbSetEffect? Report { get; set; }

        public int ConstantMagnitude { get; set; }

        public (int Start, int End)? Ramp { get; set; }

        public FfbSetPeriodic? Periodic { get; set; }

        public FfbSetCondition? ConditionX { get; set; }

        public FfbSetCondition? ConditionY { get; set; }

        public FfbSetEnvelope? Envelope { get; set; }

        public byte? Channel { get; set; }

        public ushort? Modifier1 { get; set; }

        public ushort? Modifier2 { get; set; }

        public bool IsUploaded { get; set; }

        public bool Playing { get; set; }

        public bool WantsToPlay { get; set; }

        public int LoopCount { get; set; } = 1;

        public bool WarnedUnsupported { get; set; }
    }
}
