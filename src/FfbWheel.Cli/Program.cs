using System.Globalization;
using FfbWheel;
using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.Input;
using FfbWheel.Logi;
using FfbWheel.Wheel;

// Diagnostics for the wheel. Runs on Windows and macOS.

var arguments = args.ToList();
var vendorId = TakeHexOption(arguments, "--vid") ?? HidWheelTransport.DefaultVendorId;
var productId = TakeHexOption(arguments, "--pid") ?? HidWheelTransport.DefaultProductId;
var command = arguments.FirstOrDefault()?.ToLowerInvariant() ?? "help";

try
{
    return command switch
    {
        "list" => List(),
        "info" => Info(),
        "monitor" => Monitor(),
        "learn" => Learn(arguments.Skip(1).FirstOrDefault() ?? "buttons.json"),
        "ffb" => ForceTest(arguments.Skip(1).ToArray()),
        "scan-game" => ScanGame(arguments.Skip(1).FirstOrDefault()),
        _ => Help(),
    };
}
catch (DllNotFoundException)
{
    Console.Error.WriteLine(
        "libusb was not found. macOS: 'brew install libusb'. Windows: libusb-1.0.dll has to be next to the program.");
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine(Loc.F($"Error: {ex.Message}"));
    return 1;
}

int ScanGame(string? folder)
{
    if (folder is null || !Directory.Exists(folder))
    {
        Console.Error.WriteLine(Loc.T("Please give the installation folder of the game, e.g.:"));
        Console.Error.WriteLine("  ffbwheel-cli scan-game \"C:\\Program Files\\EA Games\\Need for Speed Payback\"");
        return 1;
    }

    Console.WriteLine(Loc.F($"Searching {folder} ..."));
    var result = GameScanner.Scan(folder);
    foreach (var file in result.Files)
    {
        Console.WriteLine($"  {Path.GetRelativePath(folder, file.Path)}");
        var interesting = file.Imports
            .Where(i => i.StartsWith("logi", StringComparison.OrdinalIgnoreCase)
                        || i.StartsWith("dinput", StringComparison.OrdinalIgnoreCase)
                        || i.StartsWith("xinput", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (interesting.Count > 0)
        {
            Console.WriteLine(Loc.F($"    loads: {string.Join(", ", interesting)}"));
        }

        if (file.Markers.Count > 0)
        {
            Console.WriteLine(Loc.F($"    contains: {string.Join(", ", file.Markers)}"));
        }
    }

    var programs = result.Files
        .Where(f => f.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        .Select(f => (f.Path, Bits: GameScanner.Is64Bit(f.Path)))
        .Where(p => p.Bits is not null)
        .ToList();
    foreach (var (path, bits) in programs)
    {
        Console.WriteLine(Loc.F($"  {Path.GetRelativePath(folder, path)} is {(bits == true ? "64" : "32")}-bit"));
    }

    Console.WriteLine();
    if (result.LogitechDlls.Count > 0)
    {
        Console.WriteLine(Loc.T("Result: The game loads the Logitech SDK as a DLL – the replacement DLL may fit."));
        Console.WriteLine(Loc.F($"  Names it looks for: {string.Join(", ", result.LogitechDlls)}"));
        Console.WriteLine(Loc.T("  Copy LogitechSteeringWheelEnginesWrapper.dll under this name next to the game's .exe."));
    }
    else if (result.HasSdkFunctionNames)
    {
        Console.WriteLine(Loc.T("Result: Found Logitech function names, but no Logitech DLL."));
        Console.WriteLine(Loc.T("  The SDK is probably built in – the replacement DLL is not loaded in that case."));
        Console.WriteLine(Loc.T("  Use the DirectInput adapter: in FfbWheel \"Set up the DirectInput adapter ...\""));
        Console.WriteLine(Loc.T("  (or copy dinput8-adapter\\x64 or \\x86\\dinput8.dll next to the game's .exe)."));
    }
    else
    {
        Console.WriteLine(Loc.T("Result: No trace of the Logitech SDK. The game talks to wheels in another way."));
        if (result.UsesDirectInput)
        {
            Console.WriteLine(Loc.T("  It uses DirectInput: use the wheel directly and keep \"Register as a steering wheel\" checked."));
        }
        else if (result.UsesXInput)
        {
            Console.WriteLine(Loc.T("  It uses XInput (Xbox controllers): use the Xbox mode."));
        }

        Console.WriteLine(Loc.T("  Note: Copy-protected games (e.g. Denuvo) hide some of this – keep the result."));
    }

    return 0;
}

int Help()
{
    Console.WriteLine("""
        FFB Wheel – diagnostics for force feedback wheels

        Commands:
          list                    List all input devices (HID)
          info                    Open the wheel and show its capabilities
          monitor                 Show raw data and evaluated input live (Ctrl+C exits)
          learn [file]            Assign buttons and pedals step by step
          ffb push <-100..100>    Constant force for 2 seconds (negative = left)
          ffb endstop <degrees> [push]  Artificial end stop, optionally with a push against it
          ffb off <strength>      Like push, but with force feedback switched off
          ffb reset 0             Delete all effects in the wheel
          ffb sine <0-100> <ms>   Vibration for 2 seconds with a period in ms
          ffb spring <0-100>      Spring effect for 5 seconds
          ffb damper <0-100>      Damping for 5 seconds
          scan-game <folder>      Check a game folder: replacement DLL or DirectInput adapter?

        Options:
          --vid 11FF --pid FF47   another device (hex)
        """);
    return 0;
}

int List()
{
    foreach (var (vendor, product, name) in HidWheelTransport.ListDevices())
    {
        var marker = vendor == vendorId && product == productId ? Loc.T("  <- wheel") : "";
        Console.WriteLine($"{vendor:X4}:{product:X4}  {name}{marker}");
    }

    return 0;
}

WheelDevice OpenOrExit() =>
    new(HidWheelTransport.TryOpen(vendorId, productId)
        ?? throw new IOException(Loc.F($"Wheel {vendorId:X4}:{productId:X4} not found. Is it plugged in and in PC mode?")));

int Info()
{
    using var device = OpenOrExit();
    Console.WriteLine(Loc.F($"Opened: {device.Info.Name}"));
    Console.WriteLine(Loc.F($"  Simultaneous effects: {device.Info.MaxEffects}"));
    Console.WriteLine(Loc.F($"  Effect memory: {device.Info.EffectMemory} bytes"));
    return 0;
}

int Learn(string path)
{
    using var device = OpenOrExit();
    return LearnWizard.Run(device, path);
}

int Monitor()
{
    using var device = OpenOrExit();
    var processor = new InputProcessor(new InputSettings());
    var lastLine = "";
    device.InputReceived += report =>
    {
        var state = processor.Process(report);
        var axes = string.Join(" ", Enumerable.Range(0, WheelInputReport.AxisCount).Select(i => $"{report.Axis(i),6}"));
        var buttons = string.Join(",", Enumerable.Range(0, 24).Where(i => (report.Buttons & (1u << i)) != 0).Select(i => i + 1));
        var line = Loc.F($"{axes} | Steering {state.Steering:+0.00;-0.00} Gas {state.Gas:0.00} Brake {state.Brake:0.00} Hat {report.Hat,2} Buttons {buttons}");
        if (line != lastLine)
        {
            Console.WriteLine(line);
            lastLine = line;
        }
    };

    device.Start();
    Console.WriteLine(Loc.T("Axes X Y Z Rx Ry Rz Slider. Move the wheel, press pedals and buttons. Ctrl+C exits."));
    WaitForCancel(Timeout.InfiniteTimeSpan);
    return 0;
}

int ForceTest(string[] options)
{
    if (options.Length < 2)
    {
        return Help();
    }

    var kind = options[0].ToLowerInvariant();
    var value = int.Parse(options[1], CultureInfo.InvariantCulture);

    using var device = OpenOrExit();
    device.PacketSent += packet => Console.WriteLine($"-> {Convert.ToHexString(packet)}");
    var position = 0;
    var effects = new FfbEffectManager(device, new FfbSettings { Strength = 1.0 }, Console.WriteLine);
    var limit = kind == "endstop" ? value : 0;
    int farthest = 0, reports = 0;
    var track = new System.Collections.Concurrent.ConcurrentQueue<(long Time, int Position)>();
    device.InputReceived += report =>
    {
        position = report.Axis(0);
        reports++;
        if (limit > 0)
        {
            farthest = Math.Max(farthest, Math.Abs(position));
            track.Enqueue((Environment.TickCount64, position));
            effects.SetEndStop(SteeringRange.StopForce(position / 32767.0, 900, limit));
        }
    };
    device.Start();

    const int id = 1;
    var duration = TimeSpan.FromSeconds(2);
    switch (kind)
    {
        case "push":
            effects.Handle(new FfbCreateEffect(id, FfbEffectType.Constant));
            effects.Handle(new FfbSetConstant(id, value * 100));
            effects.Handle(new FfbSetEffect(id, FfbEffectType.Constant, null, 0, 255, 1));
            break;

        case "endstop":
            // Pushes to the right with the given force; the end stop has to hold against it.
            var push = options.Length > 2 ? int.Parse(options[2], CultureInfo.InvariantCulture) : 0;
            effects.Handle(new FfbCreateEffect(id, FfbEffectType.Constant));
            effects.Handle(new FfbSetConstant(id, push * 100));
            effects.Handle(new FfbSetEffect(id, FfbEffectType.Constant, null, 0, 255, 1));
            duration = TimeSpan.FromSeconds(push == 0 ? 30 : 4);
            break;

        case "off":
            // Pushes as in "push", but with force feedback turned off: the wheel must not move.
            effects.UpdateSettings(new FfbSettings { Strength = 1.0, Enabled = false });
            goto case "push";

        case "reset":
            device.Send(PidReports.Control(FfbDeviceControl.Reset));
            device.Send(PidReports.Control(FfbDeviceControl.EnableActuators));
            return 0;

        case "sine":
            var period = options.Length > 2 ? int.Parse(options[2], CultureInfo.InvariantCulture) : 80;
            effects.Handle(new FfbCreateEffect(id, FfbEffectType.Sine));
            effects.Handle(new FfbSetPeriodic(id, value * 100, 0, 0, period));
            effects.Handle(new FfbSetEffect(id, FfbEffectType.Sine, null, 0, 255, 1));
            break;

        case "spring":
        case "damper":
            var type = kind == "spring" ? FfbEffectType.Spring : FfbEffectType.Damper;
            effects.Handle(new FfbCreateEffect(id, type));
            effects.Handle(new FfbSetCondition(id, false, 0, value * 100, value * 100, 10000, 10000, 0));
            effects.Handle(new FfbSetEffect(id, type, null, 0, 255, 1));
            duration = TimeSpan.FromSeconds(5);
            break;

        default:
            return Help();
    }

    effects.Handle(new FfbOperate(id, FfbEffectOperation.Start, 1));
    Console.WriteLine(Loc.F($"Effect runs for {duration.TotalSeconds:0} seconds, steering at {position} ..."));
    WaitForCancel(duration);
    var lastSecond = track.ToArray().Where(t => t.Time > Environment.TickCount64 - 1000).Select(t => t.Position / 32767.0 * 450).ToList();
    effects.Close();
    Console.WriteLine(Loc.F($"Steering at {position} afterwards."));
    if (limit > 0)
    {
        Console.WriteLine(Loc.F($"Widest turn {farthest / 32767.0 * 450:0}° per side, limit {limit / 2}°, {reports} reports."));
        if (lastSecond.Count > 0)
        {
            Console.WriteLine(Loc.F($"Last second: {lastSecond.Min():0} to {lastSecond.Max():0}°."));
        }
    }

    return 0;
}

static void WaitForCancel(TimeSpan timeout)
{
    using var done = new ManualResetEventSlim();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        done.Set();
    };
    done.Wait(timeout);
}

static ushort? TakeHexOption(List<string> arguments, string name)
{
    var index = arguments.IndexOf(name);
    if (index < 0 || index + 1 >= arguments.Count)
    {
        return null;
    }

    var value = ushort.Parse(arguments[index + 1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    arguments.RemoveRange(index, 2);
    return value;
}
