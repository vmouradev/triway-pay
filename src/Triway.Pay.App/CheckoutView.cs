using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.App;

public sealed record PixPattern(int Size, string Path);

public sealed record CheckoutView(string Merchant, string? Reference, string? Amount, PaymentState State,
    string? Pix, PixPattern? Pattern, long Minutes, string Receipt, string? FormProof, bool IsRejected = false,
    bool IsUnavailable = false)
{
    public static CheckoutView Unavailable { get; } = new("Triway Pay", null, null, PaymentState.Declined, null, null, 0, "",
        null, IsUnavailable: true);

    public bool IsRefreshing => !IsRejected && !IsUnavailable && State is PaymentState.Created or PaymentState.Processing
        or PaymentState.Pending or PaymentState.Authorized or PaymentState.Unknown;

    public (string Title, string Icon, string Instruction) Content => IsUnavailable
        ? ("Link indisponível", "cross", "Este link é inválido ou expirou. Peça um novo link ao lojista.")
        : IsRejected
        ? ("Não foi possível processar", "cross",
            "Não conseguimos registrar este pagamento e nenhum valor foi cobrado. Peça um novo link ao lojista.")
        : State switch
    {
        PaymentState.Pending when Pix is not null => ("Aguardando pagamento", "clock",
            FormProof is not null ? "Use o botão de simulação abaixo. O código Pix é apenas para teste." :
            "No app do seu banco, abra o Pix e escaneie o QR Code ou use o código abaixo."),
        PaymentState.Authorized or PaymentState.Unknown => ("Em análise", "clock",
            "Estamos confirmando o pagamento. Por favor, não pague de novo."),
        PaymentState.Captured => ("Pagamento confirmado", "check",
            "O lojista recebeu seu pagamento. Guarde o comprovante abaixo."),
        PaymentState.Declined => ("Pagamento recusado", "cross",
            "O banco não aprovou o pagamento. Consulte seu banco antes de tentar novamente."),
        PaymentState.Expired => ("Pagamento expirado", "clock",
            "O prazo terminou. Peça um novo link ao lojista."),
        PaymentState.Cancelled => ("Pagamento cancelado", "cross",
            "Esta cobrança foi cancelada. Fale com o lojista se ainda quiser concluir a compra."),
        PaymentState.Refunded => ("Pagamento estornado", "return",
            "Confira a devolução no extrato do seu banco."),
        PaymentState.PartiallyRefunded => ("Pagamento parcialmente estornado", "return",
            "Parte do valor foi devolvida. Confira o extrato do seu banco."),
        _ => ("Preparando seu pagamento", "clock", "Aguarde um momento. Esta página será atualizada automaticamente.")
    };
}
