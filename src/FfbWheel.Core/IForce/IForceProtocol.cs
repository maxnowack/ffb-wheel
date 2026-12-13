namespace FfbWheel.IForce;

/// <summary>
/// Builders for I-Force 2.0 command packets.
///
/// The protocol was never published by Immersion. Everything here follows the
/// community documentation and the Linux <c>iforce</c> driver, which supports the
/// Guillemot Force Feedback Racing Wheel (USB 06F8:0004):
/// https://www.kernel.org/doc/html/latest/input/devices/iforce-protocol.html
///
/// Multi-byte values inside packets are little-endian.
/// </summary>
public static class IForceProtocol
{
    // Opcodes (host -> device)
    public const byte OpEffect = 0x01;
    public const byte OpEnvelope = 0x02;
    public const byte OpMagnitude = 0x03;
    public const byte OpPeriod = 0x04;
    public const byte OpCondition = 0x05;
    public const byte OpSetControl = 0x40;
    public const byte OpPlay = 0x41;
    public const byte OpEffectState = 0x42;
    public const byte OpGain = 0x43;

    // Opcodes (device -> host)
    public const byte InJoystickReport = 0x01;
    public const byte InStatusReport = 0x02;
    public const byte InWheelReport = 0x03;

    // Query ids, sent as vendor control requests over USB
    public const byte QueryOpen = (byte)'O';
    public const byte QueryClose = (byte)'C';
    public const byte QueryManufacturer = (byte)'M';
    public const byte QueryProduct = (byte)'P';
    public const byte QueryMemorySize = (byte)'B';
    public const byte QueryEffectCount = (byte)'N';
    public const byte QueryEffectSupport = (byte)'E';
    public const byte QueryFirmwareVersion = (byte)'V';

    // Memory needed per parameter block (bytes)
    public const int MagnitudeBlockSize = 0x02;
    public const int PeriodBlockSize = 0x0C;
    public const int EnvelopeBlockSize = 0x0E;
    public const int ConditionBlockSize = 0x08;

    /// <summary>"No parameter block" address.</summary>
    public const ushort NoAddress = 0xFFFF;

    /// <summary>Duration value that the device treats as "play forever".</summary>
    public const ushort InfiniteDuration = 0;

    /// <summary>Highest gain value (100 %). 0x80 is avoided like in the Linux driver.</summary>
    public const byte MaxGain = 0x7F;

    // Axis selection byte (upper nibble) for the effect core
    public const byte AxesDirectional = 0x20;
    public const byte AxesXAndY = 0xC0;

    // Bits for OpEffectState
    public const byte StateStopAll = 0x01;
    public const byte StateEnable = 0x04;
    public const byte StatePause = 0x08;

    // Indices for OpSetControl
    public const byte ControlDeadZone = 0x00;
    public const byte ControlIgnoreDeadman = 0x01;
    public const byte ControlWatchdog = 0x02;
    public const byte ControlSpringStrength = 0x03;
    public const byte ControlSpringEnable = 0x04;
    public const byte ControlAxisSaturation = 0x05;

    /// <summary>
    /// The core of an effect: what kind of force, how long, and where its
    /// parameter blocks live in device memory.
    /// </summary>
    public static IForcePacket Effect(
        byte channel,
        IForceWaveform waveform,
        byte axes,
        ushort durationMs,
        byte direction,
        ushort triggerIntervalMs,
        ushort modifier1Address,
        ushort modifier2Address,
        ushort delayMs,
        byte triggerButton = 0)
    {
        var data = new byte[14];
        data[0] = channel;
        data[1] = (byte)waveform;
        data[2] = (byte)(axes | (triggerButton & 0x0F));
        WriteUInt16(data, 3, durationMs);
        data[5] = direction;
        WriteUInt16(data, 6, triggerIntervalMs);
        WriteUInt16(data, 8, modifier1Address);
        WriteUInt16(data, 10, modifier2Address);
        WriteUInt16(data, 12, delayMs);
        return new IForcePacket(OpEffect, data, $"effect:{channel}");
    }

    /// <summary>Attack and fade parameters.</summary>
    public static IForcePacket Envelope(
        ushort address, ushort attackMs, sbyte attackLevel, ushort fadeMs, sbyte fadeLevel)
    {
        var data = new byte[8];
        WriteUInt16(data, 0, address);
        WriteUInt16(data, 2, attackMs);
        data[4] = (byte)attackLevel;
        WriteUInt16(data, 5, fadeMs);
        data[7] = (byte)fadeLevel;
        return new IForcePacket(OpEnvelope, data, $"mod:{address}");
    }

    /// <summary>Level of a constant force.</summary>
    public static IForcePacket Magnitude(ushort address, sbyte level)
    {
        var data = new byte[3];
        WriteUInt16(data, 0, address);
        data[2] = (byte)level;
        return new IForcePacket(OpMagnitude, data, $"mod:{address}");
    }

    /// <summary>Parameters of a periodic force (square, sine, ...).</summary>
    /// <param name="phase">0x00 = 0°, 0x40 = 90°, 0x80 = 180°, 0xC0 = 270°.</param>
    public static IForcePacket Period(
        ushort address, sbyte magnitude, sbyte offset, byte phase, ushort periodMs)
    {
        var data = new byte[7];
        WriteUInt16(data, 0, address);
        data[2] = (byte)magnitude;
        data[3] = (byte)offset;
        data[4] = phase;
        WriteUInt16(data, 5, periodMs);
        return new IForcePacket(OpPeriod, data, $"mod:{address}");
    }

    /// <summary>
    /// Parameters of a spring/damper style ("interactive") force for one axis.
    /// </summary>
    /// <param name="positiveCoefficient">-100 .. 100</param>
    /// <param name="negativeCoefficient">-100 .. 100</param>
    /// <param name="center">-500 .. 500</param>
    /// <param name="deadBand">0 .. 1000</param>
    /// <param name="positiveSaturation">0 .. 100</param>
    /// <param name="negativeSaturation">0 .. 100</param>
    public static IForcePacket Condition(
        ushort address,
        sbyte positiveCoefficient,
        sbyte negativeCoefficient,
        short center,
        ushort deadBand,
        byte positiveSaturation,
        byte negativeSaturation)
    {
        var data = new byte[10];
        WriteUInt16(data, 0, address);
        data[2] = (byte)positiveCoefficient;
        data[3] = (byte)negativeCoefficient;
        WriteUInt16(data, 4, (ushort)center);
        WriteUInt16(data, 6, deadBand);
        data[8] = positiveSaturation;
        data[9] = negativeSaturation;
        return new IForcePacket(OpCondition, data, $"mod:{address}");
    }

    /// <summary>Starts an effect once.</summary>
    public static IForcePacket Start(byte channel) =>
        new(OpPlay, [channel, 0x01, 0x01], $"play:{channel}");

    /// <summary>Starts an effect and repeats it <paramref name="count"/> times.</summary>
    public static IForcePacket StartRepeated(byte channel, byte count) =>
        count <= 1
            ? Start(channel)
            : new(OpPlay, [channel, 0x41, count], $"play:{channel}");

    /// <summary>Stops an effect.</summary>
    public static IForcePacket Stop(byte channel) =>
        new(OpPlay, [channel, 0x00, 0x00], $"play:{channel}");

    /// <summary>Enables, pauses or stops force feedback as a whole.</summary>
    public static IForcePacket EffectState(byte stateBits) =>
        new(OpEffectState, [stateBits], "state");

    /// <summary>Overall strength of all forces (0 .. <see cref="MaxGain"/>).</summary>
    public static IForcePacket Gain(byte gain) =>
        new(OpGain, [Math.Min(gain, MaxGain)], "gain");

    /// <summary>Device dependent setting, see the Control* constants.</summary>
    public static IForcePacket SetControl(byte index, byte value) =>
        new(OpSetControl, [index, value], $"control:{index}");

    /// <summary>
    /// The wheel's built-in centering spring. 0 turns it off.
    /// </summary>
    public static IEnumerable<IForcePacket> AutoCenter(int percent)
    {
        var strength = (byte)Math.Clamp(percent, 0, 100);
        yield return SetControl(ControlSpringStrength, strength);
        yield return SetControl(ControlSpringEnable, strength > 0 ? (byte)1 : (byte)0);
    }

    private static void WriteUInt16(byte[] buffer, int offset, ushort value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)(value >> 8);
    }
}

/// <summary>The kinds of force an I-Force device can play.</summary>
public enum IForceWaveform : byte
{
    Constant = 0x00,
    Square = 0x20,
    Triangle = 0x21,
    Sine = 0x22,
    SawtoothUp = 0x23,
    SawtoothDown = 0x24,
    Spring = 0x40,

    /// <summary>Force depends on speed (damper/friction) or acceleration (inertia).</summary>
    Damper = 0x41,
}
