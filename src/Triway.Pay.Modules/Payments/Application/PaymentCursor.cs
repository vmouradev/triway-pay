using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

internal sealed class PaymentCursor
{
    private const int GuidBytes = 16;
    private const int PositionBytes = sizeof(long) + GuidBytes;
    private const int TokenBytes = PositionBytes + HMACSHA256.HashSizeInBytes;
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(HMACSHA256.HashSizeInBytes);

    public string Encode(TenantId tenant, PaymentState? state, PaymentSummary last)
    {
        Span<byte> token = stackalloc byte[TokenBytes];
        BinaryPrimitives.WriteInt64BigEndian(token, last.CreatedAt.UtcTicks);
        last.Id.TryWriteBytes(token[sizeof(long)..PositionBytes]);
        Sign(tenant, state, token[..PositionBytes]).CopyTo(token[PositionBytes..]);
        return Base64Url.EncodeToString(token);
    }

    public PaymentPosition? Decode(TenantId tenant, PaymentState? state, string cursor)
    {
        Span<byte> token = stackalloc byte[TokenBytes];
        if (cursor.Length != Base64Url.GetEncodedLength(TokenBytes)
            || !Base64Url.TryDecodeFromChars(cursor, token, out var length) || length != TokenBytes
            || Base64Url.EncodeToString(token) != cursor
            || !CryptographicOperations.FixedTimeEquals(token[PositionBytes..], Sign(tenant, state, token[..PositionBytes])))
            return null;

        var ticks = BinaryPrimitives.ReadInt64BigEndian(token);
        var id = new Guid(token[sizeof(long)..PositionBytes]);
        return new(new DateTimeOffset(ticks, TimeSpan.Zero), id);
    }

    private byte[] Sign(TenantId tenant, PaymentState? state, ReadOnlySpan<byte> position)
    {
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _key);
        mac.AppendData(Encoding.ASCII.GetBytes($"payments:v1:{tenant.Value:N}:{state}:"));
        mac.AppendData(position);
        return mac.GetHashAndReset();
    }
}
