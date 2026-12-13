namespace FfbWheel.IForce;

/// <summary>
/// One command sent to an I-Force device. Over USB a packet is sent as a single
/// interrupt OUT transfer: <c>[opcode, data...]</c>.
/// </summary>
/// <param name="Opcode">The I-Force opcode (first byte on the wire).</param>
/// <param name="Data">The payload that follows the opcode.</param>
/// <param name="CoalesceKey">
/// Packets with the same key describe the same piece of device state (for example the
/// magnitude block at one memory address). If a packet with this key is still waiting
/// to be sent, the newer one replaces it instead of being queued as well.
/// <c>null</c> means the packet is never merged.
/// </param>
public sealed record IForcePacket(byte Opcode, byte[] Data, string? CoalesceKey = null)
{
    /// <summary>The bytes as they go over USB.</summary>
    public byte[] ToWireFormat()
    {
        var buffer = new byte[Data.Length + 1];
        buffer[0] = Opcode;
        Data.CopyTo(buffer, 1);
        return buffer;
    }

    public override string ToString() =>
        $"{Opcode:X2} {Convert.ToHexString(Data)}";

    public bool Equals(IForcePacket? other) =>
        other is not null && Opcode == other.Opcode && Data.AsSpan().SequenceEqual(other.Data);

    public override int GetHashCode() => HashCode.Combine(Opcode, Data.Length);
}
