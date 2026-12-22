using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SaseAccessManager.Data;
using SaseAccessManager.DTOs;
using SaseAccessManager.Options;
using SaseAccessManager.Services;
using SaseAccessManager.Tests.Fakes;

namespace SaseAccessManager.Tests;

public class SincronizacaoAuditoriaTests
{
    private sealed class Monitor(EntraGroupOptions value) : IOptionsMonitor<EntraGroupOptions>
    {
        public EntraGroupOptions CurrentValue => value;
        public EntraGroupOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<EntraGroupOptions, string?> listener) => null;
    }

    private readonly FakeAuditor _auditor = new();
    private readonly FakeEntraGroupService _entra = new();

    private static readonly EntraGroupPlan Plano = new(
        [new("a@agricultura.gov.br", "a@agro.gov.br"), new("b@agricultura.gov.br", "b@agro.gov.br")],
        [new("id-c", "c@agricultura.gov.br"), new("id-d", "d@agricultura.gov.br")], 2, 2, null);

    private Task Aplicar(bool dryRun = false) =>
        new EntraGroupReconciler(_entra, new Monitor(new EntraGroupOptions { DryRun = dryRun }), _auditor,
            NullLogger<EntraGroupReconciler>.Instance).AplicarAsync(Plano, "teste");

    private (string, string, bool)[] Registros =>
        _auditor.Eventos.Select(e => (e.Acao, e.EmailUsuario, e.Sucesso)).ToArray();

    [Fact]
    public async Task RemoverOrfaos_UmaLinhaPorConta_ComFalhas()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var sase = new FakeSaseClient { AoRemover = id => id == "2" ? (false, "HTTP 500") : (true, null) };
        var sync = new SaseSyncService(new PostgresUserStore(db), sase, _auditor, NullLogger<SaseSyncService>.Instance);

        await sync.RemoveOrphansAsync([new SaseUserDto { Id = "1", Email = "um@x.com" }, new SaseUserDto { Id = "2", Email = "dois@x.com" }], "teste");

        Assert.Equal([(AuditoriaAcao.RemocaoSemCadastro, "um@x.com", true), (AuditoriaAcao.RemocaoSemCadastro, "dois@x.com", false)], Registros);
        Assert.Equal("Erro: HTTP 500", _auditor.Eventos[1].Detalhe);
        Assert.All(_auditor.Eventos, e => Assert.Equal(AuditoriaOrigem.Sincronizacao, e.OrigemAutomatica));
    }

    [Fact]
    public async Task AplicarGrupo_RegistraEntradasESaidas_ComFalhas()
    {
        _entra.IdsComErro.UnionWith(["id-b@agricultura.gov.br", "id-d"]);
        await Aplicar();

        Assert.Equal([
            (AuditoriaAcao.EntradaGrupoEntra, "a@agro.gov.br", true),
            (AuditoriaAcao.EntradaGrupoEntra, "b@agro.gov.br", false),
            (AuditoriaAcao.SaidaGrupoEntra, "c@agricultura.gov.br", true),
            (AuditoriaAcao.SaidaGrupoEntra, "d@agricultura.gov.br", false)], Registros);
    }

    [Fact]
    public async Task AplicarGrupo_DryRun_NaoRegistra()
    {
        await Aplicar(dryRun: true);
        Assert.Empty(_auditor.Eventos);
    }

    [Fact]
    public async Task AplicarGrupo_NaoEncontradoNoEntra_NaoRegistra()
    {
        _entra.Inexistentes.Add("a@agricultura.gov.br");
        await Aplicar();
        Assert.DoesNotContain(_auditor.Eventos, e => e.EmailUsuario == "a@agro.gov.br");
    }

    [Fact]
    public async Task RemoverOrfao_SemEmail_RegistraPeloLoginOuId()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var sync = new SaseSyncService(new PostgresUserStore(db), new FakeSaseClient(), _auditor, NullLogger<SaseSyncService>.Instance);

        await sync.RemoveOrphansAsync([new SaseUserDto { Id = "1", Email = null!, Username = "login@x.com" }, new SaseUserDto { Id = "2", Email = null! }], "teste");

        Assert.Equal(["login@x.com", "2"], _auditor.Eventos.Select(e => e.EmailUsuario));
    }
}
