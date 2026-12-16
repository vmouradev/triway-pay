using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Triway.Pay.Modules.ContextCompiler;

internal static class LexicalSearch
{
    public const string Version = "tf-idf-v2";

    // Short Portuguese list (articles, prepositions, conjunctions, relatives). Ignored on both query and chunks, so
    // a hit needs at least one content term in common: that overlap is the minimum score to return evidence.
    // Not stemmed: morphological variants ("auditoria" vs "audit") still do not match (documented limit).
    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "A", "O", "AS", "OS", "UM", "UMA", "UNS", "UMAS", "DE", "DO", "DA", "DOS", "DAS", "EM", "NO", "NA", "NOS", "NAS",
        "AO", "AOS", "PARA", "POR", "COM", "E", "OU", "QUE", "QUAL", "QUAIS", "COMO", "SE", "É"
    };

    public static string[] Tokens(string text) =>
        Regex.Matches(text.ToUpperInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value)
            .Where(word => !Stopwords.Contains(word)).ToArray();

    public static ImmutableArray<Evidence> Rank(IEnumerable<Chunk> chunks, string[] terms)
    {
        var documents = chunks.Distinct()
            .Where(c => !string.IsNullOrWhiteSpace(c.Text) &&
                new[] { c.SourceId, c.ChunkId, c.Version, c.Locator, c.Provenance }
                    .All(field => !string.IsNullOrWhiteSpace(field) && !SensitiveData.Contains(field)))
            // Scoring uses the redacted text, so a query cannot probe the secrets the redaction hides.
            .Select(c => (Chunk: c, Words: Tokens(SensitiveData.Redact(c.Text))))
            .Select(d => (d.Chunk, d.Words, Set: d.Words.ToHashSet(StringComparer.Ordinal)))
            .ToArray();
        var weights = terms.ToDictionary(term => term, term =>
            1m + (decimal)Math.Log((documents.Length + 1d) /
                (1 + documents.Count(d => d.Set.Contains(term)))));

        return documents.Select(d => (d.Chunk, Score: d.Words.Sum(word => weights.GetValueOrDefault(word))))
            .Where(hit => hit.Score > 0)
            .OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Chunk.SourceId, StringComparer.Ordinal)
            .ThenBy(hit => hit.Chunk.ChunkId, StringComparer.Ordinal)
            .ThenBy(hit => hit.Chunk.Version, StringComparer.Ordinal)
            .ThenBy(hit => hit.Chunk.Locator, StringComparer.Ordinal)
            .ThenBy(hit => hit.Chunk.Provenance, StringComparer.Ordinal)
            .ThenBy(hit => hit.Chunk.Text, StringComparer.Ordinal)
            .DistinctBy(hit => (hit.Chunk.SourceId, hit.Chunk.ChunkId))
            .Select(hit => Canonical.RedactedEvidence(hit.Chunk, hit.Score))
            .ToImmutableArray();
    }
}
