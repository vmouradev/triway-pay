using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Triway.Pay.Modules.ContextCompiler;

internal static class Canonical
{
    public static string Hash(params object[] fields) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fields)));

    public static Evidence RedactedEvidence(Chunk chunk, decimal score)
    {
        var text = SensitiveData.Redact(chunk.Text);
        var digest = Hash("chunk-v1", chunk.SourceId, chunk.Version, chunk.ChunkId, chunk.Locator,
            chunk.Provenance, text);
        return new(chunk.SourceId, chunk.Version, chunk.ChunkId, chunk.Locator, chunk.Provenance, text, digest, score);
    }

    public static string Id(CompileRequest request, string corpus) =>
        Hash("request-v1", request.RequestId, request.Principal.Subject, request.TenantId, request.Purpose,
            request.Query, request.AllowedSources.Distinct().Order(StringComparer.Ordinal).ToArray(),
            request.TokenBudget, request.TopK, request.PolicyVersion, corpus, LexicalSearch.Version,
            request.CreatedAt.UtcTicks);

    public static ContextBundle Bundle(CompileRequest request, string corpus, ImmutableArray<Evidence> evidence,
        ImmutableArray<string> excluded)
    {
        var id = Id(request, corpus);
        var created = request.CreatedAt.ToUniversalTime();
        var rows = evidence.Select(e => new object[] { e.SourceId, e.Version, e.ChunkId, e.Locator,
            e.Provenance, e.TrustLabel, e.RedactedText, e.Digest, e.RetrievalScore }).ToArray();
        var digest = Hash("bundle-v1", id, request.TenantId, request.PolicyVersion, corpus, LexicalSearch.Version,
            rows, excluded, created.UtcTicks);
        return new(id, request.TenantId, request.PolicyVersion, corpus, LexicalSearch.Version, evidence,
            excluded, created, digest);
    }
}
