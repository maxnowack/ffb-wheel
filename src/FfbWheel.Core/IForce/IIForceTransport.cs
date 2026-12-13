namespace FfbWheel.IForce;

/// <summary>
/// Raw connection to an I-Force device. Over USB that is one interrupt IN endpoint
/// (reports from the wheel), one interrupt OUT endpoint (commands) and vendor
/// control requests (queries).
/// </summary>
public interface IIForceTransport : IDisposable
{
    /// <summary>Human readable description, for logs.</summary>
    string Description { get; }

    /// <summary>
    /// Sends a query and returns the response (first byte echoes the query id),
    /// or <c>null</c> if the device did not answer.
    /// </summary>
    byte[]? Query(byte queryId);

    /// <summary>Sends one packet (<c>[opcode, data...]</c>).</summary>
    void Write(ReadOnlySpan<byte> packet);

    /// <summary>
    /// Waits for the next packet from the device. Returns the number of bytes read,
    /// or 0 on timeout. Throws <see cref="IOException"/> if the device is gone.
    /// </summary>
    int Read(Span<byte> buffer, int timeoutMs);
}
