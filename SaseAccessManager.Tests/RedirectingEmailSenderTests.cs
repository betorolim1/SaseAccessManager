using SaseAccessManager.Notifications;
using SaseAccessManager.Notifications.Email;
using SaseAccessManager.Tests.Fakes;

namespace SaseAccessManager.Tests;

public class RedirectingEmailSenderTests
{
    private static RedirectingEmailSender NewSender(FakeEmailSender inner, string? redirect) =>
        new(inner, Microsoft.Extensions.Options.Options.Create(new NotificacaoOptions { RedirecionarPara = redirect }));

    [Fact]
    public async Task Redireciona_TrocaDestinatarios()
    {
        var inner = new FakeEmailSender();
        var msg = new EmailMessage(["chefia@x.gov.br", "outra@x.gov.br"], "Assunto original", "<p>corpo</p>");

        await NewSender(inner, "teste@x.gov.br").SendAsync(msg, CancellationToken.None);

        var sent = Assert.Single(inner.Sent);
        Assert.Equal(["teste@x.gov.br"], sent.To);
        Assert.Equal("[TESTE → chefia@x.gov.br, outra@x.gov.br] Assunto original", sent.Subject);
        Assert.Equal("<p>corpo</p>", sent.HtmlBody);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ENV")]
    public async Task SemRedirecionarPara_Recusa(string? redirect)
    {
        var inner = new FakeEmailSender();
        var msg = new EmailMessage(["chefia@x.gov.br"], "A", "B");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NewSender(inner, redirect).SendAsync(msg, CancellationToken.None));
        Assert.Empty(inner.Sent);
    }
}
