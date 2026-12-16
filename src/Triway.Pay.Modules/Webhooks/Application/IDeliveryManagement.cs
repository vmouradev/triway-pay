using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Application;

public interface IDeliveryManagement
{
    Task<DeliveryListResult> ListAsync(Guid tenant, Guid endpoint, string? state, string? cursor,
        int? limit, CancellationToken ct);
    Task<RedeliveryResult> RedeliverAsync(Guid tenant, Guid endpoint, Guid delivery, CancellationToken ct);
}

public static class DeliveryPageSize
{
    public const int Default = 50;
    public const int Maximum = 100;
}

public enum ListDeliveriesOutcome { Listed, InvalidRequest, NotFound }
public enum RedeliveryOutcome { Accepted, Conflict, NotFound }

public sealed record DeliverySummary(Guid Id, string EventId, string State, int Attempts,
    DateTimeOffset? NextAttemptAt, string? LastResult, int RedeliveryCount,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record DeliveryPage(IReadOnlyList<DeliverySummary> Items, string? NextCursor);

public sealed record DeliveryListResult
{
    private DeliveryListResult(ListDeliveriesOutcome outcome, DeliveryPage? page = null) =>
        (Outcome, Page) = (outcome, page);

    public ListDeliveriesOutcome Outcome { get; }
    public DeliveryPage? Page { get; }
    public static DeliveryListResult Listed(DeliveryPage page) => new(ListDeliveriesOutcome.Listed, page);
    public static DeliveryListResult InvalidRequest { get; } = new(ListDeliveriesOutcome.InvalidRequest);
    public static DeliveryListResult NotFound { get; } = new(ListDeliveriesOutcome.NotFound);
}

public sealed record RedeliveryResult
{
    private RedeliveryResult(RedeliveryOutcome outcome, DeliverySummary? delivery = null) =>
        (Outcome, Delivery) = (outcome, delivery);

    public RedeliveryOutcome Outcome { get; }
    public DeliverySummary? Delivery { get; }
    public static RedeliveryResult Accepted(DeliverySummary delivery) => new(RedeliveryOutcome.Accepted, delivery);
    public static RedeliveryResult Conflict { get; } = new(RedeliveryOutcome.Conflict);
    public static RedeliveryResult NotFound { get; } = new(RedeliveryOutcome.NotFound);
}

public sealed record DeliveryPosition(DateTimeOffset CreatedAt, Guid Id);

public interface IDeliveryManagementStore
{
    // Null distinguishes a missing endpoint from an empty page.
    Task<IReadOnlyList<DeliverySummary>?> ListAsync(Guid tenant, Guid endpoint, WebhookDeliveryState? state,
        DeliveryPosition? after, int take, CancellationToken ct);
    Task<RedeliveryResult> RedeliverAsync(Guid tenant, Guid endpoint, Guid delivery, CancellationToken ct);
}
