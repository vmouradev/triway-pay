using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Application;

public static class CandidateLimits
{
    /// <summary>Longest statement period accepted, in days, counting both ends.</summary>
    public const int MaxPeriodDays = 93;

    /// <summary>Most candidates one import may match against. More is refused before any write.</summary>
    public const int MaxCandidates = 10_000;
}

/// <summary>Read-only source of ledger expectations for one tenant, provider and inclusive date period.</summary>
public interface IReconciliationCandidateSource
{
    /// <summary>Returns at most <paramref name="limit"/> candidates; the caller asks for one more than it accepts.</summary>
    Task<IReadOnlyList<LedgerCandidate>> ListAsync(Guid tenant, string provider, DateOnly from, DateOnly to,
        int limit, CancellationToken ct);
}

/// <summary>Maps the provider code of a statement to the tenant's payment provider accounts.</summary>
public interface IProviderAccountDirectory
{
    IReadOnlyList<Guid> AccountsFor(Guid tenant, string provider);
}
