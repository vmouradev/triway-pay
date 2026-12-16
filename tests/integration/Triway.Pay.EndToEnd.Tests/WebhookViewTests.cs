using Triway.Pay.App;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class WebhookViewTests
{
    [Theory]
    [InlineData("Pending", "◷", "Pendente", null, "Sem tentativa")]
    [InlineData("Delivered", "✓", "Entregue", "Delivered", "Sucesso")]
    [InlineData("Failed", "✕", "Falha", "Blocked", "Bloqueada")]
    [InlineData("Failed", "✕", "Falha", "PermanentFailure", "Falha permanente")]
    [InlineData("Exhausted", "⚠", "Tentativas esgotadas", "RetryableFailure", "Falha temporária")]
    [InlineData("private-state", "?", "Estado desconhecido", "private-result", "Indisponível")]
    public void DeliveryShowsOnlyKnownLabels(string state, string icon, string label, string? result, string expected)
    {
        var view = DeliveryView.From(new(Guid.NewGuid(), "event", state, 0, null, result, 0, default, default));
        Assert.Equal((icon, label, expected), (view.Icon, view.State, view.Result));
    }

    [Theory]
    [InlineData("https://user:pass@receiver.example:8443/path?hidden#fragment", "https://receiver.example:8443/path")]
    [InlineData("javascript:alert(1)", "Endereço indisponível")]
    [InlineData("/invalid?private", "Endereço indisponível")]
    public void LegacyEndpointHidesSensitiveFields(string url, string expected)
    {
        var view = EndpointView.From(new(Guid.NewGuid(), url, ["PaymentCaptured"], false, null, null));
        Assert.Equal(expected, view.Address);
        Assert.Equal("Motivo não registrado", view.Reason);
    }
}
