using System.Security.Cryptography;

namespace Spoor.Core.Common;

/// <summary>
/// UUID versie 7 (RFC 9562): 48 bits Unix-milliseconden + willekeur.
/// Eigen implementatie zodat .NET 8 (en Kleurscan/WPF) ondersteund blijft;
/// in .NET 9+ kan dit <c>Guid.CreateVersion7()</c> worden.
/// </summary>
public static class Uuid7
{
    public static Guid NewGuid() => NewGuid(DateTimeOffset.UtcNow);

    public static Guid NewGuid(DateTimeOffset timestamp)
    {
        Span<byte> b = stackalloc byte[16];
        RandomNumberGenerator.Fill(b);

        long ms = timestamp.ToUnixTimeMilliseconds();
        b[0] = (byte)(ms >> 40);
        b[1] = (byte)(ms >> 32);
        b[2] = (byte)(ms >> 24);
        b[3] = (byte)(ms >> 16);
        b[4] = (byte)(ms >> 8);
        b[5] = (byte)ms;
        b[6] = (byte)((b[6] & 0x0F) | 0x70); // versie 7
        b[8] = (byte)((b[8] & 0x3F) | 0x80); // RFC-variant

        return new Guid(b, bigEndian: true);
    }

    /// <summary>Haal het aanmaaktijdstip uit een UUIDv7.</summary>
    public static DateTimeOffset GetTimestamp(Guid id)
    {
        Span<byte> b = stackalloc byte[16];
        id.TryWriteBytes(b, bigEndian: true, out _);
        long ms = ((long)b[0] << 40) | ((long)b[1] << 32) | ((long)b[2] << 24)
                | ((long)b[3] << 16) | ((long)b[4] << 8) | b[5];
        return DateTimeOffset.FromUnixTimeMilliseconds(ms);
    }
}
