using FfbWheel;
using System.Text.Json;
using FfbWheel.Wheel;

/// <summary>
/// Asks for every control of the wheel, one at a time, and notes which button, hat direction or axis
/// answers. Mistakes can be undone with Backspace; missing controls are skipped with Enter.
/// </summary>
internal static class LearnWizard
{
    private const int AxisThreshold = 20000;

    private static readonly string[] Steps =
    [
        Loc.T("Press the gas pedal all the way down and release it"),
        Loc.T("Press the brake pedal all the way down and release it"),
        "X / A",
        Loc.T("Circle / B"),
        Loc.T("Square / X"),
        Loc.T("Triangle / Y"),
        "L1 / LB",
        "R1 / RB",
        "L2 / LT",
        "R2 / RT",
        "L3 / LSB",
        "R3 / RSB",
        Loc.T("Share / View (small left button)"),
        Loc.T("Options / Menu (small right button)"),
        "Home / PS / Xbox",
        "Eject",
    ];

    public static int Run(WheelDevice device, string outputPath)
    {
        var gate = new Lock();
        WheelInputReport? current = null;
        device.InputReceived += report =>
        {
            lock (gate)
            {
                current = report;
            }
        };
        device.Start();

        WheelInputReport? Read()
        {
            lock (gate)
            {
                return current;
            }
        }

        Console.WriteLine(Loc.T("Assign the buttons of the wheel"));
        Console.WriteLine(Loc.T("  Enter     = does not exist, skip"));
        Console.WriteLine(Loc.T("  Backspace = one step back (wrong button)"));
        Console.WriteLine(Loc.T("  Q         = cancel"));
        Console.WriteLine();
        Console.WriteLine(Loc.T("To start, turn the wheel briefly to the left and right ..."));
        while (Read() is null)
        {
            if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Q)
            {
                return 1;
            }

            Thread.Sleep(20);
        }

        var results = new string?[Steps.Length];
        var step = 0;
        while (step < Steps.Length)
        {
            Console.WriteLine();
            Console.Write($"[{step + 1}/{Steps.Length}] {Steps[step]}: ");
            var (key, found) = WaitForControl(Read);
            if (key == ConsoleKey.Q)
            {
                Console.WriteLine(Loc.T("canceled, nothing saved."));
                return 1;
            }

            if (key == ConsoleKey.Backspace)
            {
                step = Math.Max(step - 1, 0);
                results[step] = null;
                Console.WriteLine(Loc.T("back"));
                continue;
            }

            if (found is null)
            {
                results[step++] = null;
                Console.WriteLine(Loc.T("skipped"));
                continue;
            }

            var control = found.Split(' ')[0];
            var earlier = Array.FindIndex(results, 0, step, r => r?.Split(' ')[0] == control);
            if (earlier >= 0)
            {
                Console.WriteLine(Loc.F($"{control}, that is already \"{Steps[earlier]}\"."));
                Console.Write(Loc.T("    Y = correct, it is the same button / any other key = again: "));
                var same = Console.ReadKey(true).Key is ConsoleKey.Y or ConsoleKey.J;
                Console.WriteLine(same ? Loc.T("accepted") : Loc.T("again"));
                if (!same)
                {
                    continue;
                }
            }
            else
            {
                Console.WriteLine(Loc.F($"detected: {found}"));
            }

            results[step++] = found;
        }

        var map = Steps.Zip(results).ToDictionary(p => p.First, p => p.Second);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(map, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
        Console.WriteLine();
        Console.WriteLine(Loc.F($"Done, thank you! Saved in {outputPath}"));
        return 0;
    }

    /// <summary>Returns the pressed keyboard key, or the control that was used and released.</summary>
    private static (ConsoleKey? Key, string? Found) WaitForControl(Func<WheelInputReport?> read)
    {
        var start = read()!;
        while (true)
        {
            if (Console.KeyAvailable)
            {
                var key = Console.ReadKey(true).Key;
                if (key is ConsoleKey.Q or ConsoleKey.Backspace or ConsoleKey.Enter)
                {
                    return (key, null);
                }
            }

            var now = read()!;
            var pressed = now.Buttons & ~start.Buttons;
            if (pressed != 0)
            {
                var button = System.Numerics.BitOperations.TrailingZeroCount(pressed);
                WaitUntil(() => (read()!.Buttons & (1u << button)) == 0);
                return (null, $"Button{button + 1}");
            }

            if (now.Hat >= 0 && start.Hat < 0)
            {
                var hat = now.Hat;
                WaitUntil(() => read()!.Hat < 0);
                return (null, $"Hat{hat}");
            }

            // Axis 0 is the steering, which moves all the time.
            for (var axis = 1; axis < WheelInputReport.AxisCount; axis++)
            {
                var rest = start.Axis(axis);
                if (Math.Abs(now.Axis(axis) - rest) < AxisThreshold)
                {
                    continue;
                }

                var peak = now.Axis(axis);
                var index = axis;
                WaitUntil(() =>
                {
                    var value = read()!.Axis(index);
                    if (Math.Abs(value - rest) > Math.Abs(peak - rest))
                    {
                        peak = value;
                    }

                    return Math.Abs(value - rest) < 4000;
                });
                var name = new[] { "X", "Y", "Z", "Rx", "Ry", "Rz", "Slider" }[axis];
                return (null, $"Axis{name} (released {rest}, pressed {peak})");
            }

            Thread.Sleep(5);
        }
    }

    /// <summary>Waits for the release, but not forever (a lever may stay where it is).</summary>
    private static void WaitUntil(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(5);
        }

        Thread.Sleep(150);
    }
}
