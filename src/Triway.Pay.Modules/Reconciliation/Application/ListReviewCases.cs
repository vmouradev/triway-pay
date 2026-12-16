using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Triway.Pay.Modules.Reconciliation.Application;

public sealed record CasePage(IReadOnlyList<CaseSummary> Items, string? NextCursor);

public sealed class ListReviewCases(IReconciliationStore store)
{
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);

    public async Task<CasePage?> ExecuteAsync(Guid tenant, string? state, string? cursor, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100 || state is not (null or "InReview" or "Resolved"))
            return null;

        Guid? after = null;
        if (cursor != null)
        {
            var token = new byte[48];
            if (cursor.Length != 64 || !Base64Url.TryDecodeFromChars(cursor, token, out var size) || size != token.Length)
                return null;
            after = new Guid(token.AsSpan(0, 16));
            if (!CryptographicOperations.FixedTimeEquals(token.AsSpan(16), Sign(tenant, state, after.Value)))
                return null;
        }

        var rows = await store.ListAsync(tenant, state, after, limit + 1, ct);
        if (rows.Count <= limit)
            return new(rows, null);
        var last = rows[limit - 1].Id;
        return new(rows.GetRange(0, limit), Base64Url.EncodeToString([.. last.ToByteArray(), .. Sign(tenant, state, last)]));
    }

    private byte[] Sign(Guid tenant, string? state, Guid id) =>
        HMACSHA256.HashData(key, Encoding.ASCII.GetBytes($"reconciliation:v1:{tenant:N}:{state}:{id:N}"));
}
