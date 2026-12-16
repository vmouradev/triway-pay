using System.Collections.Immutable;
using System.Text;
using static Triway.Pay.Modules.ContextCompiler.CompileResult;

namespace Triway.Pay.Modules.ContextCompiler;

/// <summary>
/// Compiles authorized evidence. Hard limits bound the work per request. The evidence source (outside this module)
/// must translate its own failures (network, database, cancellation) into <see cref="EvidenceUnavailableException"/>.
/// </summary>
public sealed class Compiler(IEvidenceSource source)
{
    private const int MaxQueryLength = 512;
    private const int MaxTerms = 32;
    private const int MaxAllowedSources = 32;
    private const int MaxChunks = 5_000;

    private readonly Dictionary<string, ImmutableArray<Evidence>> cache = new();

    public CompileResult Compile(CompileRequest request)
    {
        if (Check(request) is { } failure)
            return failure;

        if (request.Query.Length > MaxQueryLength || request.AllowedSources.Length > MaxAllowedSources ||
            SensitiveData.Contains(request.Query))
            return new InvalidRequest();

        var terms = LexicalSearch.Tokens(request.Query).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (terms.Length == 0 || terms.Length > MaxTerms)
            return new InvalidRequest();

        return WithSource(() =>
        {
            var allowed = request.AllowedSources.Distinct().Where(id => Authorized(request, id))
                .Order(StringComparer.Ordinal).ToArray();
            if (allowed.Length == 0)
                return new Denied();

            var corpus = source.CorpusVersion;
            if (string.IsNullOrWhiteSpace(corpus) || SensitiveData.Contains(corpus))
                return new InsufficientEvidence();

            var ranked = Retrieve(request, corpus, allowed, terms);
            var selected = ImmutableArray.CreateBuilder<Evidence>();
            var excluded = new SortedSet<string>(StringComparer.Ordinal);
            var remaining = request.TokenBudget;
            foreach (var item in ranked)
            {
                if (!Authorized(request, item.SourceId))
                {
                    excluded.Add("access_changed");
                    continue;
                }
                if (selected.Count == request.TopK)
                    break;

                var cost = Encoding.UTF8.GetByteCount(item.RedactedText);
                if (cost > remaining)
                {
                    excluded.Add("token_budget");
                    continue;
                }
                selected.Add(item);
                remaining -= cost;
            }

            if (selected.Count == 0)
                return new InsufficientEvidence();
            return new Compiled(Canonical.Bundle(request, corpus, selected.ToImmutable(), [.. excluded]));
        });
    }

    private ImmutableArray<Evidence> Retrieve(CompileRequest request, string corpus, string[] allowed, string[] terms)
    {
        var key = Canonical.Hash(request.TenantId, request.Principal.Subject, request.Purpose, request.PolicyVersion,
            corpus, LexicalSearch.Version, allowed, terms);
        lock (cache)
        {
            if (cache.TryGetValue(key, out var cached))
                return cached;
        }

        var chunks = allowed.SelectMany(id => source.Read(request.Principal, request.Purpose,
            request.PolicyVersion, corpus, id).Where(c => c.TenantId == request.TenantId && c.SourceId == id))
            .Take(MaxChunks + 1).ToArray();
        if (chunks.Length > MaxChunks)
            throw new EvidenceUnavailableException();
        var ranked = LexicalSearch.Rank(chunks, terms);
        lock (cache)
        {
            if (cache.Count >= 64)
                cache.Clear();
            cache[key] = ranked;
        }
        return ranked;
    }

    public CompileResult Validate(CompileRequest request, ContextBundle bundle, ImmutableArray<Claim> draft)
    {
        if (Check(request) is { } failure)
            return failure;
        if (bundle is null || draft.IsDefaultOrEmpty ||
            draft.Any(c => c is null || string.IsNullOrWhiteSpace(c.Text) || c.Citations.IsDefault))
            return new InvalidRequest();
        // "Critical" is declared by the producer of the draft, so it cannot be the only guard: a draft with no
        // citation at all is never accepted, whatever its claims say.
        if (draft.All(c => c.Citations.IsEmpty))
            return new InsufficientEvidence();
        if (bundle.TenantId != request.TenantId || bundle.BundleId != Canonical.Id(request, bundle.CorpusVersion))
            return new Denied();

        return WithSource(() =>
        {
            if (source.CorpusVersion != bundle.CorpusVersion ||
                bundle.Evidence.Any(e => !Authorized(request, e.SourceId)) ||
                SensitiveData.Contains(string.Join("\n", draft.Select(c => c.Text))))
                return new InsufficientEvidence();

            var citations = bundle.Evidence.Select(e => new Citation(e.SourceId, e.ChunkId, e.Version)).ToHashSet();
            foreach (var claim in draft)
                if ((claim.Critical && claim.Citations.IsEmpty) || !claim.Citations.All(citations.Contains))
                    return new InsufficientEvidence();

            return new Compiled(bundle);
        });
    }

    private bool Authorized(CompileRequest request, string id) =>
        source.CanRead(request.Principal, request.Purpose, request.PolicyVersion, id);

    private static CompileResult? Check(CompileRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.RequestId) ||
            string.IsNullOrWhiteSpace(request.Query) || request.TopK <= 0 || request.TokenBudget <= 0 ||
            request.AllowedSources.IsDefault || request.AllowedSources.Any(string.IsNullOrWhiteSpace))
            return new InvalidRequest();

        if (string.IsNullOrWhiteSpace(request.Principal?.Subject) || string.IsNullOrWhiteSpace(request.TenantId) ||
            string.IsNullOrWhiteSpace(request.Purpose) || string.IsNullOrWhiteSpace(request.PolicyVersion) ||
            request.AllowedSources.IsEmpty || SensitiveData.Contains(request.TenantId) ||
            SensitiveData.Contains(request.PolicyVersion))
            return new Denied();

        return null;
    }

    private static CompileResult WithSource(Func<CompileResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException or EvidenceUnavailableException)
        {
            return new InsufficientEvidence();
        }
    }
}

public sealed class EvidenceUnavailableException : Exception;
