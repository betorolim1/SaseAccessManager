using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaseAccessManager.Data;
using SaseAccessManager.Models;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests.Integration;

[Collection("postgres")]
public class AuditoriaStoreTests : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTime Base = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _marca = Guid.NewGuid().ToString("N");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SAM_TEST_DB")))
            return;
        await using var db = Pg.NewContext();
        await db.S_AUDITORIA.Where(a => a.DS_EMAIL_USUARIO.Contains(_marca)).ExecuteDeleteAsync();
        await Pg.DeleteTestUsersAsync();
    }

    private static AuditoriaStore Store() => new(new ServiceCollection()
        .AddDbContext<AppDbContext>(o => o.UseNpgsql(Environment.GetEnvironmentVariable("SAM_TEST_DB")))
        .BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

    private Auditoria A(string email, int minuto = 0, string acao = "Criacao", bool sucesso = true,
        string autor = "João Souza", string? emailAutor = null) => new()
    {
        ID_AUDITORIA = Guid.NewGuid(),
        DH_OPERACAO = Base.AddMinutes(minuto),
        TP_ACAO = acao,
        TP_ORIGEM = "Tela",
        NM_AUTOR = autor,
        DS_EMAIL_AUTOR = emailAutor,
        DS_EMAIL_USUARIO = email,
        ST_SUCESSO = sucesso
    };

    private string Email(string nome, string dominio = "sam-teste.invalid") => $"{nome}.{_marca}@{dominio}";

    [PostgresFact]
    public async Task Listar_MaisRecentePrimeiro_EPagina()
    {
        var store = Store();
        for (var i = 0; i < 51; i++)
            await store.GravarAsync(A(Email("p"), i), Ct);

        var p1 = await store.ListarAsync(new AuditoriaFiltro(Busca: _marca), Ct);
        var p2 = await store.ListarAsync(new AuditoriaFiltro(Busca: _marca, Pagina: 2), Ct);

        Assert.Equal(51, p1.Total);
        Assert.Equal(50, p1.Itens.Count);
        Assert.Equal(Base.AddMinutes(50), p1.Itens[0].DH_OPERACAO);
        Assert.Equal(Base, Assert.Single(p2.Itens).DH_OPERACAO);
    }

    [PostgresFact]
    public async Task Listar_FiltraPorPeriodoAcaoResultadoEBusca()
    {
        var store = Store();
        await store.GravarAsync(A(Email("um"), 0, autor: $"Ana {_marca}"), Ct);
        await store.GravarAsync(A(Email("dois"), 10, "Remocao", sucesso: false, emailAutor: $"chefe_{_marca}@x.gov.br"), Ct);

        async Task<string[]> Quem(AuditoriaFiltro f) =>
            (await store.ListarAsync(f, Ct)).Itens.Select(a => a.DS_EMAIL_USUARIO).ToArray();

        var f = new AuditoriaFiltro(Busca: _marca);
        Assert.Equal([Email("dois"), Email("um")], await Quem(f));
        Assert.Equal([Email("um")], await Quem(f with { FimUtc = Base.AddMinutes(10) }));
        Assert.Equal([Email("dois")], await Quem(f with { InicioUtc = Base.AddMinutes(10) }));
        Assert.Equal([Email("dois")], await Quem(f with { Acao = "Remocao" }));
        Assert.Equal([Email("dois")], await Quem(f with { Sucesso = false }));
        Assert.Equal([Email("um")], await Quem(f with { Busca = $"ana {_marca}".ToUpperInvariant() }));
        Assert.Equal([Email("dois")], await Quem(f with { Busca = $"CHEFE_{_marca}" }));
        Assert.Empty(await Quem(f with { Busca = $"um_{_marca}" }));   // "_" é literal, não curinga
        Assert.Empty(await Quem(f with { Busca = $"u%{_marca}" }));
    }

    [PostgresFact]
    public async Task Historico_JuntaEmailEUpn()
    {
        var store = Store();
        await store.GravarAsync(A(Email("x", "agro.gov.br"), 0), Ct);
        await store.GravarAsync(A(Email("x", "agricultura.gov.br"), 1, "SaidaGrupoEntra"), Ct);
        await store.GravarAsync(A(Email("y", "agro.gov.br"), 2), Ct);

        var h = await store.HistoricoAsync(" " + Email("X", "agro.gov.br"), Ct);

        Assert.Equal(["SaidaGrupoEntra", "Criacao"], h.Select(a => a.TP_ACAO));
    }

    [PostgresFact]
    public async Task Gravar_NaoLevaAlteracoesPendentes()
    {
        var criado = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        await using var db = Pg.NewContext();
        var user = await db.S_USUARIO_SASE.SingleAsync(u => u.ID_USUARIO_SASE == criado.ID_USUARIO_SASE);
        user.NM_USUARIO = "Alterado";

        await Store().GravarAsync(A(Email("z")), Ct);

        Assert.Equal("Teste", (await Pg.GetUserAsync(criado.ID_USUARIO_SASE)).NM_USUARIO);
    }
}
