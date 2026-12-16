using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Application;

public interface IStatementReader
{
    const int MaxBytes = 1_048_576;

    Result<Statement, ImportError> Read(Guid tenantId, ReadOnlySpan<byte> content);
}
