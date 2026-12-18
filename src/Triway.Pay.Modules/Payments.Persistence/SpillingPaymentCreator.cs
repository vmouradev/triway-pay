using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PaymentJournalUnavailableException(Exception failure)
    : IOException("Payment journal unavailable.", failure);

public sealed class SpillingPaymentCreator(IPaymentCreator inner, IPaymentIngestJournal journal,
    ITransientFailureDetector transientFailures, TimeProvider clock, TimeSpan breakerInterval, bool isPrimary = false,
    PaymentPolicy? policy = null)
    : IPaymentCreator
{
    private sealed record OpenCircuit(long OpenedAt);
    private static readonly OpenCircuit Probing = new(0);
    private OpenCircuit? _circuit;

    public async Task<CreatePaymentResult> CreateAsync(TenantId tenantId, string operation, string idempotencyKey,
        CreatePaymentRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PaymentIdempotencyService.Validate(tenantId, operation, idempotencyKey, request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.AmountMinor);
        var amount = Money.Create(request.AmountMinor, request.Currency);
        if (request.Method != "pix" || request.MerchantReference?.Contains('\0') == true)
            throw new ArgumentException("Invalid payment request.", nameof(request));

        var circuit = Volatile.Read(ref _circuit);
        if (!isPrimary && (circuit is null || TryProbe(circuit)))
        {
            try
            {
                var result = await inner.CreateAsync(tenantId, operation, idempotencyKey, request, cancellationToken);
                if (circuit is not null)
                    Volatile.Write(ref _circuit, null);
                return result;
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested && transientFailures.IsTransient(failure))
            {
                Interlocked.CompareExchange(ref _circuit, new(clock.GetTimestamp()), circuit is null ? null : Probing);
                PaymentIngestMetrics.Spill();
            }
            catch
            {
                if (circuit is not null)
                    Volatile.Write(ref _circuit, null);
                throw;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (policy?.IsAboveLimit(amount) == true)
            return new(CreatePaymentOutcome.RejectedByPolicy, null);
        var id = PaymentIdentity.For(tenantId, operation, idempotencyKey);
        var record = new PaymentIngestRecord(id, tenantId, operation, idempotencyKey, request, clock.GetUtcNow());
        try
        {
            await journal.AppendAsync(record, cancellationToken);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            PaymentIngestMetrics.Append(false);
            throw new PaymentJournalUnavailableException(failure);
        }
        PaymentIngestMetrics.Append(true);
        return new(CreatePaymentOutcome.Succeeded, id);
    }

    private bool TryProbe(OpenCircuit circuit) =>
        !ReferenceEquals(circuit, Probing) && clock.GetElapsedTime(circuit.OpenedAt) >= breakerInterval &&
        ReferenceEquals(Interlocked.CompareExchange(ref _circuit, Probing, circuit), circuit);
}
