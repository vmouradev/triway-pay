using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Ledger.Application;

internal sealed class JournalCursor
{
    private const int GuidBytes = 16;
    private const int PositionBytes = sizeof(long) + GuidBytes;
    private const int TokenBytes = PositionBytes + HMACSHA256.HashSizeInBytes;
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(HMACSHA256.HashSizeInBytes);

    public string Encode(TenantId tenant, JournalSummary last)
    {
        Span<byte> token = stackalloc byte[TokenBytes];
        BinaryPrimitives.WriteInt64BigEndian(token, last.PostedAt.UtcTicks);
        last.Id.TryWriteBytes(token[sizeof(long)..PositionBytes]);
        Sign(tenant, token[..PositionBytes]).CopyTo(token[PositionBytes..]);
        return Base64Url.EncodeToString(token);
    }

    public JournalPosition? Decode(TenantId tenant, string cursor)
    {
        Span<byte> token = stackalloc byte[TokenBytes];
        if (cursor.Length != Base64Url.GetEncodedLength(TokenBytes)
            || !Base64Url.TryDecodeFromChars(cursor, token, out var length) || length != TokenBytes
            || Base64Url.EncodeToString(token) != cursor
            || !CryptographicOperations.FixedTimeEquals(token[PositionBytes..], Sign(tenant, token[..PositionBytes])))
            return null;

        var ticks = BinaryPrimitives.ReadInt64BigEndian(token);
        var id = new Guid(token[sizeof(long)..PositionBytes]);
        return new(new DateTimeOffset(ticks, TimeSpan.Zero), id);
    }

    private byte[] Sign(TenantId tenant, ReadOnlySpan<byte> position)
    {
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _key);
        mac.AppendData(Encoding.ASCII.GetBytes($"ledger:v1:{tenant.Value:N}:"));
        mac.AppendData(position);
        return mac.GetHashAndReset();
    }
}
