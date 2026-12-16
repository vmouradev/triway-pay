namespace Triway.Pay.Modules.Vaep;

public sealed class VaepPolicy
{
    public int Version { get; }
    public int MaxCount { get; }
    public long MaxAmountMinor { get; }

    public VaepPolicy(int version, int maxCount, long maxAmountMinor)
    {
        if (version <= 0) throw new ArgumentOutOfRangeException(nameof(version));
        if (maxCount is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(maxCount));
        if (maxAmountMinor is < 1 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(maxAmountMinor));
        (Version, MaxCount, MaxAmountMinor) = (version, maxCount, maxAmountMinor);
    }

    public PolicyDecision Evaluate(ExecutionIntent intent, Approval? approval)
    {
        var p = intent.Parameters;
        switch (intent.Tool)
        {
            case Tool.Inspect:
                if (p.Count is not > 0 || p.Count > MaxCount || p.Currency != null || p.AmountMinor != null)
                    return PolicyDecision.Deny(Reason.InvalidParameters);
                if (approval != null) return PolicyDecision.Deny(Reason.InvalidApproval);
                return PolicyDecision.Allowed;
            case Tool.Propose:
                if (p.Count != null || p.Currency != Currency.Brl ||
                    p.AmountMinor is not > 0 || p.AmountMinor > MaxAmountMinor)
                    return PolicyDecision.Deny(Reason.InvalidParameters);
                if (approval == null) return new(Decision.RequiresApproval, Reason.ApprovalRequired);
                if (!approval.Human.Valid || approval.Human.TenantId != intent.Actor.TenantId ||
                    approval.Human == intent.Actor || approval.IntentDigest != intent.Digest)
                    return PolicyDecision.Deny(Reason.InvalidApproval);
                return PolicyDecision.Allowed;
            default:
                return PolicyDecision.Deny(Reason.UnknownTool);
        }
    }
}
