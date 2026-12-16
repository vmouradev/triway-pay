using System.Security.Cryptography;
using static Triway.Pay.Modules.Audit.VerificationResult;

namespace Triway.Pay.Modules.Audit;

public enum VerificationResult
{
    InvalidEventEncoding, InclusionFailed, SignatureInvalid, UnknownKey,
    LogMismatch, CheckpointRollback, ConsistencyFailed, Valid
}

public static class OfflineVerifier
{
    public static VerificationResult Verify(ReadOnlySpan<byte> eventBytes, Proof? inclusion,
        Checkpoint? checkpoint, IReadOnlyDictionary<string, byte[]> keys,
        Checkpoint? lastTrusted = null, Proof? consistency = null)
    {
        var audit = Canonical.Read<AuditEvent>(eventBytes, e => e.Encode());
        if (audit == null)
            return InvalidEventEncoding;
        if (checkpoint == null)
            return SignatureInvalid;
        var signature = Authenticate(checkpoint, keys);
        if (signature != Valid)
            return signature;
        if (audit.LogId != checkpoint.LogId || lastTrusted != null && lastTrusted.LogId != checkpoint.LogId)
            return LogMismatch;

        if (lastTrusted != null)
        {
            if (checkpoint.Size < lastTrusted.Size || checkpoint.Time < lastTrusted.Time)
                return CheckpointRollback;
            if (consistency == null || consistency.Position != lastTrusted.Size || consistency.Size != checkpoint.Size
                || !consistency.VerifyConsistency(lastTrusted.Root, checkpoint.Root))
                return ConsistencyFailed;
        }
        else if (consistency != null)
            return ConsistencyFailed;

        return inclusion != null && inclusion.Size == checkpoint.Size
            && inclusion.VerifyInclusion(eventBytes, checkpoint.Root) ? Valid : InclusionFailed;
    }

    private static VerificationResult Authenticate(Checkpoint checkpoint, IReadOnlyDictionary<string, byte[]> keys)
    {
        const int signatureBytes = 64;
        const int base64Length = ((signatureBytes + 2) / 3) * 4;
        const int maxSpkiBytes = 256;
        try
        {
            var message = checkpoint.SigningBytes();
            if (keys == null || !keys.TryGetValue(checkpoint.KeyId, out var spki))
                return UnknownKey;
            Span<byte> signature = stackalloc byte[signatureBytes];
            if (spki is not { Length: > 0 and <= maxSpkiBytes }
                || checkpoint.Signature is not { Length: base64Length }
                || !Convert.TryFromBase64String(checkpoint.Signature, signature, out int written)
                || written != signatureBytes || Convert.ToBase64String(signature) != checkpoint.Signature)
                return SignatureInvalid;

            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out int consumed);
            if (consumed != spki.Length || key.ExportParameters(false).Curve.Oid?.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
                return SignatureInvalid;

            return key.VerifyData(message, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation) ? Valid : SignatureInvalid;
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException or NotSupportedException)
        {
            return SignatureInvalid;
        }
    }
}
