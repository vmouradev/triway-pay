using static Triway.Pay.Modules.Audit.Canonical;

namespace Triway.Pay.Modules.Audit;

public sealed record AuditEvent(string LogId, string Tenant, long Seq, string EventId, string Type,
    int SchemaVersion, DateTimeOffset OccurredAt, string ContentCommitment, int FormatVersion = Canonical.Version)
{
    private const long MaxSafeInteger = (1L << 53) - 1;
    private static readonly System.Text.RegularExpressions.Regex Token =
        new("^[A-Za-z0-9._:-]{1,256}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.ExplicitCapture);

    public static byte[] LeafHash(ReadOnlySpan<byte> bytes) => Convert.FromHexString(MerkleHash.Leaf(bytes));

    public byte[] Encode()
    {
        if (FormatVersion != Canonical.Version || SchemaVersion <= 0 || Seq is <= 0 or > MaxSafeInteger
            || !MerkleHash.Valid(ContentCommitment))
            throw new ArgumentException("Invalid event version, sequence or HMAC-SHA256 commitment.");
        // Identifiers are opaque tokens, never free text: keeps PII and ambiguous Unicode out of the log.
        if (!Token.IsMatch(LogId) || !Token.IsMatch(Tenant) || !Token.IsMatch(EventId) || !Token.IsMatch(Type))
            throw new ArgumentException("Identifiers must be 1 to 256 characters of A-Z, a-z, 0-9, dot, underscore, colon or hyphen.");
        try
        {
            return Canonical.Encode($$"""{"contentCommitment":"{{ContentCommitment}}","eventId":{{Quote(EventId)}},"formatVersion":{{Canonical.Version}},"logId":{{Quote(LogId)}},"occurredAt":"{{Timestamp(OccurredAt)}}","schemaVersion":{{SchemaVersion}},"seq":{{Seq}},"tenant":{{Quote(Tenant)}},"type":{{Quote(Type)}}}""");
        }
        catch (System.Text.EncoderFallbackException error)
        {
            throw new ArgumentException("Invalid Unicode.", error);
        }
    }
}
