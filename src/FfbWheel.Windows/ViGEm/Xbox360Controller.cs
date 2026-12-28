using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.Input;
using FfbWheel.Output;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace FfbWheel.Windows.ViGEm;

/// <summary>
/// Virtual Xbox 360 controller via ViGEmBus, for games that only accept gamepads
/// (e.g. Need for Speed Payback with a wheel it does not know). Steering goes to the
/// left stick, gas and brake to the triggers. Games' rumble is played on the wheel.
/// </summary>
public sealed class Xbox360Controller : IVirtualController
{
    private readonly Func<OutputSettings> _settings;
    private readonly Func<InputSettings> _input;
    private ViGEmClient? _client;
    private IXbox360Controller? _pad;

    public Xbox360Controller(Func<OutputSettings> settings, Func<InputSettings> input)
    {
        _settings = settings;
        _input = input;
    }

    public string Name => "Xbox-360-Controller";

    public event Action<FfbCommand>? ForceFeedback
    {
        add { }
        remove { }
    }

    public event Action<byte, byte>? Rumble;

    public void Connect()
    {
        try
        {
            _client = new ViGEmClient();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"ViGEmBus-Treiber nicht gefunden oder nicht erreichbar ({ex.GetType().Name}). " +
                "Bitte ViGEmBus installieren.", ex);
        }

        _pad = _client.CreateXbox360Controller();
        _pad.AutoSubmitReport = false;
        _pad.FeedbackReceived += OnFeedback;
        _pad.Connect();
    }

    public int? EndStopDegrees => _input().GamepadSteeringDegrees;

    public void Update(ControllerState state)
    {
        var pad = _pad;
        if (pad is null)
        {
            return;
        }

        var settings = _settings();

        var input = _input();
        var steering = SteeringRange.Scale(state.Steering, input.WheelDegrees, input.GamepadSteeringDegrees);
        pad.SetAxisValue(Xbox360Axis.LeftThumbX, (short)Math.Round(steering * 32767));
        pad.SetSliderValue(Xbox360Slider.RightTrigger, (byte)Math.Round(state.Gas * 255));
        pad.SetSliderValue(Xbox360Slider.LeftTrigger, (byte)Math.Round(state.Brake * 255));

        var pressed = new HashSet<XboxButton>();
        for (var i = 0; i < settings.XboxButtonMap.Length; i++)
        {
            if (state.IsPressed(i))
            {
                pressed.Add(settings.XboxButtonMap[i]);
            }
        }

        if (settings.XboxHatAsDPad && state.Hat >= 0)
        {
            // 0 = up, clockwise in 45° steps
            if (state.Hat is 7 or 0 or 1) pressed.Add(XboxButton.DPadUp);
            if (state.Hat is 1 or 2 or 3) pressed.Add(XboxButton.DPadRight);
            if (state.Hat is 3 or 4 or 5) pressed.Add(XboxButton.DPadDown);
            if (state.Hat is 5 or 6 or 7) pressed.Add(XboxButton.DPadLeft);
        }

        foreach (var (button, target) in Buttons)
        {
            pad.SetButtonState(target, pressed.Contains(button));
        }

        pad.SubmitReport();
    }

    public void Dispose()
    {
        var pad = _pad;
        _pad = null;
        if (pad is not null)
        {
            pad.FeedbackReceived -= OnFeedback;
            try
            {
                pad.Disconnect();
            }
            catch (Exception)
            {
                // Bus already gone.
            }
        }

        _client?.Dispose();
        _client = null;
    }

    private void OnFeedback(object? sender, Xbox360FeedbackReceivedEventArgs e) =>
        Rumble?.Invoke(e.LargeMotor, e.SmallMotor);

    private static readonly (XboxButton Button, Xbox360Button Target)[] Buttons =
    [
        (XboxButton.A, Xbox360Button.A),
        (XboxButton.B, Xbox360Button.B),
        (XboxButton.X, Xbox360Button.X),
        (XboxButton.Y, Xbox360Button.Y),
        (XboxButton.LeftShoulder, Xbox360Button.LeftShoulder),
        (XboxButton.RightShoulder, Xbox360Button.RightShoulder),
        (XboxButton.Back, Xbox360Button.Back),
        (XboxButton.Start, Xbox360Button.Start),
        (XboxButton.LeftThumb, Xbox360Button.LeftThumb),
        (XboxButton.RightThumb, Xbox360Button.RightThumb),
        (XboxButton.Guide, Xbox360Button.Guide),
        (XboxButton.DPadUp, Xbox360Button.Up),
        (XboxButton.DPadDown, Xbox360Button.Down),
        (XboxButton.DPadLeft, Xbox360Button.Left),
        (XboxButton.DPadRight, Xbox360Button.Right),
    ];
}
