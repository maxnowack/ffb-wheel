using System.Runtime.InteropServices;

namespace FfbWheel.Windows;

/// <summary>
/// Waits a few milliseconds precisely. Ordinary waits last up to 16 ms on Windows, and every
/// millisecond of delay makes force feedback more likely to swing.
/// </summary>
public sealed class HighResolutionWait : IDisposable
{
    private const uint HighResolution = 0x2;
    private const uint AllAccess = 0x1F0003;

    private readonly nint _timer = CreateWaitableTimerExW(0, 0, HighResolution, AllAccess);

    public void Wait(int milliseconds)
    {
        var due = -10_000L * milliseconds;
        if (_timer == 0 || !SetWaitableTimer(_timer, ref due, 0, 0, 0, false))
        {
            Thread.Sleep(milliseconds); // before Windows 10 1803
            return;
        }

        _ = WaitForSingleObject(_timer, 1000);
    }

    public void Dispose()
    {
        if (_timer != 0)
        {
            CloseHandle(_timer);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(
        nint timer, ref long dueTime, int period, nint completion, nint argument, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
