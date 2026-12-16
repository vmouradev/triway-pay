using System.Security.Cryptography;

namespace Triway.Pay.Modules.Audit;

public interface IAuditCommitmentKey
{
    byte[] HmacSha256(ReadOnlySpan<byte> input);
}

public sealed class DevelopmentCommitmentKey : IAuditCommitmentKey
{
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);

    public byte[] HmacSha256(ReadOnlySpan<byte> input) => HMACSHA256.HashData(key, input);
}
