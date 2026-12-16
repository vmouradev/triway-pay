namespace Triway.Pay.Modules.Payments.Application;

public enum CreatePaymentOutcome
{
    Succeeded,
    Conflict,
    RejectedByPolicy
}
