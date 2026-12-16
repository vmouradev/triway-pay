namespace Triway.Pay.Modules.Vaep;

public static class OfflineVerifier
{
    internal static bool ValidMetadata(AuthorizationReceipt r) =>
        r.Algorithm == "ES256" && r.Kid is { Length: > 0 and <= 64 } &&
        r.Kid.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') &&
        r.IntentDigest is { Length: 64 } && r.IntentDigest.All(char.IsAsciiHexDigitUpper) &&
        (r.Approval == null || r.Approval.IntentDigest == r.IntentDigest);

    public static Reason? Check(AuthorizationReceipt receipt, IReceiptVerifier verifier)
    {
        try
        {
            if (!ValidMetadata(receipt) || receipt.Algorithm != verifier.Algorithm ||
                receipt.Signature is not { Length: 128 } || !receipt.Signature.All(char.IsAsciiHexDigitUpper) ||
                !verifier.Verify(receipt.Actor.TenantId, receipt.Kid, Canonical.Payload(receipt), Convert.FromHexString(receipt.Signature)))
                return Reason.InvalidSignature;
            return verifier.IsKnown(receipt.Actor.TenantId, receipt.Kid) ? null : Reason.UnknownKey;
        }
        catch (Exception)
        {
            return Reason.InvalidSignature;
        }
    }
}
