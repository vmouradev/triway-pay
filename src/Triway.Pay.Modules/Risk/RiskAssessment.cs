using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Triway.Pay.Modules.Risk;

public enum RiskLevel { Allow, Review, Block }

public sealed class RiskAssessment
{
    public Guid TenantId { get; }
    public Guid SubjectId { get; }
    public int Score { get; }
    public RiskLevel Level { get; }
    public ImmutableArray<RiskSignal> Signals { get; }
    public string PolicyVersion { get; }
    public string PolicyFingerprint { get; }
    public DateTimeOffset EvaluatedAt { get; }
    public string Digest { get; }

    internal RiskAssessment(RiskIdentity identity, RiskPolicy policy, DateTimeOffset evaluatedAt,
        IEnumerable<RiskSignal?> signals)
    {
        TenantId = identity.TenantId;
        SubjectId = identity.SubjectId;
        Signals = signals.OfType<RiskSignal>().OrderBy(x => x.Code, StringComparer.Ordinal).ToImmutableArray();
        Score = Math.Min(100, Signals.Sum(x => x.Contribution));
        Level = (Signals.Any(s => s.Rule == RiskRule.Quota), Score >= policy.ReviewAt) switch
        {
            (true, _) => RiskLevel.Block,
            (false, true) => RiskLevel.Review,
            (false, false) => RiskLevel.Allow
        };
        PolicyVersion = policy.Version;
        PolicyFingerprint = policy.Fingerprint;
        EvaluatedAt = evaluatedAt;
        Digest = ComputeDigest();
    }

    private string ComputeDigest()
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8);
        writer.Write("risk-assessment-v1");
        writer.Write(TenantId.ToString("N"));
        writer.Write(SubjectId.ToString("N"));
        writer.Write(Score);
        writer.Write(Level.ToString());
        writer.Write(PolicyVersion);
        writer.Write(PolicyFingerprint);
        writer.Write(EvaluatedAt.UtcTicks);
        writer.Write(Signals.Length);
        foreach (var signal in Signals)
        {
            writer.Write(signal.Code);
            writer.Write(signal.Rule.ToString());
            writer.Write(signal.Severity.ToString());
            writer.Write(signal.Contribution);
            writer.Write(signal.Explanation);
        }
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }
}
