namespace FfbWheel.IForce;

/// <summary>
/// Hands out blocks of the device's small effect parameter memory
/// (a few hundred bytes). First fit, blocks aligned to 2 bytes.
/// </summary>
public sealed class EffectMemoryAllocator
{
    private readonly SortedDictionary<int, int> _used = new(); // start -> size
    private readonly Lock _lock = new();

    public EffectMemoryAllocator(int size)
    {
        if (size <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        Size = size;
    }

    public int Size { get; }

    public int UsedBytes
    {
        get
        {
            lock (_lock)
            {
                return _used.Values.Sum();
            }
        }
    }

    /// <summary>Reserves <paramref name="size"/> bytes. Returns <c>null</c> if memory is full.</summary>
    public ushort? Allocate(int size)
    {
        if (size <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        lock (_lock)
        {
            var candidate = 0;
            foreach (var (start, length) in _used)
            {
                if (candidate + size <= start)
                {
                    break;
                }

                candidate = Align(start + length);
            }

            if (candidate + size > Size)
            {
                return null;
            }

            _used[candidate] = size;
            return (ushort)candidate;
        }
    }

    /// <summary>Returns a block to the pool. Unknown addresses are ignored.</summary>
    public void Free(ushort address)
    {
        lock (_lock)
        {
            _used.Remove(address);
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _used.Clear();
        }
    }

    private static int Align(int value) => (value + 1) & ~1;
}
