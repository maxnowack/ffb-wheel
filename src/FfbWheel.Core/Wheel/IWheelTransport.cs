namespace FfbWheel.Wheel;

/// <summary>Raw HID access to the wheel (real device or simulated in tests).</summary>
public interface IWheelTransport : IDisposable
{
    string Description { get; }

    /// <summary>Reads one input report including its id. Returns 0 on timeout, throws when unplugged.</summary>
    int Read(byte[] buffer, int timeoutMs);

    /// <summary>Sends an output report; the first byte is the report id.</summary>
    void Write(ReadOnlySpan<byte> report);

    /// <summary>Sends a feature report; the first byte is the report id.</summary>
    void SetFeature(ReadOnlySpan<byte> report);

    /// <summary>Reads the feature report with the given id, <paramref name="length"/> bytes including the id.</summary>
    byte[] GetFeature(byte reportId, int length);
}
