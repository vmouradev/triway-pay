using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Application;

public sealed record ImportReceipt(string StatementId, int LineCount, int CaseCount);
public sealed record CaseSummary(Guid Id, string StatementId, string Reference, string Kind, string State,
    string? Decision, long? AmountMinor, string? Currency);
public sealed record ReviewInput(CaseId Case, Guid ImportedBy, DiscrepancyKind Kind, StatementLine[] Lines,
    LedgerCandidate[]? Candidates = null);
public sealed record DecisionData(string Decision, string? Reason, long? AmountMinor, string? Currency);

public enum ResolveOutcome
{
    Resolved, Conflict, LineAlreadyAdjusted, OverLimit, CurrencyMismatch, AboveLineAmount, LineAmountOutOfRange
}

public interface IReconciliationStore
{
    Task<ImportReceipt?> FindImportAsync(Guid tenant, string fingerprint, CancellationToken ct);
    Task<ImportReceipt> ImportAsync(Statement statement, Guid actor, ReviewCase[] reviews, CancellationToken ct);
    Task<List<CaseSummary>> ListAsync(Guid tenant, string? state, Guid? after, int take, CancellationToken ct);
    Task<ReviewInput?> FindAsync(Guid tenant, Guid id, CancellationToken ct);
    Task<ResolveOutcome> ResolveAsync(Guid tenant, Guid id, Guid actor, ReviewCase resolved, AdjustmentLimit limit,
        CancellationToken ct);
}
