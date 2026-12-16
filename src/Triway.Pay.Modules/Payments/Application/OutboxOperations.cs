using System.Globalization;
using System.Text;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Application;

public sealed class OutboxOperations(IOutboxOperationsStore store, IOperationalLog log) : IOutboxOperations
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 100;
    private const int MaxReplays = 5;
    private const int MaxReasonLength = 200;

    public async Task<DeadEventsResult> ListAsync(Guid tenantId, int? limit, string? cursor, CancellationToken ct)
    {
        var size = limit ?? DefaultLimit;
        var after = cursor is null ? null : DeadEventPosition.Parse(tenantId, cursor);
        if (size is < 1 or > MaxLimit || cursor != null && after is null)
            return new DeadEventsResult.InvalidQuery();

        var rows = await store.ListAsync(tenantId, after, size + 1, ct);
        if (rows is null)
            return new DeadEventsResult.TenantMissing();
        if (rows.Count <= size)
            return new DeadEventsResult.Page(rows, null);

        var last = rows[size - 1];
        var next = new DeadEventPosition(last.DeadAt, last.Id);
        return new DeadEventsResult.Page(rows.Take(size).ToArray(), next.Encode(tenantId));
    }

    public async Task<ReplayResult> ReplayAsync(Guid tenantId, Guid eventId, Principal actor, string? reason,
        CancellationToken ct)
    {
        var outcome = "Failed";
        try
        {
            var result = string.IsNullOrWhiteSpace(reason) || reason.EnumerateRunes().Count() > MaxReasonLength ||
                reason.EnumerateRunes().Any(IsUnsafeInAuditText)
                ? ReplayResult.InvalidReason
                : await store.ReplayAsync(tenantId, eventId, actor, reason, MaxReplays, ct);
            outcome = result.ToString();
            return result;
        }
        finally
        {
            log.TryError("outbox.replay", null, new Dictionary<string, string>
            {
                ["tenantId"] = tenantId.ToString(),
                ["eventId"] = eventId.ToString(),
                ["clientId"] = actor.ClientId.ToString(),
                ["result"] = outcome
            });
        }
    }

    // Controle, formatacao invisivel (zero-width, bidi, BOM), separadores de linha e surrogate solto (vira U+FFFD).
    private static bool IsUnsafeInAuditText(Rune rune) =>
        rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
            or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
