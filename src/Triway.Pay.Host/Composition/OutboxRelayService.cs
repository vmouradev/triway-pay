using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Host;

internal sealed class InProcessEventPublisher(IEnumerable<IEventHandler> handlers) : IEventPublisher
{
    public async Task PublishAsync(IntegrationEvent message, CancellationToken cancellationToken)
    {
        foreach (var handler in handlers)
            await handler.HandleAsync(message, cancellationToken);
    }

    public async Task PublishBatchAsync(IReadOnlyList<IntegrationEvent> messages, CancellationToken cancellationToken)
    {
        foreach (var handler in handlers)
            await handler.HandleBatchAsync(messages, cancellationToken);
    }
}

internal sealed class OutboxRelayService(ITenantDirectory directory, OutboxRelay relay,
    DispatchSettings settings, TimeProvider clock, IOperationalLog log)
    : TenantDispatchService(new TenantDispatchCycle(directory, async (tenant, limit, token) =>
    {
        for (var remaining = limit; remaining > 0;)
        {
            var size = Math.Min(remaining, OutboxRelay.MaxBatchSize);
            var dispatched = await relay.DispatchBatchAsync(tenant, size, token);
            if (dispatched < size)
                break;
            remaining -= dispatched;
        }
    }, log, "outbox.relay.tenant_failed"), settings, clock, log, "outbox.relay.cycle_failed");
