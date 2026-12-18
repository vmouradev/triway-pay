using System.Security.Cryptography;
using System.Text;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public static class PaymentIdentity
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public static Guid For(TenantId tenantId, string operation, string idempotencyKey)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Utf8);
        writer.Write(tenantId.Value.ToByteArray(bigEndian: true));
        writer.Write(operation);
        writer.Write(idempotencyKey);

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length), digest);
        digest[6] = (byte)((digest[6] & 0x0f) | 0x80);
        digest[8] = (byte)((digest[8] & 0x3f) | 0x80);
        return new Guid(digest[..16], bigEndian: true);
    }
}
