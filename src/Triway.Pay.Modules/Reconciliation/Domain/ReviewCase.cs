using System.Globalization;
using System.Collections.Immutable;

namespace Triway.Pay.Modules.Reconciliation.Domain;

public enum ReviewState { Discrepancy, InReview, Resolved }
public enum Resolution { Aprovado, Rejeitado }
public enum ReviewError { InvalidTransition, InvalidActor, InvalidReason, InvalidAdjustment, SelfApproval }

public sealed record Adjustment(long AmountMinor, string Currency, string Reason, string Approver, CaseId Case, EvidenceRef Evidence);
public sealed record ReviewAudit(ReviewState From, ReviewState To, string Actor, Resolution? Decision,
    string? Reason, CaseId Case, EvidenceRef Evidence);

public sealed class ReviewCase
{
    public ReviewCase(Discrepancy discrepancy)
    {
        Discrepancy = discrepancy ?? throw new ArgumentNullException(nameof(discrepancy));
        State = ReviewState.Discrepancy;
        History = [];
    }

    private ReviewCase(ReviewCase previous, ReviewAudit audit, Adjustment? adjustment)
    {
        Discrepancy = previous.Discrepancy;
        State = audit.To;
        History = previous.History.Add(audit);
        Adjustment = adjustment;
    }

    public Discrepancy Discrepancy { get; }
    public ReviewState State { get; }
    public ImmutableArray<ReviewAudit> History { get; }
    public Adjustment? Adjustment { get; }

    public Result<ReviewCase, ReviewError> Start(string actor) => Transition(actor, null);

    public Result<ReviewCase, ReviewError> Reject(string actor) => Transition(actor, Resolution.Rejeitado);

    public Result<ReviewCase, ReviewError> Approve(string actor, string reason, long amountMinor, string currency) =>
        Transition(actor, Resolution.Aprovado, new(amountMinor, currency, reason, actor, Discrepancy.Id, Discrepancy.Evidence));

    private Result<ReviewCase, ReviewError> Transition(string actor, Resolution? decision, Adjustment? adjustment = null)
    {
        var required = decision is null ? ReviewState.Discrepancy : ReviewState.InReview;
        if (State != required) return Fail(ReviewError.InvalidTransition);
        if (!ValidText(actor)) return Fail(ReviewError.InvalidActor);
        if (adjustment is not null)
        {
            if (!ValidText(adjustment.Reason)) return Fail(ReviewError.InvalidReason);
            // A payment without statement line has nothing to adjust against: it can only be rejected.
            if (adjustment.AmountMinor == 0 || Discrepancy.Kind == DiscrepancyKind.CandidatoSemLinha ||
                !Discrepancy.Lines.Any(l => l.Currency == adjustment.Currency) &&
                !Discrepancy.Candidates.Any(c => c.Currency == adjustment.Currency))
                return Fail(ReviewError.InvalidAdjustment);
            // A value difference is settled by exactly that difference (statement minus ledger); other kinds are explicit proposals.
            if (Discrepancy.Kind == DiscrepancyKind.ValorDivergente &&
                (Discrepancy.Lines.Length != 1 || Discrepancy.Candidates.Length != 1 ||
                 !TryDifference(Discrepancy.Lines[0].AmountMinor, Discrepancy.Candidates[0].AmountMinor, out var difference) ||
                 adjustment.AmountMinor != difference || adjustment.Currency != Discrepancy.Lines[0].Currency))
                return Fail(ReviewError.InvalidAdjustment);
        }

        // Segregation of duties: the actor who started the review cannot approve it.
        if (decision == Resolution.Aprovado && History.Length > 0 && History[0].Actor == actor)
            return Fail(ReviewError.SelfApproval);

        var next = decision is null ? ReviewState.InReview : ReviewState.Resolved;
        var audit = new ReviewAudit(State, next, actor, decision, adjustment?.Reason, Discrepancy.Id, Discrepancy.Evidence);
        return Result<ReviewCase, ReviewError>.Success(new(this, audit, adjustment));
    }

    private static bool TryDifference(long statement, long ledger, out long difference)
    {
        try
        {
            difference = checked(statement - ledger);
            return true;
        }
        catch (OverflowException)
        {
            difference = 0;
            return false;
        }
    }

    private static bool ValidText(string text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= 200 && !text.Any(c =>
            char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate);

    private static Result<ReviewCase, ReviewError> Fail(ReviewError error) =>
        Result<ReviewCase, ReviewError>.Failure(error);
}
