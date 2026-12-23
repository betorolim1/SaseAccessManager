using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Monitoring;

namespace SaseAccessManager.Tests;

public class ResumoDiarioTests
{
    private static readonly DateOnly Dia = new(2026, 12, 13);

    // 13/12/2026 em Brasília (UTC-3) vai de 13/12 03:00 UTC até 14/12 03:00 UTC
    private static DateTime Utc(int dia, int hora, int minuto = 0) => new(2026, 12, dia, hora, minuto, 0, DateTimeKind.Utc);

    private static TemporarySaseUser Usuario(string nome, string? sobrenome = null) => new()
    {
        ID_USUARIO_SASE = Guid.NewGuid(),
        NM_USUARIO = nome,
        NM_SOBRENOME = sobrenome,
        DS_EMAIL = nome.ToLowerInvariant() + "@agro.gov.br",
        DH_CRIACAO = Utc(1, 12),
        DH_EXPIRACAO = Utc(31, 15),
        ST_USUARIO = UserStatus.Active
    };

    private static TemporarySaseUser Removido(string nome, DateTime quando, string motivo, UserStatus status = UserStatus.Removed)
    {
        var u = Usuario(nome);
        u.ST_USUARIO = status;
        u.DH_TENTATIVA_REMOCAO = quando;
        u.DS_MOTIVO_REMOCAO = motivo;
        return u;
    }

    private const string MotivoExpiracao = "Removido automaticamente por expiração em 13/12/2026";

    [Fact]
    public void Criado_NoDia_Aparece_ComChamadoEVencimento()
    {
        var u = Usuario("Ana", "Souza");
        u.DH_CRIACAO = Utc(13, 15);
        u.DS_CHAMADO = "12345";
        var semChamado = Usuario("Bruno");
        semChamado.DH_CRIACAO = Utc(13, 16);
        var outroDia = Usuario("Carla");
        outroDia.DH_CRIACAO = Utc(12, 15);

        var r = ResumoDiario.Montar(Dia, Dia, [u, semChamado, outroDia], []);

        Assert.Equal(2, r.Criados.Count);
        Assert.Equal("Ana Souza", r.Criados[0].Nome);
        Assert.Equal("ana@agro.gov.br", r.Criados[0].Email);
        Assert.Equal("chamado 12345, vence 31/12/2026", r.Criados[0].Detalhe);
        Assert.Equal(Dia, r.Criados[0].Data);
        Assert.Equal("vence 31/12/2026", r.Criados[1].Detalhe);
    }

    [Fact]
    public void Vencido_E_Removido_SeparadosPeloMotivo()
    {
        var vencido = Removido("Ana", Utc(13, 11), MotivoExpiracao);
        var manual = Removido("Bruno", Utc(13, 18), "Saiu do órgão");
        manual.DS_OBSERVACAO_REMOCAO = "pedido da chefia";

        var r = ResumoDiario.Montar(Dia, Dia, [vencido, manual], []);

        Assert.Equal("Ana", Assert.Single(r.Vencidos).Nome);
        Assert.Null(r.Vencidos[0].Detalhe);
        var rem = Assert.Single(r.Removidos);
        Assert.Equal("Bruno", rem.Nome);
        Assert.Equal("Saiu do órgão — pedido da chefia", rem.Detalhe);
    }

    [Fact]
    public void RemocaoComStatusErro_TambemConta()
    {
        var erro = Removido("Ana", Utc(13, 11), MotivoExpiracao, UserStatus.Error);
        var ativo = Removido("Bruno", Utc(13, 11), MotivoExpiracao, UserStatus.Active);

        var r = ResumoDiario.Montar(Dia, Dia, [erro, ativo], []);

        Assert.Equal("Ana", Assert.Single(r.Vencidos).Nome);
    }

    [Fact]
    public void Fronteira_2359Conta_0000DoDiaSeguinteNao()
    {
        var dentro = Removido("Ana", Utc(14, 2, 59), "manual");
        var fora = Removido("Bruno", Utc(14, 3, 0), "manual");
        var antes = Removido("Carla", Utc(13, 2, 59), "manual");

        var r = ResumoDiario.Montar(Dia, Dia, [dentro, fora, antes], []);

        Assert.Equal("Ana", Assert.Single(r.Removidos).Nome);
    }

    [Fact]
    public void Renovado_TrazQuemRenovouEDias_IgnoraUsuarioInexistente()
    {
        var u = Usuario("Ana");
        var renovacoes = new List<AvisoExpiracao>
        {
            new() { ID_USUARIO_SASE = u.ID_USUARIO_SASE, DH_RENOVACAO = Utc(13, 14), DS_EMAIL_RENOVADOR = "chefe@agro.gov.br", NR_DIAS_RENOVACAO = 90 },
            new() { ID_USUARIO_SASE = Guid.NewGuid(), DH_RENOVACAO = Utc(13, 14), DS_EMAIL_RENOVADOR = "x@agro.gov.br", NR_DIAS_RENOVACAO = 30 }
        };

        var r = ResumoDiario.Montar(Dia, Dia, [u], renovacoes);

        var ren = Assert.Single(r.Renovados);
        Assert.Equal("Ana", ren.Nome);
        Assert.Equal("por chefe@agro.gov.br, 90 dias", ren.Detalhe);
    }

    [Fact]
    public void DiaSemMovimento_Vazio()
    {
        var r = ResumoDiario.Montar(Dia, Dia, [Usuario("Ana")], []);

        Assert.True(r.Vazio);
        Assert.False(r.VariosDias);
    }

    [Fact]
    public void FimDeSemana_JuntaSabadoEDomingo()
    {
        var sabado = Removido("Ana", Utc(12, 15), "manual");
        var domingo = Removido("Bruno", Utc(13, 15), "manual");
        var sexta = Removido("Carla", Utc(11, 15), "manual");

        var r = ResumoDiario.Montar(new DateOnly(2026, 12, 12), Dia, [domingo, sexta, sabado], []);

        Assert.True(r.VariosDias);
        Assert.Equal(["Ana", "Bruno"], r.Removidos.Select(p => p.Nome));
        Assert.Equal(new DateOnly(2026, 12, 12), r.Removidos[0].Data);
    }

    [Fact]
    public void BrasiliaTime_PeriodoEmUtc()
    {
        var (inicio, fim) = BrasiliaTime.PeriodoEmUtc(Dia, Dia);

        Assert.Equal(Utc(13, 3), inicio);
        Assert.Equal(Utc(14, 3), fim);
    }

    [Theory]
    [InlineData("2026-12-14", "2026-12-12", "2026-12-13")] // segunda: fim de semana
    [InlineData("2026-12-13", null, null)]                 // domingo: não envia
    [InlineData("2026-12-15", "2026-12-14", "2026-12-14")] // terça
    [InlineData("2026-12-12", "2026-12-11", "2026-12-11")] // sábado: a sexta
    public void PeriodoParaExecucao(string hoje, string? inicio, string? fim)
    {
        var periodo = ResumoDiario.PeriodoParaExecucao(DateOnly.Parse(hoje));

        if (inicio is null)
            Assert.Null(periodo);
        else
            Assert.Equal((DateOnly.Parse(inicio), DateOnly.Parse(fim!)), periodo);
    }

    [Fact]
    public void LicencasAtivas_ContaSoOsAtivos()
    {
        var r = ResumoDiario.Montar(Dia, Dia,
        [
            Usuario("Ana"), Usuario("Bruno"),
            Removido("Carla", Utc(13, 11), "manual"),
            Removido("Davi", Utc(13, 11), "manual", UserStatus.Error)
        ], []);

        Assert.Equal(2, r.LicencasAtivas);
    }
}
