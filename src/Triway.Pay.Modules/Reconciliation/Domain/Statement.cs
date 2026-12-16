using System.Collections.Immutable;

namespace Triway.Pay.Modules.Reconciliation.Domain;

public enum ImportFailure
{
    InvalidTenant, TenantMismatch, ByteLimit, RowLimit, FieldLimit, Encoding, Header, MissingRows,
    MalformedRow, InvalidPeriod, InvalidAmount, InconsistentMetadata, TotalMismatch,
    PeriodTooLong, CandidateLimit
}

public sealed record ImportError(ImportFailure Failure, int Line);

public enum LineType { Credit, Debit }

public sealed record EvidenceRef(string StatementId, int? Line);

public sealed record StatementLine(string Reference, DateOnly Date, string Currency, long AmountMinor,
    EvidenceRef Evidence)
{
    public LineType Type => AmountMinor > 0 ? LineType.Credit : LineType.Debit;
}

public sealed class Statement
{
    internal static Result<Statement, ImportError> Create(Guid tenantId, string fingerprint, string provider,
        DateOnly from, DateOnly to, ImmutableArray<StatementLine> lines, ImmutableDictionary<string, long> totals)
    {
        foreach (var group in lines.GroupBy(line => line.Currency, StringComparer.Ordinal))
        {
            Int128 sum = 0;
            foreach (var line in group)
                sum += line.AmountMinor;
            if (sum != totals[group.Key])
                return Result<Statement, ImportError>.Failure(new(ImportFailure.TotalMismatch, group.First().Evidence.Line!.Value));
        }

        return Result<Statement, ImportError>.Success(new(tenantId, fingerprint, provider, from, to, lines, totals));
    }

    private Statement(Guid tenantId, string fingerprint, string provider, DateOnly from, DateOnly to,
        ImmutableArray<StatementLine> lines, ImmutableDictionary<string, long> totals)
    {
        TenantId = tenantId;
        Fingerprint = fingerprint;
        Provider = provider;
        From = from;
        To = to;
        Lines = lines;
        DeclaredTotals = totals;
    }

    public Guid TenantId { get; }
    public string Fingerprint { get; }
    public string StatementId => Fingerprint;
    public string Provider { get; }
    public DateOnly From { get; }
    public DateOnly To { get; }
    public ImmutableArray<StatementLine> Lines { get; }
    public ImmutableDictionary<string, long> DeclaredTotals { get; }
    public IEnumerable<string> Currencies => DeclaredTotals.Keys.Order(StringComparer.Ordinal);
}

public sealed class StatementImports
{
    private readonly Guid tenantId;
    private readonly ImmutableDictionary<string, Statement> statements;

    public StatementImports(Guid tenantId) : this(tenantId, ImmutableDictionary<string, Statement>.Empty) { }

    private StatementImports(Guid tenantId, ImmutableDictionary<string, Statement> statements)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        this.tenantId = tenantId;
        this.statements = statements;
    }

    public IEnumerable<Statement> Statements => statements.Values;

    public Result<StatementImports, ImportFailure> Add(Statement statement)
    {
        if (statement.TenantId != tenantId)
            return Result<StatementImports, ImportFailure>.Failure(ImportFailure.TenantMismatch);
        return Result<StatementImports, ImportFailure>.Success(statements.ContainsKey(statement.StatementId)
            ? this
            : new(tenantId, statements.Add(statement.StatementId, statement)));
    }
}
