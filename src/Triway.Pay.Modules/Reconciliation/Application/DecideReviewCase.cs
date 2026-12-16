using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Application;

public enum DecisionOutcome { Resolved, Missing, Invalid, SelfApproval, Conflict, OverLimit, LineAlreadyAdjusted,
    CurrencyMismatch, AboveLineAmount, LineAmountOutOfRange }

public sealed class DecideReviewCase(IReconciliationStore store, AdjustmentLimit limit)
{
    public async Task<DecisionOutcome> ExecuteAsync(Guid tenant, Guid actor, Guid id, DecisionData input, CancellationToken ct)
    {
        var snapshot = await store.FindAsync(tenant, id, ct);
        if (snapshot is null)
            return DecisionOutcome.Missing;

        var discrepancy = new Discrepancy(snapshot.Case, snapshot.Kind, [.. snapshot.Lines],
            [.. snapshot.Candidates ?? []]);
        var review = new ReviewCase(discrepancy).Start(snapshot.ImportedBy.ToString("N")).Value;
        var author = actor.ToString("N");
        var result = input switch
        {
            ("Rejeitado", null, null, null) => review.Reject(author),
            ("Aprovado", string reason, long amount, string currency) => review.Approve(author, reason, amount, currency),
            _ => Result<ReviewCase, ReviewError>.Failure(ReviewError.InvalidAdjustment)
        };
        return await result.Switch(
            // The store applies limit, currency and line-amount checks only to a new transition, so an identical
            // replay of an already resolved decision stays idempotent even after the limit was lowered.
            async resolved => await store.ResolveAsync(tenant, id, actor, resolved, limit, ct) switch
            {
                ResolveOutcome.Resolved => DecisionOutcome.Resolved,
                ResolveOutcome.LineAlreadyAdjusted => DecisionOutcome.LineAlreadyAdjusted,
                ResolveOutcome.OverLimit => DecisionOutcome.OverLimit,
                ResolveOutcome.CurrencyMismatch => DecisionOutcome.CurrencyMismatch,
                ResolveOutcome.AboveLineAmount => DecisionOutcome.AboveLineAmount,
                ResolveOutcome.LineAmountOutOfRange => DecisionOutcome.LineAmountOutOfRange,
                _ => DecisionOutcome.Conflict
            },
            error => Task.FromResult(error == ReviewError.SelfApproval
                ? DecisionOutcome.SelfApproval : DecisionOutcome.Invalid));
    }
}
