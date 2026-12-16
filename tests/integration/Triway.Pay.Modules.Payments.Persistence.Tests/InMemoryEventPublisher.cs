using System.Collections.Concurrent;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

internal sealed class InMemoryEventPublisher : IEventPublisher
{
    public ConcurrentQueue<IntegrationEvent> Published { get; } = new();
    public Func<IntegrationEvent, CancellationToken, Task>? BeforeConfirm { get; set; }

    public async Task PublishAsync(IntegrationEvent message, CancellationToken cancellationToken)
    {
        if (BeforeConfirm is not null)
            await BeforeConfirm(message, cancellationToken);

        Published.Enqueue(message);
    }
}
