using static Triway.Pay.Modules.Audit.Canonical;

namespace Triway.Pay.Modules.Audit;

public interface ICheckpointSigner
{
    string KeyId { get; }
    byte[] PublicKey { get; }
    byte[] Sign(ReadOnlySpan<byte> message);
}

public sealed record Checkpoint(string LogId, int Size, string Root, DateTimeOffset Time,
    int FormatVersion, string Algorithm, string KeyId, string Signature)
{
    private const string Context = "Triway.Pay.Audit.Checkpoint.v1\0";
    private const string Suite = "ECDSA-P256-SHA256-P1363";

    public static Checkpoint Create(string logId, int size, string root, DateTimeOffset time,
        ICheckpointSigner signer)
    {
        var body = new Checkpoint(logId, size, root, time, Canonical.Version, Suite, signer.KeyId, "");
        return body with { Signature = Convert.ToBase64String(signer.Sign(body.SigningBytes())) };
    }

    internal byte[] SigningBytes()
    {
        if (Size < 0 || !MerkleHash.Valid(Root) || Size == 0 && !MerkleHash.Matches(MerkleHash.Empty, Root)
            || FormatVersion != Canonical.Version || Algorithm != Suite)
            throw new ArgumentException("Invalid checkpoint body.");

        return Encode($$"""{{Context}}{"algorithm":"{{Suite}}","formatVersion":{{Canonical.Version}},"keyId":{{Quote(KeyId)}},"logId":{{Quote(LogId)}},"root":"{{Root}}","size":{{Size}},"time":"{{Timestamp(Time)}}"}""");
    }
}
