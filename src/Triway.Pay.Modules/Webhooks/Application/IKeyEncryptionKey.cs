namespace Triway.Pay.Modules.Webhooks.Application;

public interface IKeyEncryptionKey
{
    /// <summary>
    /// <paramref name="context"/> identifica tenant e endpoint do segredo (ex.: o EncryptionContext do AWS KMS) e
    /// deve ser autenticado pelo adaptador: um envelope só é desembrulhado com o mesmo contexto.
    /// </summary>
    Task<WrappedDataKey> WrapAsync(ReadOnlyMemory<byte> dek, string context, CancellationToken cancellationToken = default);
    Task<byte[]> UnwrapAsync(string kekId, ReadOnlyMemory<byte> wrappedDek, string context,
        CancellationToken cancellationToken = default);
}

public sealed record WrappedDataKey(string KekId, byte[] Bytes)
{
    public override string ToString() => "WrappedDataKey [REDACTED]";
}
