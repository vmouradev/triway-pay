using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Application;

public sealed class ImportStatement(IStatementReader reader, IReconciliationStore store,
    IReconciliationCandidateSource source)
{
    public Task<Result<ImportReceipt, ImportError>> ExecuteAsync(Guid tenant, Guid actor,
        ReadOnlyMemory<byte> bytes, CancellationToken ct) =>
        reader.Read(tenant, bytes.Span).Switch(
            async statement =>
            {
                // A replay returns the stored receipt first: no lookup, no new limits, no changed result (ADR 031).
                if (await store.FindImportAsync(tenant, statement.Fingerprint, ct) is { } existing)
                    return Result<ImportReceipt, ImportError>.Success(existing);
                if (statement.To.DayNumber - statement.From.DayNumber + 1 > CandidateLimits.MaxPeriodDays)
                    return Result<ImportReceipt, ImportError>.Failure(new(ImportFailure.PeriodTooLong, 1));

                var candidates = await source.ListAsync(tenant, statement.Provider, statement.From, statement.To,
                    CandidateLimits.MaxCandidates + 1, ct);
                if (candidates.Count > CandidateLimits.MaxCandidates)
                    return Result<ImportReceipt, ImportError>.Failure(new(ImportFailure.CandidateLimit, 1));

                // A failure here is a defect in the source (foreign tenant or malformed candidate): abort, write nothing.
                var matching = Matcher.Run(statement, candidates).Switch(
                    result => result,
                    failure => throw new InvalidOperationException($"Candidate source returned invalid data: {failure}."));
                var reviews = matching.Cases.Select(c => new ReviewCase(c).Start(actor.ToString("N")).Value).ToArray();
                var receipt = await store.ImportAsync(statement, actor, reviews, ct);
                return Result<ImportReceipt, ImportError>.Success(receipt);
            },
            error => Task.FromResult(Result<ImportReceipt, ImportError>.Failure(error)));
}
