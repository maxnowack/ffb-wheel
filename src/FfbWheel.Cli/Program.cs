using System.Globalization;
using FfbWheel;
using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.IForce;
using FfbWheel.Input;
using FfbWheel.Logi;
using FfbWheel.Usb;

// Diagnostics for the wheel. Runs on Windows (after the WinUSB setup), macOS and Linux.

var arguments = args.ToList();
var vendorId = TakeHexOption(arguments, "--vid") ?? LibUsbTransport.DefaultVendorId;
var productId = TakeHexOption(arguments, "--pid") ?? LibUsbTransport.DefaultProductId;
var command = arguments.FirstOrDefault()?.ToLowerInvariant() ?? "help";

try
{
    return command switch
    {
        "list" => List(),
        "info" => Info(),
        "monitor" => Monitor(),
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
            Console.WriteLine("  Es nutzt DirectInput: vJoy-Modus mit \"Als Lenkrad anmelden\" probieren.");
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
        FFB Wheel – Diagnose für das Thrustmaster/Guillemot Force Feedback Racing Wheel

        Befehle:
          list                    Alle USB-Geräte auflisten
          info                    Lenkrad öffnen, Deskriptoren und Fähigkeiten anzeigen
          monitor                 Rohdaten und ausgewertete Eingaben live anzeigen (Strg+C beendet)
          ffb center <0-100>      Zentrierfeder des Lenkrads einstellen
          ffb push <-100..100>    Konstante Kraft für 2 Sekunden (negativ = links)
          ffb sine <0-100> <ms>   Vibration für 2 Sekunden mit Periode in ms
          ffb spring <0-100>      Federeffekt für 5 Sekunden
          ffb damper <0-100>      Dämpfung für 5 Sekunden
          scan-game <ordner>      Spielordner prüfen: Ersatz-DLL oder DirectInput-Adapter?

        Optionen:
          --vid 06F8 --pid 0004   anderes Gerät (Hex)
        """);
    return 0;
}

int List()
{
    var devices = LibUsbTransport.ListDevices();
    foreach (var device in devices)
    {
        var marker = device.VendorId == vendorId && device.ProductId == productId ? "  <- Lenkrad" : "";
        Console.WriteLine($"{device}{marker}");
    }

    if (devices.Count == 0)
    {
        Console.WriteLine("Keine USB-Geräte gefunden.");
    }

    return 0;
}

LibUsbTransport OpenOrExit()
{
    var transport = LibUsbTransport.TryOpen(vendorId, productId);
    if (transport is null)
    {
        throw new IOException(
            $"Lenkrad {vendorId:X4}:{productId:X4} nicht gefunden. Angesteckt? " +
            "Unter Windows muss es mit Zadig auf WinUSB umgestellt sein.");
    }

    return transport;
}

int Info()
{
    using var transport = OpenOrExit();
    Console.WriteLine($"Geöffnet: {transport.Interface}");
    Console.WriteLine($"  {transport.InEndpoint}");
    Console.WriteLine($"  {transport.OutEndpoint}");
    Console.WriteLine();

    foreach (var query in "OMPBNVE")
    {
        var response = transport.Query((byte)query);
        Console.WriteLine($"Abfrage '{query}': {(response is null ? "keine Antwort" : Convert.ToHexString(response))}");
    }

    Console.WriteLine();
    using var device = new IForceDevice(transport, Console.WriteLine);
    device.Initialize();
    return 0;
}

int Monitor()
{
    var transport = OpenOrExit();
    using var device = new IForceDevice(transport, Console.WriteLine);
    device.Initialize();

    var processor = new InputProcessor(new InputSettings());
    var lastLine = "";
    device.PacketReceived += packet =>
    {
        if (IForceReportParser.Parse(packet) is IForceInputReport report)
        {
            var state = processor.Process(report);
            var line =
                $"{report.ToHex(),-24} Lenkung {state.Steering,6:+0.00;-0.00} " +
                $"Gas {state.Gas,4:0.00} Bremse {state.Brake,4:0.00} " +
                $"Tasten {Convert.ToString(report.Buttons, 2).PadLeft(12, '0')} Hat {report.Hat,2}";
            if (line != lastLine)
            {
                Console.WriteLine(line);
                lastLine = line;
            }
        }
        else
        {
            Console.WriteLine($"Paket: {Convert.ToHexString(packet)}");
        }
    };

    device.Start();
    Console.WriteLine("Lenkrad bewegen, Pedale und Tasten drücken. Strg+C beendet.");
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

    var transport = OpenOrExit();
    using var device = new IForceDevice(transport, Console.WriteLine);
    device.Initialize();
    device.PacketSent += packet => Console.WriteLine($"-> {packet}");
    device.Start();

    var settings = new FfbSettings { Strength = 1.0, IdleCenteringPercent = 0, GameCenteringPercent = 0 };
    var effects = new FfbEffectManager(new IForceDeviceEffectTarget(device), settings, Console.WriteLine);
    effects.Initialize();

    const int id = 1;
    var duration = TimeSpan.FromSeconds(2);
    switch (kind)
    {
        case "center":
            device.Send(IForceProtocol.AutoCenter(value));
            Console.WriteLine($"Zentrierfeder auf {value} %. Enter beendet.");
            Console.ReadLine();
            return 0;

        case "push":
            effects.Handle(new FfbCreateEffect(id, FfbEffectType.Constant));
            effects.Handle(new FfbSetConstant(id, value * 100));
            effects.Handle(new FfbSetEffect(id, FfbEffectType.Constant, null, 0, 255, 1));
            break;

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
    Console.WriteLine($"Effekt läuft {duration.TotalSeconds:0} Sekunden ...");
    WaitForCancel(duration);
    effects.Handle(new FfbFreeEffect(id));
    Thread.Sleep(200);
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
