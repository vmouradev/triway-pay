namespace Triway.Pay.SharedKernel.Messaging;

public interface IEventPublisher
{
    /// <summary>
    /// Completes successfully only after the broker confirms publication.
    /// The same event ID may be published again, including after an uncertain outcome.
    /// </summary>
    Task PublishAsync(IntegrationEvent message, CancellationToken cancellationToken);

    /// <summary>All-or-nothing for the caller: a failure means none of the events may be treated as published.</summary>
    async Task PublishBatchAsync(IReadOnlyList<IntegrationEvent> messages, CancellationToken cancellationToken)
    {
        foreach (var message in messages)
            await PublishAsync(message, cancellationToken);
    }
}
