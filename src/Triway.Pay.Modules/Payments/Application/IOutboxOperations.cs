using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public sealed record DeadEvent(Guid Id, string EventType, int Attempts, string LastErrorType,
    DateTimeOffset DeadAt, DateTimeOffset CreatedAt, int ReplayCount);

public abstract record DeadEventsResult
{
    private DeadEventsResult() { }
    public sealed record InvalidQuery : DeadEventsResult;
    public sealed record TenantMissing : DeadEventsResult;
    public sealed record Page(IReadOnlyList<DeadEvent> Items, string? NextCursor) : DeadEventsResult;
}

public enum ReplayResult { Accepted = 1, InvalidReason, NotFound, LimitReached }

public interface IOutboxOperations
{
    Task<DeadEventsResult> ListAsync(Guid tenantId, int? limit, string? cursor, CancellationToken ct);
    Task<ReplayResult> ReplayAsync(Guid tenantId, Guid eventId, Principal actor, string? reason, CancellationToken ct);
}

public interface IOutboxOperationsStore
{
    Task<IReadOnlyList<DeadEvent>?> ListAsync(Guid tenantId, DeadEventPosition? after, int take, CancellationToken ct);
    Task<ReplayResult> ReplayAsync(Guid tenantId, Guid eventId, Principal actor, string reason, int maxReplays,
        CancellationToken ct);
}
