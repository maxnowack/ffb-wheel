namespace FfbWheel.Ffb;

/// <summary>Effect types as DirectInput / USB PID define them.</summary>
public enum FfbEffectType
{
    None = 0,
    Constant = 1,
    Ramp = 2,
    Square = 3,
    Sine = 4,
    Triangle = 5,
    SawtoothUp = 6,
    SawtoothDown = 7,
    Spring = 8,
    Damper = 9,
    Inertia = 10,
    Friction = 11,
    Custom = 12,
}

public enum FfbEffectOperation
{
    Start = 1,
    StartSolo = 2,
    Stop = 3,
}

public enum FfbDeviceControl
{
    EnableActuators = 1,
    DisableActuators = 2,
    StopAll = 3,
    Reset = 4,
    Pause = 5,
    Continue = 6,
}

/// <summary>
/// Force feedback commands in DirectInput terms, independent of where they come from
/// (Logitech bridge, Xbox rumble, test buttons). Value ranges follow DirectInput: magnitudes
/// -10000 .. 10000, times in milliseconds.
/// </summary>
public abstract record FfbCommand;

/// <summary>A game created an effect slot.</summary>
public sealed record FfbCreateEffect(int EffectId, FfbEffectType Type) : FfbCommand;

/// <summary>General effect parameters ("Set Effect Report").</summary>
/// <param name="DurationMs">Length, <c>null</c> = infinite.</param>
/// <param name="Gain">Per-effect strength, 0 .. 255.</param>
/// <param name="DirectionX">
/// How much of the force points along the steering axis, -1 .. 1
/// (already derived from polar or cartesian direction).
/// </param>
public sealed record FfbSetEffect(
    int EffectId,
    FfbEffectType Type,
    int? DurationMs,
    int StartDelayMs,
    byte Gain,
    double DirectionX) : FfbCommand;

public sealed record FfbSetConstant(int EffectId, int Magnitude) : FfbCommand;

public sealed record FfbSetRamp(int EffectId, int Start, int End) : FfbCommand;

/// <param name="Magnitude">0 .. 10000</param>
/// <param name="Offset">-10000 .. 10000</param>
/// <param name="PhaseHundredthsDeg">0 .. 35999</param>
/// <param name="PeriodMs">Length of one cycle.</param>
public sealed record FfbSetPeriodic(
    int EffectId, int Magnitude, int Offset, int PhaseHundredthsDeg, int PeriodMs) : FfbCommand;

/// <param name="IsY">Condition for the second axis (ignored by a wheel, but kept).</param>
/// <param name="CenterOffset">-10000 .. 10000</param>
/// <param name="PositiveCoefficient">-10000 .. 10000</param>
/// <param name="NegativeCoefficient">-10000 .. 10000</param>
/// <param name="PositiveSaturation">0 .. 10000</param>
/// <param name="NegativeSaturation">0 .. 10000</param>
/// <param name="DeadBand">0 .. 10000</param>
public sealed record FfbSetCondition(
    int EffectId,
    bool IsY,
    int CenterOffset,
    int PositiveCoefficient,
    int NegativeCoefficient,
    int PositiveSaturation,
    int NegativeSaturation,
    int DeadBand) : FfbCommand;

/// <param name="AttackLevel">0 .. 10000</param>
/// <param name="FadeLevel">0 .. 10000</param>
public sealed record FfbSetEnvelope(
    int EffectId, int AttackLevel, int FadeLevel, int AttackTimeMs, int FadeTimeMs) : FfbCommand;

/// <param name="LoopCount">How often to play; 0 or 255 = until stopped.</param>
public sealed record FfbOperate(int EffectId, FfbEffectOperation Operation, int LoopCount) : FfbCommand;

public sealed record FfbFreeEffect(int EffectId) : FfbCommand;

/// <summary>Sent every few milliseconds to play the shaped steering force of a game.</summary>
/// <param name="Rpm">Engine speed as the game shows it on the wheel's lights, 0 if unknown.</param>
public sealed record FfbTick(bool GameActive, int Rpm = 0) : FfbCommand;

public sealed record FfbControl(FfbDeviceControl Control) : FfbCommand;

/// <param name="Gain">0 .. 255</param>
public sealed record FfbSetDeviceGain(byte Gain) : FfbCommand;
