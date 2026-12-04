using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using SaseAccessManager.Models;
using SaseAccessManager.Notifications;
using SaseAccessManager.Tests.Fakes;

namespace SaseAccessManager.Tests;

public class NotificationServiceTests
{
    // 02/12/2026 08:00 em Brasília
    private static readonly DateTime Now = new(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc);
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly List<TemporarySaseUser> _users = new();
    private readonly FakeAvisoStore _store;
    private readonly FakeEmailSender _email = new();
    private readonly NotificationService _service;

    public NotificationServiceTests()
    {
        _store = new FakeAvisoStore(_users);
        var options = Microsoft.Extensions.Options.Options.Create(new NotificacaoOptions
        {
            ChaveAssinatura = RenewalTokenServiceTests.TestKey,
            UrlBase = "https://sam.teste"
        });
        _service = new NotificationService(_store, _email, new RenewalTokenService(options), options,
            NullLogger<NotificationService>.Instance);
    }

    private TemporarySaseUser AddUser(int diasParaExpirar, string? chefia1 = "c1@x.gov.br", string? chefia2 = "c2@x.gov.br")
    {
        var u = new TemporarySaseUser
        {
            ID_USUARIO_SASE = Guid.NewGuid(),
            DS_EMAIL = $"u{_users.Count}@empresa.com.br",
            NM_USUARIO = "Usuario",
            DH_EXPIRACAO = Now.AddDays(diasParaExpirar),
            ST_USUARIO = UserStatus.Active,
            DS_EMAIL_CHEFIA_1 = chefia1,
            DS_EMAIL_CHEFIA_2 = chefia2
        };
        _users.Add(u);
        return u;
    }

    private Task Run(DateTime now) => _service.RunOnceAsync(_users, now, Ct);

    private static string Url(string body) =>
        Regex.Match(body, @"https://sam\.teste/Renovacao/[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+").Value;

    [Fact]
    public async Task Aviso15Dias_DuasChefiasEUsuario_TresEmailsSeparados()
    {
        var u = AddUser(15);

        await Run(Now);

        Assert.Equal(3, _email.Sent.Count);
        var c1 = Assert.Single(_email.To("c1@x.gov.br"));
        var c2 = Assert.Single(_email.To("c2@x.gov.br"));
        var user = Assert.Single(_email.To(u.DS_EMAIL));
        Assert.Single(c1.To);
        Assert.NotEqual("", Url(c1.HtmlBody));
        Assert.NotEqual(Url(c1.HtmlBody), Url(c2.HtmlBody));
        Assert.DoesNotContain("/Renovacao/", user.HtmlBody);
    }

    [Fact]
    public async Task SegundaExecucaoNoMesmoCiclo_NaoReenvia()
    {
        AddUser(15);
        await Run(Now);
        await Run(Now.AddDays(1));

        Assert.Equal(3, _email.Sent.Count);
    }

    [Fact]
    public async Task FalhaNaChefia2_ReenviaSoParaEla()
    {
        AddUser(15);
        _email.FailFor.Add("c2@x.gov.br");
        await Run(Now);
        Assert.Empty(_email.To("c2@x.gov.br"));

        _email.FailFor.Clear();
        await Run(Now.AddDays(1));

        Assert.Single(_email.To("c1@x.gov.br"));
        Assert.Single(_email.To("c2@x.gov.br"));
    }

    [Fact]
    public async Task Chefia1IgualChefia2ComCaixaDiferente_UmEmail()
    {
        AddUser(15, chefia1: "Chefe@X.gov.br ", chefia2: "chefe@x.gov.br");

        await Run(Now);

        Assert.Single(_email.To("chefe@x.gov.br"));
        Assert.Single(_store.Links);
    }

    [Fact]
    public async Task Ignora_SemChefia1_Admin_MaisDe15Dias_Expirado_Removido_CicloRenovado()
    {
        AddUser(15, chefia1: null);
        AddUser(15, chefia1: " ");
        AddUser(15).DS_PERFIL_SASE = "Primary Administrator";
        AddUser(16);
        AddUser(0).DH_EXPIRACAO = Now.AddMinutes(-1);
        AddUser(15).ST_USUARIO = UserStatus.Removed;
        AddUser(15).ST_USUARIO = UserStatus.Error;
        var renovado = AddUser(15);
        var ciclo = await _store.GetOrCreateCycleAsync(renovado.ID_USUARIO_SASE, renovado.DH_EXPIRACAO, Ct);
        _store.Avisos.Single(a => a.ID_AVISO_EXPIRACAO == ciclo.ID_AVISO_EXPIRACAO).DH_RENOVACAO = Now;

        await Run(Now);

        Assert.Empty(_email.Sent);
    }

    [Fact]
    public async Task Lembrete3Dias_MesmaUrlDoAviso()
    {
        var u = AddUser(15);
        await Run(Now);
        var avisoUrl = Url(_email.To("c1@x.gov.br").Single().HtmlBody);

        await Run(Now.AddDays(12));

        var c1 = _email.To("c1@x.gov.br");
        Assert.Equal(2, c1.Count);
        Assert.StartsWith("Lembrete: ", c1[1].Subject);
        Assert.Equal(avisoUrl, Url(c1[1].HtmlBody));
        Assert.Equal(2, _email.To(u.DS_EMAIL).Count);
    }

    [Fact]
    public async Task CriadoCom2Dias_SoAviso_NuncaLembrete()
    {
        AddUser(2);

        await Run(Now);
        await Run(Now.AddDays(1));

        Assert.Equal(3, _email.Sent.Count);
        Assert.DoesNotContain(_email.Sent, m => m.Subject.StartsWith("Lembrete"));
    }

    [Fact]
    public async Task ChefiaTrocada_NovaRecebeAviso_AntigaNaoRecebeLembrete()
    {
        var u = AddUser(15);
        await Run(Now);

        u.DS_EMAIL_CHEFIA_2 = "c3@x.gov.br";
        await Run(Now.AddDays(1));
        Assert.Single(_email.To("c3@x.gov.br"));

        await Run(Now.AddDays(12));

        Assert.Single(_email.To("c2@x.gov.br"));
        Assert.Equal(2, _email.To("c3@x.gov.br").Count);
        Assert.Equal(2, _email.To("c1@x.gov.br").Count);
    }

    [Fact]
    public async Task TimeoutNoGraph_NaoInterrompeExecucao()
    {
        var u1 = AddUser(15, chefia1: "lento@x.gov.br", chefia2: null);
        var u2 = AddUser(15);
        _email.TimeoutFor.Add("lento@x.gov.br");

        await Run(Now);

        Assert.Single(_email.To(u1.DS_EMAIL));
        Assert.Single(_email.To("c1@x.gov.br"));
        Assert.Single(_email.To(u2.DS_EMAIL));
        Assert.Null(_store.Links.Single(l => l.DS_EMAIL_CHEFIA == "lento@x.gov.br").DH_ENVIO_AVISO);
    }

    [Fact]
    public async Task UsuarioComoPropriaChefia_NaoRecebeLink()
    {
        var u = AddUser(15, chefia2: null);
        u.DS_EMAIL_CHEFIA_1 = u.DS_EMAIL.ToUpperInvariant();

        await Run(Now);

        Assert.Empty(_email.Sent);
        Assert.Empty(_store.Links);
    }

    [Fact]
    public async Task UsuarioComoChefia1_Chefia2Valida_SoChefia2RecebeLink()
    {
        var u = AddUser(15);
        u.DS_EMAIL_CHEFIA_1 = u.DS_EMAIL;

        await Run(Now);

        Assert.Single(_email.To("c2@x.gov.br"));
        var userMail = Assert.Single(_email.To(u.DS_EMAIL));
        Assert.DoesNotContain("/Renovacao/", userMail.HtmlBody);
        Assert.Single(_store.Links);
    }

    [Fact]
    public async Task ErroDeEnvio_NaoMarcaComoEnviado()
    {
        var u = AddUser(15);
        _email.FailFor.UnionWith(["c1@x.gov.br", "c2@x.gov.br", u.DS_EMAIL]);

        await Run(Now);

        Assert.All(_store.Links, l => Assert.Null(l.DH_ENVIO_AVISO));
        Assert.All(_store.Avisos, a => Assert.Null(a.DH_ENVIO_AVISO_USUARIO));
    }

    [Fact]
    public async Task LimiteEnviosPorExecucao_ParaNoLimite_ERetomaNaProximaExecucao()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new NotificacaoOptions
        {
            ChaveAssinatura = RenewalTokenServiceTests.TestKey,
            UrlBase = "https://sam.teste",
            LimiteEnviosPorExecucao = 4
        });
        var service = new NotificationService(_store, _email, new RenewalTokenService(options), options,
            NullLogger<NotificationService>.Instance);

        // 3 usuários × (2 chefias + usuário) = 9 e-mails pendentes
        AddUser(15); AddUser(14); AddUser(13);

        await service.RunOnceAsync(_users, Now, Ct);
        Assert.Equal(4, _email.Sent.Count);

        await service.RunOnceAsync(_users, Now, Ct);
        Assert.Equal(8, _email.Sent.Count);

        await service.RunOnceAsync(_users, Now, Ct);
        Assert.Equal(9, _email.Sent.Count);

        // nada foi enviado duas vezes
        Assert.Equal(9, _email.Sent.Select(m => string.Join(",", m.To) + m.HtmlBody).Distinct().Count());
    }
}
