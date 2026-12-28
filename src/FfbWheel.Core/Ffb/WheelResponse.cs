namespace FfbWheel.Ffb;

/// <summary>
/// The FR-Force answers weak commands far too strongly: measured on the wheel, 2 % already gives about a
/// third of the push of 60 %, and 20 % gives 83 % of it. Without a correction every small force feels
/// like a jerk and strong ones feel all the same.
/// </summary>
public static class WheelResponse
{
    /// <summary>Command to the wheel and the resulting push, relative to the push at 60 %.</summary>
    private static readonly (double Command, double Push)[] Measured =
        [(0.01, 0.23), (0.03, 0.38), (0.1, 0.65), (0.2, 0.8), (0.4, 0.94), (0.6, 1.0)];

    /// <summary>What to send so that the wheel pushes with this share of its full force.</summary>
    public static double Command(double force) => Math.Sign(force) * Between(Math.Min(Math.Abs(force), 1), m => m.Push, m => m.Command);

    /// <summary>How strongly the wheel pushes for a command.</summary>
    public static double Push(double command) =>
        Math.Sign(command) * Math.Min(Between(Math.Abs(command), m => m.Command, m => m.Push), 1);

    /// <summary>Straight lines between the measured points in a double logarithmic scale; the first one goes on to zero.</summary>
    private static double Between(double x, Func<(double Command, double Push), double> from, Func<(double Command, double Push), double> to)
    {
        if (x <= 0)
        {
            return 0;
        }

        var i = 1;
        while (i < Measured.Length - 1 && x > from(Measured[i]))
        {
            i++;
        }

        var (a, c) = (Measured[i - 1], Measured[i]);
        var exponent = Math.Log(to(c) / to(a)) / Math.Log(from(c) / from(a));
        return to(a) * Math.Pow(x / from(a), exponent);
    }
}
