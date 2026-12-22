using Microsoft.Extensions.Logging.Abstractions;
using SaseAccessManager.Models;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class AuditoriaConsultaTests
{
    private sealed class FakeStore(params Auditoria[] itens) : IAuditoriaStore
    {
        public Exception? Erro { get; set; }
        public Task GravarAsync(Auditoria registro, CancellationToken ct) => throw new NotSupportedException();
        public Task<AuditoriaPagina> ListarAsync(AuditoriaFiltro filtro, CancellationToken ct) =>
            Erro != null ? throw Erro : Task.FromResult(new AuditoriaPagina(itens, itens.Length));
        public Task<IReadOnlyList<Auditoria>> HistoricoAsync(string email, CancellationToken ct) =>
            Erro != null ? throw Erro : Task.FromResult<IReadOnlyList<Auditoria>>(itens);
    }

    private static readonly DateTime Now = new(2026, 12, 23, 1, 0, 0, DateTimeKind.Utc); // 22/12 22:00 em Brasília
    private static readonly DateOnly Dia = new(2026, 12, 22);

    private static AuditoriaFiltro Filtro(DateOnly? de = null, DateOnly? ate = null, string? resultado = null, int? pagina = null) =>
        AuditoriaConsulta.Filtro(de, ate, null, resultado, null, pagina, Now);

    private static AuditoriaConsulta Consulta(FakeStore store) => new(store, NullLogger<AuditoriaConsulta>.Instance);

    [Fact]
    public void De_Ate_ViramPeriodoDeBrasiliaEmUtc()
    {
        var f = Filtro(Dia, Dia);
        Assert.Equal(new DateTime(2026, 12, 22, 3, 0, 0, DateTimeKind.Utc), f.InicioUtc);
        Assert.Equal(new DateTime(2026, 12, 23, 3, 0, 0, DateTimeKind.Utc), f.FimUtc);
        Assert.Equal(DateTimeKind.Utc, f.InicioUtc!.Value.Kind);
    }

    [Fact]
    public void SemPeriodo_UsaUltimos30Dias()
    {
        var f = Filtro();
        Assert.Equal(new DateTime(2026, 11, 22, 3, 0, 0, DateTimeKind.Utc), f.InicioUtc);
        Assert.Null(f.FimUtc);
        Assert.Null(Filtro(ate: Dia).InicioUtc);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(-3, 1)]
    [InlineData(2, 2)]
    [InlineData(int.MaxValue, 100_000)]
    public void Pagina_FicaNoIntervaloValido(int? pagina, int esperado) => Assert.Equal(esperado, Filtro(pagina: pagina).Pagina);

    [Theory]
    [InlineData("ok", true)]
    [InlineData("falha", false)]
    [InlineData("x", null)]
    public void Resultado_ViraSucesso(string valor, bool? esperado) => Assert.Equal(esperado, Filtro(resultado: valor).Sucesso);

    [Fact]
    public async Task Item_FormataHorarioDeBrasilia_ERotulo()
    {
        var a = new Auditoria
        {
            DH_OPERACAO = new(2026, 12, 22, 17, 10, 0, DateTimeKind.Utc), TP_ACAO = "Criacao", TP_ORIGEM = "Tela",
            NM_AUTOR = "João", DS_EMAIL_USUARIO = "m@x.gov.br", ST_SUCESSO = false
        };
        var item = Assert.Single((await Consulta(new FakeStore(a)).ListarAsync(Filtro(), default))!.Itens);
        Assert.Equal(("22/12/2026 14:10", "Criação recusada", "tela"), (item.Quando, item.Acao, item.Origem));
    }

    [Fact]
    public async Task ErroNoStore_DevolveIndisponivel()
    {
        var c = Consulta(new FakeStore { Erro = new InvalidOperationException("42P01") });
        Assert.Null(await c.ListarAsync(Filtro(), default));
        Assert.Null(await c.HistoricoAsync("m@x.gov.br", default));
    }
}
