namespace Triway.Pay.SharedKernel.Messaging;

public interface IEventHandler
{
    /// <summary>Applies local effects through the transaction-bound dependencies supplied by the consumer.</summary>
    Task HandleAsync(IntegrationEvent message, CancellationToken cancellationToken);

    /// <summary>Applies the events in order. Override when handling them together is cheaper than one by one.</summary>
    async Task HandleBatchAsync(IReadOnlyList<IntegrationEvent> messages, CancellationToken cancellationToken)
    {
        foreach (var message in messages)
            await HandleAsync(message, cancellationToken);
    }
}
