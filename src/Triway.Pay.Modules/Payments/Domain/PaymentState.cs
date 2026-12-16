namespace Triway.Pay.Modules.Payments.Domain;

public enum PaymentState
{
    Created,
    Processing,
    Pending,
    Authorized,
    Captured,
    Declined,
    Unknown,
    Expired,
    Cancelled,
    PartiallyRefunded,
    Refunded
}
