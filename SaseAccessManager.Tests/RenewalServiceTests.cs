using Microsoft.Extensions.Logging.Abstractions;
using SaseAccessManager.Models;
using SaseAccessManager.Notifications;
using SaseAccessManager.Services;
using SaseAccessManager.Tests.Fakes;

namespace SaseAccessManager.Tests;

public class RenewalServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Exp = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly List<TemporarySaseUser> _users = new();
    private readonly FakeAvisoStore _store;
    private readonly FakeEmailSender _email = new();
    private readonly FakeAuditor _auditor = new();
    private readonly RenewalTokenService _tokens;
    private readonly TemporarySaseUser _user;
    private readonly string _tokenC1;
    private readonly string _tokenC2;

    public RenewalServiceTests()
    {
        _store = new FakeAvisoStore(_users);
        _tokens = RenewalTokenServiceTests.NewService();
        _user = new TemporarySaseUser
        {
            ID_USUARIO_SASE = Guid.NewGuid(),
            DS_EMAIL = "fulano@empresa.com.br",
            NM_USUARIO = "Fulano",
            NM_SOBRENOME = "Silva",
            DH_EXPIRACAO = Exp,
            ST_USUARIO = UserStatus.Active,
            DS_EMAIL_CHEFIA_1 = "c1@x.gov.br",
            DS_EMAIL_CHEFIA_2 = "c2@x.gov.br"
        };
        _users.Add(_user);

        var aviso = _store.GetOrCreateCycleAsync(_user.ID_USUARIO_SASE, Exp, Ct).Result;
        _tokenC1 = _tokens.Create(_store.GetOrCreateLinkAsync(aviso.ID_AVISO_EXPIRACAO, "c1@x.gov.br", Now, Ct).Result.ID_LINK_RENOVACAO);
        _tokenC2 = _tokens.Create(_store.GetOrCreateLinkAsync(aviso.ID_AVISO_EXPIRACAO, "c2@x.gov.br", Now, Ct).Result.ID_LINK_RENOVACAO);
    }

    private RenewalService NewService() =>
        new(_store, _email, _tokens, _auditor, NullLogger<RenewalService>.Instance);

    [Theory]
    [InlineData(null)]
    [InlineData("lixo")]
    public async Task Inspect_TokenInvalido_LinkInvalido(string? token) =>
        Assert.Equal(RenewalStatus.LinkInvalido, (await NewService().InspectAsync(token, Now, Ct)).Status);

    [Fact]
    public async Task Inspect_LinkInexistente_LinkInvalido() =>
        Assert.Equal(RenewalStatus.LinkInvalido, (await NewService().InspectAsync(_tokens.Create(Guid.NewGuid()), Now, Ct)).Status);

    [Fact]
    public async Task Inspect_Valido_MostraNomeEExpiracao()
    {
        var view = await NewService().InspectAsync(_tokenC1, Now, Ct);

        Assert.Equal(RenewalStatus.Valido, view.Status);
        Assert.Equal("Fulano Silva", view.NomeCompleto);
        Assert.Equal("fulano@empresa.com.br", view.EmailUsuario);
        Assert.Equal(Exp, view.ExpiracaoUtc);
    }

    [Fact]
    public async Task Inspect_NaoEscreveNada()
    {
        var writes = _store.Writes;

        await NewService().InspectAsync(_tokenC1, Now, Ct);

        Assert.Equal(writes, _store.Writes);
        Assert.Empty(_email.Sent);
    }

    [Fact]
    public async Task Inspect_UsuarioRemovido_AcessoEncerrado()
    {
        _user.ST_USUARIO = UserStatus.Removed;
        Assert.Equal(RenewalStatus.AcessoEncerrado, (await NewService().InspectAsync(_tokenC1, Now, Ct)).Status);
    }

    [Fact]
    public async Task Inspect_UsuarioExpirado_AcessoEncerrado() =>
        Assert.Equal(RenewalStatus.AcessoEncerrado, (await NewService().InspectAsync(_tokenC1, Exp.AddMinutes(1), Ct)).Status);

    [Fact]
    public async Task Inspect_ExpiracaoMudouDesdeOCiclo_PrazoAlterado()
    {
        _user.DH_EXPIRACAO = Exp.AddDays(30);
        Assert.Equal(RenewalStatus.PrazoAlterado, (await NewService().InspectAsync(_tokenC1, Now, Ct)).Status);
    }

    [Fact]
    public async Task Inspect_CicloRenovado_JaRenovado_ComRenovadorEData()
    {
        await NewService().RenewAsync(_tokenC2, 30, Now, Ct);

        var view = await NewService().InspectAsync(_tokenC1, Now.AddHours(1), Ct);

        Assert.Equal(RenewalStatus.JaRenovado, view.Status);
        Assert.Equal("c2@x.gov.br", view.Renovador);
        Assert.Equal(Now, view.RenovadoEmUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(366)]
    public async Task Renew_DiasForaDe1a365_DiasInvalidos_SemEscrita(int dias)
    {
        var writes = _store.Writes;

        var view = await NewService().RenewAsync(_tokenC1, dias, Now, Ct);

        Assert.Equal(RenewalStatus.DiasInvalidos, view.Status);
        Assert.Equal(writes, _store.Writes);
        Assert.Equal(Exp, _user.DH_EXPIRACAO);
    }

    [Fact]
    public async Task Renew_90Dias_SomaNaExpiracaoAtual()
    {
        var view = await NewService().RenewAsync(_tokenC1, 90, Now, Ct);

        Assert.Equal(RenewalStatus.Renovado, view.Status);
        Assert.Equal(Exp.AddDays(90), _user.DH_EXPIRACAO);
        Assert.Equal(Exp.AddDays(90), view.ExpiracaoUtc);
        Assert.Equal("c1@x.gov.br", view.Renovador);
        Assert.Equal(90, view.Dias);
    }

    [Fact]
    public async Task Renew_365Dias_Aceita() =>
        Assert.Equal(RenewalStatus.Renovado, (await NewService().RenewAsync(_tokenC1, 365, Now, Ct)).Status);

    [Fact]
    public async Task Renew_EnviaSoAConfirmacaoParaChefiasEUsuario()
    {
        await NewService().RenewAsync(_tokenC1, 90, Now, Ct);

        var confirmacao = Assert.Single(_email.Sent);
        Assert.Contains("renovado até", confirmacao.Subject);
        Assert.Equal(["c1@x.gov.br", "c2@x.gov.br", "fulano@empresa.com.br"], confirmacao.To);
    }

    [Fact]
    public async Task Renew_SegundaVez_JaRenovado()
    {
        await NewService().RenewAsync(_tokenC1, 90, Now, Ct);

        var mesmo = await NewService().RenewAsync(_tokenC1, 90, Now, Ct);
        var outro = await NewService().RenewAsync(_tokenC2, 30, Now, Ct);

        Assert.Equal(RenewalStatus.JaRenovado, mesmo.Status);
        Assert.Equal(RenewalStatus.JaRenovado, outro.Status);
        Assert.Equal(Exp.AddDays(90), _user.DH_EXPIRACAO);
    }

    [Fact]
    public async Task Renew_UsuarioRemovido_AcessoEncerrado_SemEscrita()
    {
        _user.ST_USUARIO = UserStatus.Removed;

        var view = await NewService().RenewAsync(_tokenC1, 30, Now, Ct);

        Assert.Equal(RenewalStatus.AcessoEncerrado, view.Status);
        Assert.Equal(Exp, _user.DH_EXPIRACAO);
    }

    [Fact]
    public async Task Renew_TimeoutNoEmail_AindaRetornaRenovado()
    {
        _email.TimeoutFor.Add("c1@x.gov.br");

        var view = await NewService().RenewAsync(_tokenC1, 30, Now, Ct);

        Assert.Equal(RenewalStatus.Renovado, view.Status);
        Assert.Equal(Exp.AddDays(30), _user.DH_EXPIRACAO);
    }

    [Fact]
    public async Task Renew_RequisicaoCanceladaDepoisDeGravar_AindaEnviaConfirmacoes()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var view = await NewService().RenewAsync(_tokenC1, 30, Now, cts.Token);

        Assert.Equal(RenewalStatus.Renovado, view.Status);
        Assert.Single(_email.Sent);
    }

    [Fact]
    public async Task LinkDoProprioUsuario_LinkInvalido_SemEscrita()
    {
        var aviso = _store.Avisos.Single();
        var link = await _store.GetOrCreateLinkAsync(aviso.ID_AVISO_EXPIRACAO, _user.DS_EMAIL, Now, Ct);
        var token = _tokens.Create(link.ID_LINK_RENOVACAO);

        Assert.Equal(RenewalStatus.LinkInvalido, (await NewService().InspectAsync(token, Now, Ct)).Status);
        Assert.Equal(RenewalStatus.LinkInvalido, (await NewService().RenewAsync(token, 30, Now, Ct)).Status);
        Assert.Equal(Exp, _user.DH_EXPIRACAO);
    }

    [Fact]
    public async Task Renew_FalhaNoEmail_AindaRetornaRenovado()
    {
        _email.FailFor.Add("c1@x.gov.br");

        var view = await NewService().RenewAsync(_tokenC1, 30, Now, Ct);

        Assert.Equal(RenewalStatus.Renovado, view.Status);
        Assert.Equal(Exp.AddDays(30), _user.DH_EXPIRACAO);
    }

    [Fact]
    public async Task Renovar_RegistraChefiaComoAutor()
    {
        await NewService().RenewAsync(_tokenC1, 90, Now, Ct);

        var e = Assert.Single(_auditor.Eventos);
        Assert.Equal((AuditoriaAcao.Renovacao, "fulano@empresa.com.br", true, "90 dias, até 10/03/2027"),
            (e.Acao, e.EmailUsuario, e.Sucesso, e.Detalhe));
        Assert.Equal(new AuditoriaAutor("c1@x.gov.br", "c1@x.gov.br", AuditoriaOrigem.Chefia), e.Autor);
    }

    [Fact]
    public async Task Renovar_LinkInvalidoOuJaRenovado_NaoRegistra()
    {
        await NewService().RenewAsync("lixo", 90, Now, Ct);
        await NewService().RenewAsync(_tokenC1, 0, Now, Ct);
        Assert.Empty(_auditor.Eventos);

        await NewService().RenewAsync(_tokenC1, 90, Now, Ct);
        await NewService().RenewAsync(_tokenC2, 90, Now, Ct);
        Assert.Single(_auditor.Eventos);
    }
}
