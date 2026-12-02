using SaseAccessManager.Models;
using SaseAccessManager.Notifications;

namespace SaseAccessManager.Tests;

public class EmailTemplatesTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc);

    private static TemporarySaseUser User(string nome = "Maria", string? sobrenome = "Silva") => new()
    {
        ID_USUARIO_SASE = Guid.NewGuid(),
        DS_EMAIL = "maria@empresa.com.br",
        NM_USUARIO = nome,
        NM_SOBRENOME = sobrenome,
        DH_EXPIRACAO = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc),
        ST_USUARIO = UserStatus.Active
    };

    [Fact]
    public void AvisoChefia_TemLinkVpnENaoFazerNada()
    {
        var msg = EmailTemplates.AvisoChefia(User(), "chefe@agro.gov.br", "https://sam/Renovacao/abc.def", Now, NoticeKind.Aviso);

        Assert.Equal(["chefe@agro.gov.br"], msg.To);
        Assert.Equal("Acesso VPN de Maria Silva vence em 17/12/2026", msg.Subject);
        Assert.Contains("https://sam/Renovacao/abc.def", msg.HtmlBody);
        Assert.Contains("rede interna ou pela VPN", msg.HtmlBody);
        Assert.Contains("não é necessário fazer nada", msg.HtmlBody);
        Assert.Contains("15 dias", msg.HtmlBody);
    }

    [Fact]
    public void AvisoChefia_Lembrete_AssuntoComecaComLembrete()
    {
        var msg = EmailTemplates.AvisoChefia(User(), "chefe@agro.gov.br", "https://sam/Renovacao/abc.def", Now, NoticeKind.Lembrete);
        Assert.StartsWith("Lembrete: ", msg.Subject);
    }

    [Fact]
    public void AvisoUsuario_NaoTemLink()
    {
        var msg = EmailTemplates.AvisoUsuario(User(), Now, NoticeKind.Aviso);

        Assert.Equal(["maria@empresa.com.br"], msg.To);
        Assert.DoesNotContain("/Renovacao/", msg.HtmlBody);
        Assert.Contains("17/12/2026", msg.HtmlBody);
        Assert.Contains("chefia", msg.HtmlBody);
    }

    [Fact]
    public void Templates_FazemEncodeDoNome()
    {
        var msg = EmailTemplates.AvisoChefia(User("<script>", null), "c@x.gov.br", "https://sam/Renovacao/a.b", Now, NoticeKind.Aviso);

        Assert.Contains("&lt;script&gt;", msg.HtmlBody);
        Assert.DoesNotContain("<script>", msg.HtmlBody);
    }

    [Fact]
    public void Confirmacao_TemRenovadorEDataNova()
    {
        var nova = new DateTime(2027, 3, 17, 12, 0, 0, DateTimeKind.Utc);
        var msg = EmailTemplates.ConfirmacaoRenovacao(User(), ["c1@x.gov.br", "maria@empresa.com.br"], "c1@x.gov.br", 90, nova);

        Assert.Equal(["c1@x.gov.br", "maria@empresa.com.br"], msg.To);
        Assert.Equal("Acesso VPN de Maria Silva renovado até 17/03/2027", msg.Subject);
        Assert.Contains("c1@x.gov.br", msg.HtmlBody);
        Assert.Contains("90 dias", msg.HtmlBody);
    }

    [Fact]
    public void AvisoEquipe_TemQuemRenovouEPeriodo()
    {
        var nova = new DateTime(2027, 3, 17, 12, 0, 0, DateTimeKind.Utc);
        var msg = EmailTemplates.AvisoEquipe("equipe@x.gov.br", User(), "c1@x.gov.br", 90, nova);

        Assert.Equal(["equipe@x.gov.br"], msg.To);
        Assert.Contains("c1@x.gov.br", msg.Subject);
        Assert.Contains("90 dias", msg.HtmlBody);
        Assert.Contains("17/03/2027", msg.HtmlBody);
        Assert.Contains("maria@empresa.com.br", msg.HtmlBody);
    }
}
