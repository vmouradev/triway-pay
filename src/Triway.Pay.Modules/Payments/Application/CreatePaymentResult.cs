namespace Triway.Pay.Modules.Payments.Application;

public sealed record CreatePaymentResult(CreatePaymentOutcome Outcome, Guid? PaymentId);
