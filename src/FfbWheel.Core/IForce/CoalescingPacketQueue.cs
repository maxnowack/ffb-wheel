namespace FfbWheel.IForce;

/// <summary>
/// Outgoing packet queue. The wheel's USB link is slow (one small packet every few
/// milliseconds) while games may update a force hundreds of times per second. Packets
/// that describe the same piece of state (same <see cref="IForcePacket.CoalesceKey"/>)
/// replace each other while they wait, so the wheel always gets the latest value
/// without falling behind.
/// </summary>
public sealed class CoalescingPacketQueue
{
    private readonly LinkedList<IForcePacket> _queue = new();
    private readonly Dictionary<string, LinkedListNode<IForcePacket>> _byKey = new();
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _available = new(0);

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _queue.Count;
            }
        }
    }

    public void Enqueue(IForcePacket packet)
    {
        lock (_lock)
        {
            if (packet.CoalesceKey is { } key && _byKey.TryGetValue(key, out var existing))
            {
                existing.Value = packet;
                return;
            }

            var node = _queue.AddLast(packet);
            if (packet.CoalesceKey is { } newKey)
            {
                _byKey[newKey] = node;
            }
        }

        _available.Release();
    }

    /// <summary>Takes the next packet without waiting. Returns <c>null</c> if empty.</summary>
    public IForcePacket? TryDequeue()
    {
        lock (_lock)
        {
            return DequeueLocked();
        }
    }

    /// <summary>Waits until a packet is available or the token is canceled.</summary>
    public IForcePacket? Dequeue(CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                _available.Wait(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return null;
            }

            lock (_lock)
            {
                // A merged packet released the semaphore once but occupies one slot,
                // so an empty queue after a wake-up is normal.
                if (DequeueLocked() is { } packet)
                {
                    return packet;
                }
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _queue.Clear();
            _byKey.Clear();
        }
    }

    private IForcePacket? DequeueLocked()
    {
        var first = _queue.First;
        if (first is null)
        {
            return null;
        }

        _queue.RemoveFirst();
        if (first.Value.CoalesceKey is { } key
            && _byKey.TryGetValue(key, out var node)
            && node == first)
        {
            _byKey.Remove(key);
        }

        return first.Value;
    }
}
