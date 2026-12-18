using System.Security.Cryptography;

namespace Triway.Pay.Modules.Audit;

public interface IAuditCommitmentKey
{
    byte[] HmacSha256(ReadOnlySpan<byte> input);
}

public sealed class DevelopmentCommitmentKey : IAuditCommitmentKey
{
    private readonly byte[] key;

    public DevelopmentCommitmentKey() => key = RandomNumberGenerator.GetBytes(32);

    public DevelopmentCommitmentKey(ReadOnlySpan<byte> material)
    {
        if (material.Length != 32)
            throw new ArgumentException("Commitment key must be 32 bytes.", nameof(material));
        key = material.ToArray();
    }

    public byte[] HmacSha256(ReadOnlySpan<byte> input) => HMACSHA256.HashData(key, input);
}
