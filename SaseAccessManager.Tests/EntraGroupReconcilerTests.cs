using SaseAccessManager.Models;
using SaseAccessManager.Options;
using SaseAccessManager.Pages.Users;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class EntraGroupReconcilerTests
{
    private static TemporarySaseUser U(string email, UserStatus status = UserStatus.Active, string? perfil = "User") => new()
    {
        ID_USUARIO_SASE = Guid.NewGuid(),
        DS_EMAIL = email,
        ST_USUARIO = status,
        DS_PERFIL_SASE = perfil
    };

    private static EntraGroupMember M(string upn) => new("id-" + upn, upn);

    private static EntraGroupPlan Planejar(
        IEnumerable<TemporarySaseUser> users, IEnumerable<EntraGroupMember>? membros = null,
        IEnumerable<string>? whitelist = null, int max = 20, int pct = 10) =>
        EntraGroupReconciler.Planejar(users, whitelist ?? [], (membros ?? []).ToList(), max, pct);

    [Fact]
    public void GrupoVazio_AdicionaAtivos_IncluindoAdmins_IgnorandoExternosEInativos()
    {
        var plan = Planejar([
            U("a@agro.gov.br"),
            U("admin@mpa.gov.br", perfil: "Admin"),
            U("x@labware.com"),
            U("removido@agro.gov.br", UserStatus.Removed),
            U("erro@agro.gov.br", UserStatus.Error)
        ]);

        Assert.Equal(["a@agricultura.gov.br", "admin@mpa.gov.br"], plan.ToAdd.Select(a => a.Upn));
        Assert.Empty(plan.ToRemove);
        Assert.Null(plan.Bloqueio);
    }

    [Fact]
    public void DuasContasMesmoUpn_ViramUmaSoEntrada()
    {
        var plan = Planejar([U("semar.bonavigo@apoio.mda.gov.br"), U("semar.bonavigo@mdaunmanaged.online")]);

        Assert.Equal(["semar.bonavigo@mdaunmanaged.online"], plan.ToAdd.Select(a => a.Upn));
        Assert.Equal(1, plan.Desejados);
    }

    [Fact]
    public void UmaDasDuasContasRemovida_PessoaContinuaNoGrupo()
    {
        var plan = Planejar(
            [U("semar.bonavigo@apoio.mda.gov.br", UserStatus.Removed), U("semar.bonavigo@mdaunmanaged.online")],
            [M("semar.bonavigo@mdaunmanaged.online")]);

        Assert.Empty(plan.ToAdd);
        Assert.Empty(plan.ToRemove);
    }

    [Fact]
    public void Whitelist_EntraNoDesejado_ENuncaERemovida()
    {
        var plan = Planejar(
            [U("a@agro.gov.br")],
            [M("a@agricultura.gov.br"), M("chefe@agricultura.gov.br")],
            whitelist: ["chefe@agro.gov.br", "terceiro@hepta.com.br"]);

        Assert.Empty(plan.ToAdd);
        Assert.Empty(plan.ToRemove);
        Assert.Equal(2, plan.Desejados);
    }

    [Fact]
    public void MembroSemAcessoNoSam_ERemovido_ComparandoSemCaixa()
    {
        var plan = Planejar(
            [U("A@Agro.gov.br")],
            [M("a@AGRICULTURA.gov.br"), M("saiu@agricultura.gov.br")],
            pct: 100); // grupo pequeno: isola a regra da trava percentual

        Assert.Empty(plan.ToAdd);
        Assert.Equal(["saiu@agricultura.gov.br"], plan.ToRemove.Select(m => m.Upn));
        Assert.Null(plan.Bloqueio);
    }

    [Fact]
    public void Trava_AcimaDoLimiteAbsoluto_BloqueiaRemocoes()
    {
        var ativos = Enumerable.Range(0, 500).Select(i => U($"u{i}@agro.gov.br")).ToList();
        var membros = ativos.Select(u => M(EntraGroupService.MapearParaUpn(u.DS_EMAIL)!))
            .Concat(Enumerable.Range(0, 21).Select(i => M($"sobra{i}@agricultura.gov.br")))
            .ToList();

        var plan = Planejar(ativos, membros);

        Assert.Equal(21, plan.ToRemove.Count);
        Assert.True(plan.RemocoesBloqueadas);
    }

    [Fact]
    public void Trava_AcimaDoPercentual_BloqueiaRemocoes()
    {
        // 3 de 20 membros = 15% (> 10%), mesmo abaixo de 20 remoções
        var ativos = Enumerable.Range(0, 17).Select(i => U($"u{i}@agro.gov.br")).ToList();
        var membros = ativos.Select(u => M(EntraGroupService.MapearParaUpn(u.DS_EMAIL)!))
            .Concat([M("s1@agricultura.gov.br"), M("s2@agricultura.gov.br"), M("s3@agricultura.gov.br")])
            .ToList();

        Assert.True(Planejar(ativos, membros).RemocoesBloqueadas);
    }

    [Fact]
    public void Trava_DentroDosLimites_NaoBloqueia()
    {
        var ativos = Enumerable.Range(0, 99).Select(i => U($"u{i}@agro.gov.br")).ToList();
        var membros = ativos.Select(u => M(EntraGroupService.MapearParaUpn(u.DS_EMAIL)!))
            .Append(M("s1@agricultura.gov.br"))
            .ToList();

        var plan = Planejar(ativos, membros);

        Assert.Single(plan.ToRemove);
        Assert.False(plan.RemocoesBloqueadas);
    }

    [Fact]
    public void SemAtivosNoBanco_CancelaPorSeguranca() =>
        Assert.Throws<InvalidOperationException>(() =>
            Planejar([U("a@agro.gov.br", UserStatus.Removed)], [M("a@agricultura.gov.br")]));

    [Theory]
    [InlineData(31, null)]
    [InlineData(30, null)]
    [InlineData(29, "vence em 29 dias (30/01/2027)")]
    [InlineData(1, "vence amanhã (02/01/2027)")]
    [InlineData(0, "vence hoje")]
    [InlineData(-2, "venceu em 30/12/2026")]
    public void AvisoSegredo_SoNosUltimos30Dias(int diasParaVencer, string? trecho)
    {
        var hoje = new DateOnly(2027, 1, 1);
        var o = new EntraGroupOptions { Enabled = true, SecretExpiresOn = hoje.AddDays(diasParaVencer).ToDateTime(TimeOnly.MinValue) };

        var aviso = IndexModel.MontarAvisoSegredo(o, hoje);

        if (trecho is null)
            Assert.Null(aviso);
        else
            Assert.Contains(trecho, aviso);
    }

    [Fact]
    public void AvisoSegredo_IntegracaoDesligada_SemAviso() =>
        Assert.Null(IndexModel.MontarAvisoSegredo(
            new EntraGroupOptions { Enabled = false, SecretExpiresOn = new DateTime(2027, 1, 1) }, new DateOnly(2027, 1, 1)));
}
