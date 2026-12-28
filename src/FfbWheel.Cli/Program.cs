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
        "learn" => Learn(arguments.Skip(1).FirstOrDefault() ?? "tasten.json"),
        "ffb" => ForceTest(arguments.Skip(1).ToArray()),
        "scan-game" => ScanGame(arguments.Skip(1).FirstOrDefault()),
        _ => Help(),
    };
}
catch (DllNotFoundException)
{
    Console.Error.WriteLine(
        "libusb wurde nicht gefunden. macOS: 'brew install libusb'. " +
        "Windows: libusb-1.0.dll muss neben dem Programm liegen.");
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Fehler: {ex.Message}");
    return 1;
}

int ScanGame(string? folder)
{
    if (folder is null || !Directory.Exists(folder))
    {
        Console.Error.WriteLine("Bitte den Installationsordner des Spiels angeben, z. B.:");
        Console.Error.WriteLine("  ffbwheel-cli scan-game \"C:\\Program Files\\EA Games\\Need for Speed Payback\"");
        return 1;
    }

    Console.WriteLine($"Durchsuche {folder} ...");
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
            Console.WriteLine($"    lädt: {string.Join(", ", interesting)}");
        }

        if (file.Markers.Count > 0)
        {
            Console.WriteLine($"    enthält: {string.Join(", ", file.Markers)}");
        }
    }

    var programs = result.Files
        .Where(f => f.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        .Select(f => (f.Path, Bits: GameScanner.Is64Bit(f.Path)))
        .Where(p => p.Bits is not null)
        .ToList();
    foreach (var (path, bits) in programs)
    {
        Console.WriteLine($"  {Path.GetRelativePath(folder, path)} ist {(bits == true ? "64" : "32")}-bit");
    }

    Console.WriteLine();
    if (result.LogitechDlls.Count > 0)
    {
        Console.WriteLine("Ergebnis: Das Spiel lädt das Logitech-SDK als DLL – die Ersatz-DLL kann passen.");
        Console.WriteLine($"  Gesuchte Namen: {string.Join(", ", result.LogitechDlls)}");
        Console.WriteLine("  LogitechSteeringWheelEnginesWrapper.dll unter diesem Namen neben die .exe des Spiels kopieren.");
    }
    else if (result.HasSdkFunctionNames)
    {
        Console.WriteLine("Ergebnis: Logitech-Funktionsnamen gefunden, aber keine Logitech-DLL.");
        Console.WriteLine("  Das SDK ist vermutlich fest eingebaut – die Ersatz-DLL wird dann nicht geladen.");
        Console.WriteLine("  Der Weg ist der DirectInput-Adapter: in FfbWheel \"DirectInput-Adapter einrichten ...\"");
        Console.WriteLine("  (oder dinput8-adapter\\x64 bzw. \\x86\\dinput8.dll neben die .exe des Spiels kopieren).");
    }
    else
    {
        Console.WriteLine("Ergebnis: Keine Spur des Logitech-SDK. Das Spiel spricht Lenkräder anders an.");
        if (result.UsesDirectInput)
        {
            Console.WriteLine("  Es nutzt DirectInput: Lenkrad direkt verwenden, \"Als Lenkrad anmelden\" angehakt lassen.");
        }
        else if (result.UsesXInput)
        {
            Console.WriteLine("  Es nutzt XInput (Xbox-Controller): Xbox-Modus verwenden.");
        }

        Console.WriteLine("  Hinweis: Kopiergeschützte Spiele (z. B. Denuvo) verbergen manches – Ergebnis aufheben.");
    }

    return 0;
}

int Help()
{
    Console.WriteLine("""
        FFB Wheel – Diagnose für Force-Feedback-Lenkräder

        Befehle:
          list                    Alle Eingabegeräte (HID) auflisten
          info                    Lenkrad öffnen und Fähigkeiten anzeigen
          monitor                 Rohdaten und ausgewertete Eingaben live anzeigen (Strg+C beendet)
          learn [datei]           Tasten und Pedale Schritt für Schritt zuordnen
          ffb push <-100..100>    Konstante Kraft für 2 Sekunden (negativ = links)
          ffb endstop <Grad> [Druck]  Künstlicher Anschlag, optional mit Druck dagegen
          ffb off <Stärke>        Wie push, aber mit abgeschaltetem Force Feedback
          ffb reset 0             Alle Effekte im Lenkrad löschen
          ffb sine <0-100> <ms>   Vibration für 2 Sekunden mit Periode in ms
          ffb spring <0-100>      Federeffekt für 5 Sekunden
          ffb damper <0-100>      Dämpfung für 5 Sekunden
          scan-game <ordner>      Spielordner prüfen: Ersatz-DLL oder DirectInput-Adapter?

        Optionen:
          --vid 11FF --pid FF47   anderes Gerät (Hex)
        """);
    return 0;
}

int List()
{
    foreach (var (vendor, product, name) in HidWheelTransport.ListDevices())
    {
        var marker = vendor == vendorId && product == productId ? "  <- Lenkrad" : "";
        Console.WriteLine($"{vendor:X4}:{product:X4}  {name}{marker}");
    }

    return 0;
}

WheelDevice OpenOrExit() =>
    new(HidWheelTransport.TryOpen(vendorId, productId)
        ?? throw new IOException($"Lenkrad {vendorId:X4}:{productId:X4} nicht gefunden. Angesteckt und im PC-Modus?"));

int Info()
{
    using var device = OpenOrExit();
    Console.WriteLine($"Geöffnet: {device.Info.Name}");
    Console.WriteLine($"  Gleichzeitige Effekte: {device.Info.MaxEffects}");
    Console.WriteLine($"  Effektspeicher: {device.Info.EffectMemory} Bytes");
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
        var line = $"{axes} | Lenkung {state.Steering:+0.00;-0.00} Gas {state.Gas:0.00} Bremse {state.Brake:0.00} " +
                   $"Hat {report.Hat,2} Tasten {buttons}";
        if (line != lastLine)
        {
            Console.WriteLine(line);
            lastLine = line;
        }
    };

    device.Start();
    Console.WriteLine("Achsen X Y Z Rx Ry Rz Slider. Lenkrad bewegen, Pedale und Tasten drücken. Strg+C beendet.");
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
    Console.WriteLine($"Effekt läuft {duration.TotalSeconds:0} Sekunden, Lenkung bei {position} ...");
    WaitForCancel(duration);
    var lastSecond = track.ToArray().Where(t => t.Time > Environment.TickCount64 - 1000).Select(t => t.Position / 32767.0 * 450).ToList();
    effects.Close();
    Console.WriteLine($"Lenkung danach bei {position}.");
    if (limit > 0)
    {
        Console.WriteLine($"Weitester Ausschlag {farthest / 32767.0 * 450:0}° je Seite, Grenze {limit / 2}°, {reports} Berichte.");
        if (lastSecond.Count > 0)
        {
            Console.WriteLine($"Letzte Sekunde: {lastSecond.Min():0} bis {lastSecond.Max():0}°.");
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
