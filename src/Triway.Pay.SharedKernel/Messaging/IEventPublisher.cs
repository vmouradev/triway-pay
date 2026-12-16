namespace Triway.Pay.SharedKernel.Messaging;

public interface IEventPublisher
{
    /// <summary>
    /// Completes successfully only after the broker confirms publication.
    /// The same event ID may be published again, including after an uncertain outcome.
    /// </summary>
    Task PublishAsync(IntegrationEvent message, CancellationToken cancellationToken);
}
