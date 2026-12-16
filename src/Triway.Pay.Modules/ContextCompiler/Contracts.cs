using System.Collections.Immutable;

namespace Triway.Pay.Modules.ContextCompiler;

// Supplied only by the authenticated boundary, never deserialized from a query.
public sealed record AuthenticatedPrincipal(string Subject, string TenantId);

public sealed record CompileRequest(string RequestId, AuthenticatedPrincipal Principal, string Purpose,
    string Query, ImmutableArray<string> AllowedSources, int TokenBudget, string PolicyVersion,
    DateTimeOffset CreatedAt, int TopK = 5)
{
    public string TenantId => Principal.TenantId;
}

public sealed record Chunk(string TenantId, string SourceId, string Version, string ChunkId,
    string Locator, string Provenance, string Text);

public interface IEvidenceSource
{
    string CorpusVersion { get; }
    bool CanRead(AuthenticatedPrincipal principal, string purpose, string policyVersion, string sourceId);
    IEnumerable<Chunk> Read(AuthenticatedPrincipal principal, string purpose, string policyVersion,
        string corpusVersion, string sourceId);
}

public sealed record Evidence(string SourceId, string Version, string ChunkId, string Locator,
    string Provenance, string RedactedText, string Digest, decimal RetrievalScore)
{
    public string TrustLabel => "untrusted";
}

public sealed record Citation(string SourceId, string ChunkId, string Version);
public sealed record Claim(string Text, bool Critical, ImmutableArray<Citation> Citations);

public sealed class ContextBundle
{
    internal ContextBundle(string bundleId, string tenantId, string policyVersion, string corpusVersion,
        string retrievalVersion, ImmutableArray<Evidence> evidence, ImmutableArray<string> excludedReasons,
        DateTimeOffset createdAt, string digest)
    {
        BundleId = bundleId;
        TenantId = tenantId;
        PolicyVersion = policyVersion;
        CorpusVersion = corpusVersion;
        RetrievalVersion = retrievalVersion;
        Evidence = evidence;
        ExcludedReasons = excludedReasons;
        CreatedAt = createdAt;
        Digest = digest;
    }

    public string BundleId { get; }
    public string TenantId { get; }
    public string PolicyVersion { get; }
    public string CorpusVersion { get; }
    public string RetrievalVersion { get; }
    public ImmutableArray<Evidence> Evidence { get; }
    public ImmutableArray<string> ExcludedReasons { get; }
    public DateTimeOffset CreatedAt { get; }
    public string Digest { get; }
}

public abstract record CompileResult
{
    private CompileResult() { }

    public sealed record Compiled(ContextBundle Bundle) : CompileResult;
    public sealed record Denied : CompileResult
    {
        public string Reason => "access_denied";
    }
    public sealed record InsufficientEvidence : CompileResult;
    public sealed record InvalidRequest : CompileResult;

    public T Match<T>(Func<ContextBundle, T> compiled, Func<string, T> denied,
        Func<T> insufficientEvidence, Func<T> invalidRequest)
    {
        switch (this)
        {
            case Compiled success: return compiled(success.Bundle);
            case Denied failure: return denied(failure.Reason);
            case InsufficientEvidence: return insufficientEvidence();
            case InvalidRequest: return invalidRequest();
        }
        throw new System.Diagnostics.UnreachableException();
    }
}
