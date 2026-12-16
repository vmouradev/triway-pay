using System.Collections.Immutable;

namespace Triway.Pay.Modules.Reconciliation.Domain;

public sealed record LedgerCandidate(Guid TenantId, string Reference, string Currency, long AmountMinor, DateOnly Date);

public enum MatchRule { ReferenceCurrencyAmount }
public enum MatchFailure { TenantMismatch, InvalidCandidate }
public enum DiscrepancyKind
{
    LinhaSemCandidato, CandidatoSemLinha, ValorDivergente, MoedaDivergente, Ambiguo, DuplicadaNoExtrato
}

public sealed record Match(StatementLine Line, LedgerCandidate Candidate)
{
    public MatchRule Rule => MatchRule.ReferenceCurrencyAmount;
    public int ConfidencePercent => 100;
}

public sealed record CaseId(Guid TenantId, string StatementId, string Reference);

public sealed class Discrepancy
{
    internal Discrepancy(CaseId id, DiscrepancyKind kind,
        ImmutableArray<StatementLine> lines, ImmutableArray<LedgerCandidate> candidates)
    {
        TenantId = id.TenantId;
        Reference = id.Reference;
        Kind = kind;
        Lines = lines;
        Candidates = candidates;
        Evidence = lines.Length == 1 ? lines[0].Evidence : new(id.StatementId, null);
    }

    public CaseId Id => new(TenantId, Evidence.StatementId, Reference);
    public Guid TenantId { get; }
    public string Reference { get; }
    public DiscrepancyKind Kind { get; }
    public ImmutableArray<StatementLine> Lines { get; }
    public ImmutableArray<LedgerCandidate> Candidates { get; }
    public EvidenceRef Evidence { get; }
}

public sealed record MatchingResult(ImmutableArray<Match> Matches, ImmutableArray<Discrepancy> Cases);

public static class Matcher
{
    public static Result<MatchingResult, MatchFailure> Run(Statement statement, IEnumerable<LedgerCandidate> candidates)
    {
        var snapshot = candidates.ToArray();
        if (snapshot.Any(c => c is null || c.TenantId != statement.TenantId))
            return Result<MatchingResult, MatchFailure>.Failure(MatchFailure.TenantMismatch);
        if (snapshot.Any(c => string.IsNullOrWhiteSpace(c.Reference) || c.AmountMinor == 0 ||
            c.Currency is not { Length: 3 } || !c.Currency.All(char.IsAsciiLetterUpper)))
            return Result<MatchingResult, MatchFailure>.Failure(MatchFailure.InvalidCandidate);

        var actual = statement.Lines.ToLookup(l => l.Reference, StringComparer.Ordinal);
        var expected = snapshot.ToLookup(c => c.Reference, StringComparer.Ordinal);
        var references = actual.Select(g => g.Key).Union(expected.Select(g => g.Key), StringComparer.Ordinal);
        var matches = ImmutableArray.CreateBuilder<Match>();
        var cases = ImmutableArray.CreateBuilder<Discrepancy>();

        foreach (var reference in references.Order(StringComparer.Ordinal))
        {
            var lines = actual[reference].OrderBy(l => l.Currency, StringComparer.Ordinal)
                .ThenBy(l => l.AmountMinor).ThenBy(l => l.Date).ThenBy(l => l.Evidence.Line).ToImmutableArray();
            var options = expected[reference].OrderBy(c => c.Currency, StringComparer.Ordinal)
                .ThenBy(c => c.AmountMinor).ThenBy(c => c.Date).ToImmutableArray();
            var kind = Classify(lines, options);
            if (kind.HasValue)
                cases.Add(new(new(statement.TenantId, statement.StatementId, reference), kind.Value, lines, options));
            else
                matches.Add(new(lines[0], options[0]));
        }

        return Result<MatchingResult, MatchFailure>.Success(new(matches.ToImmutable(), cases.ToImmutable()));
    }

    private static DiscrepancyKind? Classify(ImmutableArray<StatementLine> lines, ImmutableArray<LedgerCandidate> options)
    {
        if (lines.Length > 1) return DiscrepancyKind.DuplicadaNoExtrato;
        if (lines.IsEmpty) return DiscrepancyKind.CandidatoSemLinha;
        if (options.Length > 1) return DiscrepancyKind.Ambiguo;
        if (options.IsEmpty) return DiscrepancyKind.LinhaSemCandidato;
        if (lines[0].Currency != options[0].Currency) return DiscrepancyKind.MoedaDivergente;
        if (lines[0].AmountMinor != options[0].AmountMinor) return DiscrepancyKind.ValorDivergente;
        return null;
    }
}
