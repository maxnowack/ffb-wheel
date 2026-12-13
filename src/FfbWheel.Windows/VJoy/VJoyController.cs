using FfbWheel.Ffb;
using FfbWheel.Input;
using FfbWheel.Output;

namespace FfbWheel.Windows.VJoy;

/// <summary>
/// Virtual DirectInput wheel via vJoy. Games see a joystick with steering, pedal axes,
/// buttons and a hat switch, and can send force feedback to it, which is forwarded
/// to the real wheel.
///
/// The vJoy device must be configured with "Configure vJoy": axes X, Y and Z,
/// 12 buttons, 1 POV hat and force feedback with all effects enabled.
/// </summary>
public sealed class VJoyController : IVirtualController
{
    // vJoy's polar direction covers 0 .. 0x7FFF for a full circle.
    private const int PolarFullCircle = 0x8000;

    private readonly Func<uint> _deviceId;
    private readonly Func<bool> _registerAsWheel;
    private readonly Action<string> _log;
    private VJoyNative.FfbCallback? _callback; // must stay referenced while registered
    private uint _id;
    private bool _connected;
    private bool _continuousPov;
    private int _buttonCount;
    private (int Min, int Max) _x;
    private (int Min, int Max) _y;
    private (int Min, int Max) _z;
    private ControllerState? _last;

    /// <param name="deviceId">Returns the configured vJoy device number (read on each connect).</param>
    /// <param name="registerAsWheel">Whether DirectInput should list vJoy as a driving wheel.</param>
    public VJoyController(Func<uint> deviceId, Func<bool>? registerAsWheel = null, Action<string>? log = null)
    {
        _deviceId = deviceId;
        _registerAsWheel = registerAsWheel ?? (() => true);
        _log = log ?? (_ => { });
    }

    public string Name => $"vJoy-Lenkrad {_deviceId()}";

    public event Action<FfbCommand>? ForceFeedback;

    public event Action<byte, byte>? Rumble
    {
        add { }
        remove { }
    }

    public void Connect()
    {
        bool enabled;
        try
        {
            enabled = VJoyNative.vJoyEnabled();
        }
        catch (DllNotFoundException)
        {
            throw new InvalidOperationException(
                "vJoy ist nicht installiert (vJoyInterface.dll fehlt). Bitte vJoy 2.2.2 installieren.");
        }

        if (!enabled)
        {
            throw new InvalidOperationException("vJoy ist installiert, aber deaktiviert.");
        }

        _id = _deviceId();
        var status = VJoyNative.GetVJDStatus(_id);
        switch (status)
        {
            case VJoyNative.DeviceStatus.Missing:
                throw new InvalidOperationException(
                    $"vJoy-Gerät {_id} existiert nicht. Mit \"Configure vJoy\" anlegen (siehe Anleitung).");
            case VJoyNative.DeviceStatus.Busy:
                throw new InvalidOperationException($"vJoy-Gerät {_id} wird von einem anderen Programm benutzt.");
        }

        if (!VJoyNative.AcquireVJD(_id))
        {
            throw new InvalidOperationException($"vJoy-Gerät {_id} konnte nicht übernommen werden.");
        }

        _x = Range(VJoyNative.UsageX);
        _y = Range(VJoyNative.UsageY);
        _z = Range(VJoyNative.UsageZ);
        _buttonCount = VJoyNative.GetVJDButtonNumber(_id);
        _continuousPov = VJoyNative.GetVJDContPovNumber(_id) > 0;
        VJoyNative.ResetVJD(_id);
        ApplyWheelRegistration();

        if (!VJoyNative.GetVJDAxisExist(_id, VJoyNative.UsageX))
        {
            _log($"vJoy-Gerät {_id} hat keine X-Achse – Lenkung wird nicht übertragen.");
        }

        if (VJoyNative.IsDeviceFfb(_id))
        {
            _callback ??= OnFfbPacket;
            VJoyNative.FfbRegisterGenCB(_callback, IntPtr.Zero);
        }
        else
        {
            _log($"Force Feedback ist für vJoy-Gerät {_id} nicht aktiviert (\"Configure vJoy\" → Enable Effects).");
        }

        _last = null;
        _connected = true;
    }

    public void Update(ControllerState state)
    {
        if (!_connected)
        {
            return;
        }

        var last = _last;
        _last = state;

        if (last is null || last.Steering != state.Steering)
        {
            VJoyNative.SetAxis(Scale(state.Steering, _x), _id, VJoyNative.UsageX);
        }

        if (state.PedalMode == PedalMode.Combined)
        {
            if (last is null || last.CombinedPedals != state.CombinedPedals || last.PedalMode != state.PedalMode)
            {
                VJoyNative.SetAxis(Scale(state.CombinedPedals, _y), _id, VJoyNative.UsageY);
                VJoyNative.SetAxis(Scale(0, _z), _id, VJoyNative.UsageZ);
            }
        }
        else
        {
            if (last is null || last.Gas != state.Gas || last.PedalMode != state.PedalMode)
            {
                VJoyNative.SetAxis(ScaleUnsigned(state.Gas, _y), _id, VJoyNative.UsageY);
            }

            if (last is null || last.Brake != state.Brake || last.PedalMode != state.PedalMode)
            {
                VJoyNative.SetAxis(ScaleUnsigned(state.Brake, _z), _id, VJoyNative.UsageZ);
            }
        }

        if (last is null || last.Buttons != state.Buttons)
        {
            for (var i = 0; i < Math.Min(_buttonCount, 32); i++)
            {
                var pressed = state.IsPressed(i);
                if (last is null || last.IsPressed(i) != pressed)
                {
                    VJoyNative.SetBtn(pressed, _id, (byte)(i + 1));
                }
            }
        }

        if (last is null || last.Hat != state.Hat)
        {
            if (_continuousPov)
            {
                VJoyNative.SetContPov(state.Hat < 0 ? uint.MaxValue : (uint)(state.Hat * 4500), _id, 1);
            }
            else
            {
                // Discrete hats only know four directions; diagonals snap clockwise-before.
                VJoyNative.SetDiscPov(state.Hat < 0 ? -1 : state.Hat / 2, _id, 1);
            }
        }
    }

    public void Dispose()
    {
        if (!_connected)
        {
            return;
        }

        _connected = false;
        try
        {
            VJoyNative.ResetVJD(_id);
            VJoyNative.RelinquishVJD(_id);
        }
        catch (Exception)
        {
            // Shutting down anyway.
        }
    }

    private void ApplyWheelRegistration()
    {
        try
        {
            if (!_registerAsWheel())
            {
                VJoyWheelRegistration.UnregisterForCurrentUser();
            }
            else if (VJoyWheelRegistration.RegisterForCurrentUser(_buttonCount))
            {
                _log("vJoy ist jetzt als Lenkrad angemeldet. Wirksam nach Neustart von Windows " +
                     "(oder vJoy in \"Configure vJoy\" kurz deaktivieren und wieder aktivieren).");
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _log($"Anmeldung als Lenkrad nicht möglich: {ex.Message}");
        }
    }

    private (int Min, int Max) Range(uint axis)
    {
        var min = VJoyNative.GetVJDAxisMin(_id, axis, out var a) ? a : 0;
        var max = VJoyNative.GetVJDAxisMax(_id, axis, out var b) ? b : 0x7FFF;
        return (min, max);
    }

    private static int Scale(double value, (int Min, int Max) range) =>
        (int)Math.Round(range.Min + (Math.Clamp(value, -1, 1) + 1) / 2 * (range.Max - range.Min));

    private static int ScaleUnsigned(double value, (int Min, int Max) range) =>
        (int)Math.Round(range.Min + Math.Clamp(value, 0, 1) * (range.Max - range.Min));

    private void OnFfbPacket(IntPtr packet, IntPtr userData)
    {
        try
        {
            if (!_connected
                || VJoyNative.Ffb_h_DeviceID(packet, out var deviceId) != VJoyNative.Success
                || deviceId != _id
                || VJoyNative.Ffb_h_Type(packet, out var type) != VJoyNative.Success)
            {
                return;
            }

            if (Translate(packet, type) is { } command)
            {
                ForceFeedback?.Invoke(command);
            }
        }
        catch (Exception ex)
        {
            // Never let an exception escape into vJoy's native thread.
            _log($"vJoy-FFB-Paket konnte nicht gelesen werden: {ex.Message}");
        }
    }

    private static FfbCommand? Translate(IntPtr packet, uint type)
    {
        int EffectId() => VJoyNative.Ffb_h_EffectBlockIndex(packet, out var id) == VJoyNative.Success ? (int)id : 0;

        switch (type)
        {
            case VJoyNative.PacketCreateNewEffect:
                return VJoyNative.Ffb_h_CreateNewEffect(packet, out var newType, out var newId) == VJoyNative.Success
                    ? new FfbCreateEffect((int)newId, (FfbEffectType)newType)
                    : null;

            case VJoyNative.PacketEffectReport:
                if (VJoyNative.Ffb_h_Eff_Report(packet, out var report) != VJoyNative.Success)
                {
                    return null;
                }

                return new FfbSetEffect(
                    report.EffectBlockIndex,
                    (FfbEffectType)report.EffectType,
                    report.Duration is 0xFFFF or 0 ? null : report.Duration,
                    report.StartDelay == 0xFFFF ? 0 : report.StartDelay,
                    report.Gain,
                    FfbDirection.SteeringFactor(
                        report.Polar != 0,
                        report.Direction,
                        report.DirX,
                        report.DirY,
                        report.AxesEnabledDirection,
                        PolarFullCircle));

            case VJoyNative.PacketConstant:
                return VJoyNative.Ffb_h_Eff_Constant(packet, out var constant) == VJoyNative.Success
                    ? new FfbSetConstant(constant.EffectBlockIndex, constant.Magnitude)
                    : null;

            case VJoyNative.PacketRamp:
                return VJoyNative.Ffb_h_Eff_Ramp(packet, out var ramp) == VJoyNative.Success
                    ? new FfbSetRamp(ramp.EffectBlockIndex, ramp.Start, ramp.End)
                    : null;

            case VJoyNative.PacketPeriodic:
                return VJoyNative.Ffb_h_Eff_Period(packet, out var periodic) == VJoyNative.Success
                    ? new FfbSetPeriodic(
                        periodic.EffectBlockIndex,
                        (int)periodic.Magnitude,
                        periodic.Offset,
                        (int)periodic.Phase,
                        (int)periodic.Period)
                    : null;

            case VJoyNative.PacketCondition:
                return VJoyNative.Ffb_h_Eff_Cond(packet, out var condition) == VJoyNative.Success
                    ? new FfbSetCondition(
                        condition.EffectBlockIndex,
                        condition.IsY != 0,
                        condition.CenterPointOffset,
                        condition.PosCoeff,
                        condition.NegCoeff,
                        (int)condition.PosSatur,
                        (int)condition.NegSatur,
                        condition.DeadBand)
                    : null;

            case VJoyNative.PacketEnvelope:
                return VJoyNative.Ffb_h_Eff_Envlp(packet, out var envelope) == VJoyNative.Success
                    ? new FfbSetEnvelope(
                        envelope.EffectBlockIndex,
                        (int)envelope.AttackLevel,
                        (int)envelope.FadeLevel,
                        (int)Math.Min(envelope.AttackTime, int.MaxValue),
                        (int)Math.Min(envelope.FadeTime, int.MaxValue))
                    : null;

            case VJoyNative.PacketEffectOperation:
                return VJoyNative.Ffb_h_EffOp(packet, out var operation) == VJoyNative.Success
                    ? new FfbOperate(operation.EffectBlockIndex, (FfbEffectOperation)operation.Operation, operation.LoopCount)
                    : null;

            case VJoyNative.PacketBlockFree:
                var freeId = EffectId();
                return freeId > 0 ? new FfbFreeEffect(freeId) : null;

            case VJoyNative.PacketDeviceControl:
                return VJoyNative.Ffb_h_DevCtrl(packet, out var control) == VJoyNative.Success
                    ? new FfbControl((FfbDeviceControl)control)
                    : null;

            case VJoyNative.PacketDeviceGain:
                return VJoyNative.Ffb_h_DevGain(packet, out var gain) == VJoyNative.Success
                    ? new FfbSetDeviceGain(gain)
                    : null;

            default:
                return null;
        }
    }
}
