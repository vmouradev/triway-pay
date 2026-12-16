namespace Triway.Pay.App;

public sealed record AppNavigation(bool LocalLogin)
{
    public const string User = "AppUser";
    public const string Payments = "AppPaymentsRead";
    public const string Reconciliation = "AppReconciliationRead";
    public const string Ledger = "AppLedgerRead";
    public const string Webhooks = "AppWebhooksRead";
}
