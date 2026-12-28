namespace FfbWheel.Wheel;

/// <param name="MaxEffects">How many effects can play at the same time.</param>
/// <param name="EffectMemory">Size of the wheel's effect memory in bytes.</param>
public sealed record WheelDeviceInfo(string Name, int MaxEffects, int EffectMemory)
{
    public override string ToString() => Loc.F($"{Name} ({MaxEffects} simultaneous effects)");
}

/// <summary>The connected wheel: reads inputs on its own thread and sends force feedback reports.</summary>
public sealed class WheelDevice : IDisposable
{
    private readonly IWheelTransport _transport;
    private readonly Lock _writeLock = new();
    private readonly CancellationTokenSource _stop = new();
    private Thread? _reader;

    public WheelDevice(IWheelTransport transport)
    {
        _transport = transport;
        var pool = transport.GetFeature(PidReports.PoolFeature, 5);
        Info = new WheelDeviceInfo(transport.Description, pool[3], pool[1] | (pool[2] << 8));
    }

    public WheelDeviceInfo Info { get; }

    public event Action<WheelInputReport>? InputReceived;

    public event Action<byte[]>? PacketReceived;

    public event Action<byte[]>? PacketSent;

    /// <summary>The wheel was unplugged (raised once, on the read thread).</summary>
    public event Action? Disconnected;

    public void Start()
    {
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "Wheel read" };
        _reader.Start();
    }

    public void Send(byte[] report)
    {
        lock (_writeLock)
        {
            _transport.Write(report);
        }

        PacketSent?.Invoke(report);
    }

    /// <summary>Reserves an effect block in the wheel. Returns null if its memory is full.</summary>
    public byte? CreateEffect(FfbWheel.Ffb.FfbEffectType type)
    {
        var request = PidReports.CreateEffect(type);
        byte[] answer;
        lock (_writeLock)
        {
            _transport.SetFeature(request);
            answer = _transport.GetFeature(PidReports.BlockLoadFeature, 5);
        }

        PacketSent?.Invoke(request);
        return answer[2] == 1 && answer[1] != 0 ? answer[1] : null; // status 1 = success
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (Thread.CurrentThread != _reader)
        {
            _reader?.Join(1000);
        }

        _transport.Dispose();
    }

    private void ReadLoop()
    {
        var buffer = new byte[64];
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var count = _transport.Read(buffer, 100);
                if (count <= 0)
                {
                    continue;
                }

                PacketReceived?.Invoke(buffer[..count]);
                if (WheelInputReport.Parse(buffer.AsSpan(0, count)) is { } report)
                {
                    InputReceived?.Invoke(report);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            if (!_stop.IsCancellationRequested)
            {
                Disconnected?.Invoke();
            }
        }
    }
}
