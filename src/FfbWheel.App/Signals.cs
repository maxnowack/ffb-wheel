namespace FfbWheel.App;

/// <summary>Lets a second start of the program talk to the one that is already running.</summary>
internal static class Signals
{
    public const string Show = @"Local\FfbWheelShow";
    public const string Quit = @"Local\FfbWheelQuit";
    public const string InstanceMutex = @"Local\FfbWheelBridge";

    public static bool Send(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var handle))
        {
            return false;
        }

        using (handle)
        {
            return handle.Set();
        }
    }

    /// <summary>Asks the running tool to quit and waits until it is gone (at most five seconds).</summary>
    public static void QuitRunningTool()
    {
        Send(Quit);
        for (var i = 0; i < 50 && Mutex.TryOpenExisting(InstanceMutex, out var mutex); i++)
        {
            mutex.Dispose();
            Thread.Sleep(100);
        }
    }

    public static void Listen(string name, Action action)
    {
        var handle = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => action(), null, Timeout.Infinite, executeOnlyOnce: false);
    }
}
