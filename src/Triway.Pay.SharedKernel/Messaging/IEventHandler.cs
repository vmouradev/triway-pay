namespace Triway.Pay.SharedKernel.Messaging;

public interface IEventHandler
{
    /// <summary>Applies local effects through the transaction-bound dependencies supplied by the consumer.</summary>
    Task HandleAsync(IntegrationEvent message, CancellationToken cancellationToken);
}
