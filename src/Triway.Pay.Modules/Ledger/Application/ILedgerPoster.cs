using Triway.Pay.Modules.Ledger.Domain;

namespace Triway.Pay.Modules.Ledger.Application;

public interface ILedgerPoster
{
    /// <summary>Posts the journal and its event. Returns false if the tenant and source were already posted.</summary>
    Task<bool> TryPostAsync(Journal journal, CancellationToken cancellationToken);
}
