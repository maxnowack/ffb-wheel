using System.Diagnostics;
using FfbWheel.Logi;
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
    private const int EndStopEffectId = -3;
    private const int SteeringEffectId = -4;
    private const int DamperEffectId = -5;
    private const int MeasureEffectId = -6;

    /// <summary>Changes below this (of 10000) cannot be felt and are not worth a transfer.</summary>
    private const int SmallestStep = 40;

    /// <summary>Half the wheel's rotation, for the center of springs.</summary>
    private const double WheelHalfDegrees = 450;

    private const double SteeringIntervalMs = 4;

    /// <summary>
    /// Games change springs, dampers and road effects with every frame. Every transfer delays the
    /// steering force, so these only get a turn this often, always with the latest values.
    /// </summary>
    private const double OtherIntervalMs = 40;

    private readonly WheelDevice _device;
    private readonly Action<string> _log;
    private readonly Dictionary<int, Slot> _slots = [];
    private readonly Lock _lock = new();
    private FfbSettings _settings;
    private double _gameGain = 1;
    private bool _centering;
    private int _endStop;
    private readonly SteeringForceShaper _shaper = new();
    private readonly Func<double> _clockMs;
    private double _gameForce;
    private GameSpring _gameSpring;
    private double _gameDamper;
    private readonly GameShakes _shakes = new();
    private int _steeringForce;
    private double _steeringSentMs = double.NegativeInfinity;
    private double _otherSentMs = double.NegativeInfinity;
    private double _sendMs;
    private bool _gameActive;
    private bool _ready;
    private bool _closed;

    public FfbEffectManager(WheelDevice device, FfbSettings settings, Action<string>? log = null, Func<double>? clockMs = null)
    {
        _clockMs = clockMs ?? (() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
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

    public void UpdateSettings(FfbSettings settings) => Guarded(Loc.T("settings"), () =>
    {
        var wasEnabled = _settings.Enabled;
        _settings = settings;
        if (settings.Enabled != wasEnabled)
        {
            SwitchMotor();
        }

        UpdateCentering();
        UpdateDamper();
        SyncAll();
    });

    /// <summary>
    /// Call regularly: while force feedback is turned off, switches the motor off again in case a game
    /// has switched it on. Games keep running their effects, they just cannot be felt.
    /// </summary>
    public void KeepDisabled() => Guarded(Loc.T("switching off"), () =>
    {
        if (!_settings.Enabled)
        {
            SwitchMotor();
        }
    });

    /// <summary>
    /// While a game uses the Logitech interface, every force comes from here and simply becomes zero.
    /// The motor stays on: the wheel does not reliably obey the command to switch it off, and it may
    /// fall back to its own centering. Playing a force of zero keeps the wheel free, as measured.
    /// </summary>
    private void SwitchMotor() => _device.Send(PidReports.Control(
        _settings.Enabled || _gameActive || _endStop != 0 ? FfbDeviceControl.EnableActuators : FfbDeviceControl.DisableActuators));

    /// <summary>
    /// Turns the centering spring on or off. Only wanted while games see an Xbox controller, because
    /// then nothing else pulls the wheel back to the center.
    /// </summary>
    public void SetCentering(bool enabled) => Guarded(Loc.T("centering"), () =>
    {
        _centering = enabled;
        UpdateCentering();
    });

    /// <summary>
    /// Pushes the wheel back at the end of its limited rotation, see <see cref="Input.SteeringRange.StopForce"/>.
    /// Always as strong as asked, whatever the strength setting.
    ///
    /// Played as a spring that pulls to the opposite end and whose saturation is the wanted force.
    /// Unlike a constant force, a spring cannot push outwards.
    /// </summary>
    /// <param name="force">-10000 .. 10000, positive pushes right, 0 = off.</param>
    public void SetEndStop(int force)
    {
        if (force == Volatile.Read(ref _endStop))
        {
            return; // called for every input report
        }

        Guarded(Loc.T("end stop"), () =>
        {
            var wasOff = _endStop == 0;
            _endStop = force;
            if (_gameActive)
            {
                return; // part of the steering force, see Tick
            }

            if (wasOff != (force == 0) && !_settings.Enabled)
            {
                SwitchMotor();
            }

            PlayEndStop(wasOff);
        });
    }

    private void PlayEndStop(bool wasOff)
    {
        var force = _endStop;
        if (force == 0)
        {
            HandleLocked(new FfbOperate(EndStopEffectId, FfbEffectOperation.Stop, 0));
            return;
        }

        var saturation = Math.Abs(force);
        var spring = new FfbSetCondition(
            EndStopEffectId, false, Math.Sign(force) * 10000, 10000, 10000, saturation, saturation, 0);
        if (!_slots.ContainsKey(EndStopEffectId))
        {
            Play(EndStopEffectId, FfbEffectType.Spring, spring);
            return;
        }

        HandleLocked(spring);
        if (wasOff)
        {
            HandleLocked(new FfbOperate(EndStopEffectId, FfbEffectOperation.Start, 1));
        }
    }

    /// <summary>While a game drives the wheel through the Logitech interface, for every played force.</summary>
    public event Action<ForceSample>? Sampled;

    /// <summary>Reports where the wheel is, for every input report.</summary>
    public void Moved(double degrees) => _shaper.Moved(degrees, _clockMs());

    public void SetPedals(double gas, double brake) => _shaper.Pedals(gas, brake);

    public void Handle(FfbCommand command) => Guarded(command.GetType().Name, () =>
    {
        switch (command)
        {
            case FfbTick tick:
                Tick(tick.GameActive, tick.Rpm);
                break;

            case { } when _gameActive && _shakes.Handle(command, _clockMs()):
                if (command is FfbOperate { EffectId: LogiForceTranslator.SideCollisionId or LogiForceTranslator.FrontalCollisionId })
                {
                    _shaper.Crashed(_clockMs());
                }

                break;
            // The steering force of a game only sets the goal, Tick plays it.
            case FfbSetConstant { EffectId: LogiForceTranslator.ConstantId } c:
                _gameForce = c.Magnitude / 10000.0;
                break;

            case FfbFreeEffect { EffectId: LogiForceTranslator.ConstantId }:
                _gameForce = 0;
                break;

            // Springs and dampers of the game, too: the wheel plays weak ones far too strongly.
            case FfbSetCondition { EffectId: LogiForceTranslator.SpringId } c:
                _gameSpring = new GameSpring(
                    c.CenterOffset / 10000.0 * WheelHalfDegrees, c.PositiveCoefficient / 10000.0, c.PositiveSaturation / 10000.0);
                break;

            case FfbFreeEffect { EffectId: LogiForceTranslator.SpringId }:
                _gameSpring = default;
                break;

            case FfbSetCondition { EffectId: LogiForceTranslator.DamperId } c:
                _gameDamper = c.PositiveCoefficient / 10000.0;
                break;

            case FfbFreeEffect { EffectId: LogiForceTranslator.DamperId }:
                _gameDamper = 0;
                break;

            case FfbCreateEffect { EffectId: LogiForceTranslator.SpringId or LogiForceTranslator.DamperId }:
            case FfbSetEffect { EffectId: LogiForceTranslator.SpringId or LogiForceTranslator.DamperId }:
            case FfbOperate { EffectId: LogiForceTranslator.SpringId or LogiForceTranslator.DamperId }:
            case FfbCreateEffect { EffectId: LogiForceTranslator.ConstantId }:
            case FfbSetEffect { EffectId: LogiForceTranslator.ConstantId }:
            case FfbOperate { EffectId: LogiForceTranslator.ConstantId }:
                break;

            case FfbSetCondition { EffectId: >= LogiForceTranslator.FirstEffectId } c
                when _gameActive && _slots.TryGetValue(c.EffectId, out var slot) && slot.Parameters is not null:
                slot.Parameters = c;
                slot.Waiting = true;
                break;

            case FfbSetPeriodic { EffectId: >= LogiForceTranslator.FirstEffectId and < LogiForceTranslator.SideCollisionId } c
                when _gameActive && _slots.TryGetValue(c.EffectId, out var slot) && slot.Parameters is not null:
                slot.Parameters = c;
                slot.Waiting = true;
                break;

            default:
                HandleLocked(command);
                break;
        }
    });

    /// <summary>For <see cref="WheelMeasurement"/>: a constant force without any filter, positive pushes right.</summary>
    /// <returns>How long the transfer took in milliseconds.</returns>
    public double Push(double force)
    {
        var start = _clockMs();
        Guarded(Loc.T("measuring"), () =>
        {
            var command = new FfbSetConstant(MeasureEffectId, (int)Math.Round(Math.Clamp(force, -1, 1) * 10000));
            if (_slots.TryGetValue(MeasureEffectId, out var slot))
            {
                slot.Sent.Clear(); // always transfers, also the same value again
                _device.Send(PidReports.Constant(slot.Block, -command.Magnitude));
            }
            else
            {
                Play(MeasureEffectId, FfbEffectType.Constant, command);
            }
        });
        return _clockMs() - start;
    }

    /// <summary>Ends <see cref="Push"/>.</summary>
    public void StopPushing() => Guarded(Loc.T("measuring"), () => HandleLocked(new FfbFreeEffect(MeasureEffectId)));

    private void Tick(bool gameActive, int rpm)
    {
        if (gameActive != _gameActive)
        {
            _gameActive = gameActive;
            SwitchMotor();
            UpdateCentering();
            UpdateDamper();
            if (gameActive)
            {
                _steeringForce = 0;
                HandleLocked(new FfbFreeEffect(EndStopEffectId));
                Play(SteeringEffectId, FfbEffectType.Constant, new FfbSetConstant(SteeringEffectId, 0));
            }
            else
            {
                HandleLocked(new FfbFreeEffect(SteeringEffectId));
                _gameForce = 0;
                _gameSpring = default;
                _gameDamper = 0;
                _shakes.Reset();
                _shaper.Reset();
                if (_endStop != 0)
                {
                    PlayEndStop(wasOff: true);
                }
            }
        }

        if (!gameActive)
        {
            return;
        }

        var now = _clockMs();
        var shaped = _shaper.Step(_gameForce, _settings, now, _gameSpring, _gameDamper);
        var shake = _shakes.Force(now) * _settings.VibrationScale * (_settings.InvertForces ? -1 : 1);
        var force = _settings.Enabled ? Math.Clamp(shaped + shake, -1, 1) : 0;
        // The end of the rotation is always there, also with force feedback switched off, and wins over the game.
        var stop = _endStop / 10000.0;
        force = Math.Clamp(force * (1 - Math.Abs(stop)) + stop, -1, 1);
        var value = (int)Math.Round(force * 10000);
        if (now - _steeringSentMs >= SteeringIntervalMs
            && (Math.Abs(value - _steeringForce) >= SmallestStep || (value == 0 && _steeringForce != 0)))
        {
            _steeringForce = value;
            _steeringSentMs = now;
            HandleLocked(new FfbSetConstant(SteeringEffectId, (int)Math.Round(WheelResponse.Command(force) * 10000)));
            _sendMs = _clockMs() - now;
        }
        else if (now - _otherSentMs >= OtherIntervalMs && _slots.Values.FirstOrDefault(s => s.Waiting) is { } slot)
        {
            _otherSentMs = now;
            slot.Waiting = false;
            Sync(slot);
        }

        var model = _shaper.Model;
        Sampled?.Invoke(new ForceSample(
            now, _shaper.Degrees, _shaper.Speed, _gameForce, _steeringForce / 10000.0, _sendMs, _shaper.Reports,
            model.Rebuilt, model.Stiffness, model.DelayMs, stop, rpm, _shaper.Rolling, shake));
    }

    private void UpdateDamper()
    {
        var strength = _gameActive ? (int)(Math.Clamp(_settings.WheelDamping, 0, 1) * 10000) : 0;
        if (strength == 0)
        {
            HandleLocked(new FfbFreeEffect(DamperEffectId));
            return;
        }

        var condition = new FfbSetCondition(DamperEffectId, false, 0, strength, strength, 10000, 10000, 0);
        if (_slots.ContainsKey(DamperEffectId))
        {
            HandleLocked(condition);
        }
        else
        {
            Play(DamperEffectId, FfbEffectType.Damper, condition);
        }
    }

    /// <summary>Plays Xbox controller rumble as a vibration on the wheel.</summary>
    /// <param name="largeMotor">0 .. 255 (low frequency)</param>
    /// <param name="smallMotor">0 .. 255 (high frequency)</param>
    public void SetRumble(byte largeMotor, byte smallMotor) => Guarded(Loc.T("vibration"), () =>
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

    /// <summary>
    /// Removes this tool's effects from the wheel; effects of games stay. Everything after this is
    /// ignored: a late input report must not leave a new end stop pushing in the wheel.
    /// </summary>
    public void Close() => Guarded(Loc.T("cleaning up"), () =>
    {
        _closed = true;
        if (!_settings.Enabled)
        {
            _device.Send(PidReports.Control(FfbDeviceControl.EnableActuators));
        }

        foreach (var id in _slots.Keys.ToList())
        {
            HandleLocked(new FfbFreeEffect(id));
        }
    });

    private void Guarded(string what, Action action)
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            try
            {
                action();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
            {
                _log(Loc.F($"Force feedback ({what}) failed: {ex.Message}"));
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
        var strength = _gameActive ? (int)(Math.Clamp(_settings.GameCentering, 0, 1) * 10000)
            : _centering ? Math.Clamp(_settings.CenteringPercent, 0, 100) * 100
            : 0;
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
            _device.Send(PidReports.Control(
                _settings.Enabled ? FfbDeviceControl.EnableActuators : FfbDeviceControl.DisableActuators));
            _device.Send(PidReports.DeviceGain(255));
            _ready = true;
        }

        if (_device.CreateEffect(type) is { } block)
        {
            _slots[id] = new Slot(id, block, type);
        }
        else
        {
            _log(Loc.F($"No room left in the wheel for effect {type}."));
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
        // This tool's own forces are already in their final direction and strength.
        var own = slot.Id is EndStopEffectId or SteeringEffectId or DamperEffectId or MeasureEffectId;
        // Zero values, not only the command to switch the motor off: that one is not enough for this wheel.
        var on = _settings.Enabled || slot.Id is EndStopEffectId or SteeringEffectId or MeasureEffectId ? 1 : 0;
        var direction = (slot.Effect?.DirectionX ?? 1) * (_settings.InvertForces && !own ? -1 : 1) * on;
        if (slot.Id >= LogiForceTranslator.FirstEffectId
            && slot.Parameters is FfbSetPeriodic or FfbSetConstant { EffectId: LogiForceTranslator.SideCollisionId })
        {
            direction *= _settings.VibrationScale;
        }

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
                var scale = own || slot.Id == CenteringEffectId ? on
                    : on * (slot.Type == FfbEffectType.Spring ? _settings.SpringScale : _settings.DamperScale);
                Send(slot, PidReports.Condition(
                    block,
                    p.CenterOffset,
                    (int)Math.Round(p.PositiveCoefficient * scale),
                    (int)Math.Round(p.NegativeCoefficient * scale),
                    p.PositiveSaturation * on,
                    p.NegativeSaturation * on,
                    p.DeadBand));
                break;
        }

        if (slot.Envelope is { } e)
        {
            Send(slot, PidReports.Envelope(block, e.AttackLevel, e.FadeLevel, e.AttackTimeMs, e.FadeTimeMs));
        }

        if (slot.Effect is { } effect)
        {
            var gain = own
                ? effect.Gain
                : effect.Gain * Math.Clamp(_settings.Strength, 0, 1) * _gameGain;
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

    private sealed class Slot(int id, byte block, FfbEffectType type)
    {
        public int Id { get; } = id;

        public byte Block { get; } = block;

        public FfbEffectType Type { get; } = type;

        public FfbSetEffect? Effect { get; set; }

        /// <summary>The type-specific parameters (constant, ramp, periodic or condition).</summary>
        public FfbCommand? Parameters { get; set; }

        public FfbSetEnvelope? Envelope { get; set; }

        /// <summary>Has new parameters that were not sent yet.</summary>
        public bool Waiting { get; set; }

        /// <summary>Last report sent per report id.</summary>
        public Dictionary<byte, byte[]> Sent { get; } = [];
    }
}
