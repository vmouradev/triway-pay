namespace Triway.Pay.Modules.Payments.Application;

public sealed record CreatePaymentRequest(long AmountMinor, string Currency, string Method, string? MerchantReference);
