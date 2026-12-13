namespace FfbWheel.IForce;

/// <summary>What the device reported about itself during initialization.</summary>
public sealed record IForceDeviceInfo(
    ushort? VendorId,
    ushort? ProductId,
    int MemorySize,
    int MaxEffects,
    string? FirmwareVersion)
{
    public override string ToString() =>
        $"Vendor {VendorId:X4}, Product {ProductId:X4}, Speicher {MemorySize} Bytes, " +
        $"max. {MaxEffects} Effekte, Firmware {FirmwareVersion ?? "?"}";
}

/// <summary>
/// A connected I-Force device: runs the read and write loops, owns the effect
/// memory and channel bookkeeping.
/// </summary>
public sealed class IForceDevice : IDisposable
{
    /// <summary>Used when the device does not answer the memory size query (Linux default).</summary>
    public const int DefaultMemorySize = 200;

    /// <summary>Used when the device does not answer the effect count query.</summary>
    public const int DefaultMaxEffects = 16;

    /// <summary>Upper bound for effect channels, like in the Linux driver.</summary>
    public const int MaxChannels = 32;

    private readonly IIForceTransport _transport;
    private readonly Action<string> _log;
    private readonly CoalescingPacketQueue _queue = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _channelLock = new();
    private bool[] _channelsInUse = [];
    private Thread? _readThread;
    private Thread? _writeThread;
    private int _disconnected;

    public IForceDevice(IIForceTransport transport, Action<string>? log = null)
    {
        _transport = transport;
        _log = log ?? (_ => { });
        Memory = new EffectMemoryAllocator(DefaultMemorySize);
    }

    public IForceDeviceInfo? Info { get; private set; }

    public EffectMemoryAllocator Memory { get; private set; }

    public bool IsRunning => _readThread is not null && !_stop.IsCancellationRequested;

    /// <summary>A position report arrived (raised on the read thread).</summary>
    public event Action<IForceInputReport>? InputReceived;

    /// <summary>An effect status report arrived (raised on the read thread).</summary>
    public event Action<IForceStatusReport>? StatusReceived;

    /// <summary>Any packet arrived, raw (raised on the read thread). For diagnostics.</summary>
    public event Action<byte[]>? PacketReceived;

    /// <summary>A packet was sent (raised on the write thread). For diagnostics.</summary>
    public event Action<IForcePacket>? PacketSent;

    /// <summary>The device stopped responding or was unplugged.</summary>
    public event Action<Exception>? Disconnected;

    /// <summary>
    /// Waits until the device answers, then reads its capabilities.
    /// Must be called before <see cref="Start"/>.
    /// </summary>
    public IForceDeviceInfo Initialize(int attempts = 20, int retryDelayMs = 250)
    {
        var ready = false;
        for (var i = 0; i < attempts && !ready; i++)
        {
            ready = _transport.Query(IForceProtocol.QueryOpen) is not null;
            if (!ready)
            {
                Thread.Sleep(retryDelayMs);
            }
        }

        if (!ready)
        {
            throw new IOException("Das Lenkrad antwortet nicht (keine Antwort auf die Open-Abfrage).");
        }

        var vendor = QueryUInt16(IForceProtocol.QueryManufacturer);
        var product = QueryUInt16(IForceProtocol.QueryProduct);

        var memory = QueryUInt16(IForceProtocol.QueryMemorySize);
        if (memory is null or 0)
        {
            _log($"Speichergröße nicht gemeldet, nehme {DefaultMemorySize} Bytes an.");
        }

        var effects = _transport.Query(IForceProtocol.QueryEffectCount) is { Length: >= 2 } n
            ? n[1]
            : (int?)null;
        if (effects is null or 0)
        {
            _log($"Effektanzahl nicht gemeldet, nehme {DefaultMaxEffects} an.");
        }

        string? firmware = null;
        if (_transport.Query(IForceProtocol.QueryFirmwareVersion) is { Length: >= 4 } v)
        {
            firmware = $"{v[1]}.{v[2]}.{v[3]}";
        }

        var info = new IForceDeviceInfo(
            vendor,
            product,
            memory is > 0 ? memory.Value : DefaultMemorySize,
            Math.Min(effects is > 0 ? effects.Value : DefaultMaxEffects, MaxChannels),
            firmware);

        Info = info;
        Memory = new EffectMemoryAllocator(info.MemorySize);
        lock (_channelLock)
        {
            _channelsInUse = new bool[info.MaxEffects];
        }

        _log($"Lenkrad bereit: {info}");
        return info;
    }

    /// <summary>Starts the read and write loops and switches force feedback on.</summary>
    public void Start()
    {
        if (_readThread is not null)
        {
            return;
        }

        _readThread = new Thread(ReadLoop) { IsBackground = true, Name = "I-Force read" };
        _writeThread = new Thread(WriteLoop) { IsBackground = true, Name = "I-Force write" };
        _readThread.Start();
        _writeThread.Start();

        Send(IForceProtocol.EffectState(IForceProtocol.StateEnable));
    }

    /// <summary>Queues a packet for sending.</summary>
    public void Send(IForcePacket packet) => _queue.Enqueue(packet);

    public void Send(IEnumerable<IForcePacket> packets)
    {
        foreach (var packet in packets)
        {
            Send(packet);
        }
    }

    /// <summary>Reserves an effect channel. Returns <c>null</c> if all are in use.</summary>
    public byte? AllocateChannel()
    {
        lock (_channelLock)
        {
            for (var i = 0; i < _channelsInUse.Length; i++)
            {
                if (!_channelsInUse[i])
                {
                    _channelsInUse[i] = true;
                    return (byte)i;
                }
            }

            return null;
        }
    }

    public void FreeChannel(byte channel)
    {
        lock (_channelLock)
        {
            if (channel < _channelsInUse.Length)
            {
                _channelsInUse[channel] = false;
            }
        }
    }

    /// <summary>Forgets all channels and memory blocks (after a device reset).</summary>
    public void ResetEffectBookkeeping()
    {
        lock (_channelLock)
        {
            Array.Clear(_channelsInUse);
        }

        Memory.Reset();
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        _stop.Cancel();
        _writeThread?.Join(500);

        try
        {
            // Leave the wheel quiet: stop all forces and turn force feedback off.
            _transport.Write(IForceProtocol.EffectState(IForceProtocol.StateStopAll).ToWireFormat());
        }
        catch (Exception)
        {
            // The device may already be gone.
        }

        _readThread?.Join(500);
        _transport.Dispose();
    }

    private ushort? QueryUInt16(byte queryId) =>
        _transport.Query(queryId) is { Length: >= 3 } response
            ? (ushort)(response[1] | (response[2] << 8))
            : null;

    private void ReadLoop()
    {
        var buffer = new byte[64];
        while (!_stop.IsCancellationRequested)
        {
            int length;
            try
            {
                length = _transport.Read(buffer, 100);
            }
            catch (Exception ex)
            {
                OnDisconnected(ex);
                return;
            }

            if (length <= 0)
            {
                continue;
            }

            var packet = buffer.AsSpan(0, length).ToArray();
            try
            {
                PacketReceived?.Invoke(packet);
                switch (IForceReportParser.Parse(packet))
                {
                    case IForceInputReport input:
                        InputReceived?.Invoke(input);
                        break;
                    case IForceStatusReport status:
                        StatusReceived?.Invoke(status);
                        break;
                }
            }
            catch (Exception ex)
            {
                _log($"Fehler beim Verarbeiten eines Pakets: {ex.Message}");
            }
        }
    }

    private void WriteLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            var packet = _queue.Dequeue(_stop.Token);
            if (packet is null)
            {
                return;
            }

            try
            {
                _transport.Write(packet.ToWireFormat());
                PacketSent?.Invoke(packet);
            }
            catch (Exception ex)
            {
                OnDisconnected(ex);
                return;
            }
        }
    }

    private void OnDisconnected(Exception ex)
    {
        if (_stop.IsCancellationRequested || Interlocked.Exchange(ref _disconnected, 1) == 1)
        {
            return;
        }

        _log($"Verbindung zum Lenkrad verloren: {ex.Message}");
        Disconnected?.Invoke(ex);
    }
}
