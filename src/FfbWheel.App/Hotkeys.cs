using System.Runtime.InteropServices;

namespace FfbWheel.App;

/// <summary>Keys that work while a game is in front.</summary>
internal sealed class Hotkeys : NativeWindow, IDisposable
{
    private const int HotkeyMessage = 0x0312;
    private const uint ControlAltNoRepeat = 0x0001 | 0x0002 | 0x4000;

    private readonly Dictionary<int, Action> _actions = [];

    public Hotkeys() => CreateHandle(new CreateParams { Parent = -3 }); // message-only window

    /// <summary>Registers Ctrl+Alt+<paramref name="key"/>. Returns false if another program has taken it.</summary>
    public bool Add(Keys key, Action action)
    {
        var id = _actions.Count + 1;
        _actions[id] = action;
        return RegisterHotKey(Handle, id, ControlAltNoRepeat, (uint)key);
    }

    public void Dispose()
    {
        foreach (var id in _actions.Keys)
        {
            UnregisterHotKey(Handle, id);
        }

        DestroyHandle();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == HotkeyMessage && _actions.TryGetValue((int)m.WParam, out var action))
        {
            action();
        }

        base.WndProc(ref m);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
