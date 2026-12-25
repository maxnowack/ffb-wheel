using System.Buffers.Binary;
using FfbWheel.Ffb;

namespace FfbWheel.Wheel;

/// <summary>
/// The force feedback reports of the FR-TEC FR-Force, as its HID descriptor defines them. They follow
/// the USB "Physical Interface Device" (PID) class, the standard behind DirectInput force feedback.
/// Magnitudes are -10000 .. 10000, times in milliseconds.
/// </summary>
public static class PidReports
{
    public const byte SetEffectId = 1;
    public const byte EnvelopeId = 2;
    public const byte ConditionId = 3;
    public const byte PeriodicId = 4;
    public const byte ConstantId = 5;
    public const byte RampId = 6;
    public const byte OperationId = 10;
    public const byte BlockFreeId = 11;
    public const byte ControlId = 12;
    public const byte DeviceGainId = 13;

    public const byte CreateEffectFeature = 5;
    public const byte BlockLoadFeature = 6;
    public const byte PoolFeature = 7;

    /// <summary>90° in units of 360°/255: along the steering axis.</summary>
    private const byte SteeringDirection = 0x40;

    private const ushort Infinite = 0xFFFF;

    /// <param name="durationMs">Null plays until stopped.</param>
    public static byte[] SetEffect(byte block, FfbEffectType type, int? durationMs, byte gain)
    {
        var r = new byte[18];
        r[0] = SetEffectId;
        r[1] = block;
        r[2] = (byte)type; // the wheel numbers its effect types like FfbEffectType
        Put(r, 3, durationMs is { } ms ? (ushort)Math.Clamp(ms, 1, 32767) : Infinite);
        r[9] = gain;
        r[10] = 0xFF; // no trigger button
        r[11] = 0x04; // use the direction below
        r[12] = SteeringDirection;
        return r;
    }

    public static byte[] Envelope(byte block, int attackLevel, int fadeLevel, int attackMs, int fadeMs)
    {
        var r = new byte[14];
        r[0] = EnvelopeId;
        r[1] = block;
        Put(r, 2, (ushort)Math.Clamp(attackLevel, 0, 10000));
        Put(r, 4, (ushort)Math.Clamp(fadeLevel, 0, 10000));
        BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(6), Math.Clamp(attackMs, 0, 32767));
        BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(10), Math.Clamp(fadeMs, 0, 32767));
        return r;
    }

    public static byte[] Condition(
        byte block, int center, int positive, int negative, int positiveSaturation, int negativeSaturation, int deadBand)
    {
        var r = new byte[15];
        r[0] = ConditionId;
        r[1] = block; // r[2] = 0: first (steering) axis
        PutSigned(r, 3, center);
        PutSigned(r, 5, positive);
        PutSigned(r, 7, negative);
        Put(r, 9, (ushort)Math.Clamp(positiveSaturation, 0, 10000));
        Put(r, 11, (ushort)Math.Clamp(negativeSaturation, 0, 10000));
        Put(r, 13, (ushort)Math.Clamp(deadBand, 0, 10000));
        return r;
    }

    public static byte[] Periodic(byte block, int magnitude, int offset, int phase, int periodMs)
    {
        var r = new byte[12];
        r[0] = PeriodicId;
        r[1] = block;
        Put(r, 2, (ushort)Math.Clamp(magnitude, 0, 10000));
        PutSigned(r, 4, offset);
        Put(r, 6, (ushort)Math.Clamp(phase, 0, 35999));
        BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(8), Math.Clamp(periodMs, 1, 32767));
        return r;
    }

    public static byte[] Constant(byte block, int magnitude)
    {
        var r = new byte[4];
        r[0] = ConstantId;
        r[1] = block;
        PutSigned(r, 2, magnitude);
        return r;
    }

    public static byte[] Ramp(byte block, int start, int end)
    {
        var r = new byte[6];
        r[0] = RampId;
        r[1] = block;
        PutSigned(r, 2, start);
        PutSigned(r, 4, end);
        return r;
    }

    /// <param name="loopCount">How often to play, 255 = until stopped.</param>
    public static byte[] Operate(byte block, FfbEffectOperation operation, byte loopCount) =>
        [OperationId, block, (byte)operation, loopCount];

    public static byte[] FreeBlock(byte block) => [BlockFreeId, block];

    public static byte[] Control(FfbDeviceControl control) => [ControlId, (byte)control];

    public static byte[] DeviceGain(byte gain) => [DeviceGainId, gain];

    /// <summary>Feature report asking the wheel to reserve an effect block.</summary>
    public static byte[] CreateEffect(FfbEffectType type) => [CreateEffectFeature, (byte)type, 0, 0];

    private static void Put(byte[] report, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(offset), value);

    private static void PutSigned(byte[] report, int offset, int value) =>
        BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(offset), (short)Math.Clamp(value, -10000, 10000));
}
