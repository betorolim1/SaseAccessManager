using SaseAccessManager.Notifications;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests.Integration;

[Collection("postgres")]
public class PostgresAvisoStoreTests : IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Pg.DeleteTestUsersAsync();

    private static readonly CancellationToken Ct = CancellationToken.None;

    [PostgresFact]
    public async Task GetOrCreateCycle_EhIdempotente()
    {
        var user = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        await using var db = Pg.NewContext();
        var store = new PostgresAvisoStore(db);

        var a1 = await store.GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO, Ct);
        var a2 = await store.GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO, Ct);

        Assert.Equal(a1.ID_AVISO_EXPIRACAO, a2.ID_AVISO_EXPIRACAO);
    }

    [PostgresFact]
    public async Task GetOrCreateLink_NormalizaEmail_EMarcaEnvio()
    {
        var user = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        await using var db = Pg.NewContext();
        var store = new PostgresAvisoStore(db);
        var aviso = await store.GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO, Ct);

        var l1 = await store.GetOrCreateLinkAsync(aviso.ID_AVISO_EXPIRACAO, " Chefe@X.gov.br ", DateTime.UtcNow, Ct);
        var l2 = await store.GetOrCreateLinkAsync(aviso.ID_AVISO_EXPIRACAO, "chefe@x.gov.br", DateTime.UtcNow, Ct);
        Assert.Equal(l1.ID_LINK_RENOVACAO, l2.ID_LINK_RENOVACAO);
        Assert.Equal("chefe@x.gov.br", l1.DS_EMAIL_CHEFIA);

        await store.MarkLinkSentAsync(l1.ID_LINK_RENOVACAO, NoticeKind.Aviso, DateTime.UtcNow, Ct);
        var ctx = await store.GetLinkContextAsync(l1.ID_LINK_RENOVACAO, Ct);
        Assert.NotNull(ctx!.Link.DH_ENVIO_AVISO);
        Assert.Equal(user.ID_USUARIO_SASE, ctx.User.ID_USUARIO_SASE);
    }

    [PostgresFact]
    public async Task TryRenew_SomaDiasNaExpiracaoAtual_DepoisJaRenovado()
    {
        var user = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        await using var db = Pg.NewContext();
        var store = new PostgresAvisoStore(db);
        var aviso = await store.GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO, Ct);

        var r1 = await store.TryRenewAsync(aviso.ID_AVISO_EXPIRACAO, user.ID_USUARIO_SASE, user.DH_EXPIRACAO, 90, "Chefe@x.gov.br", DateTime.UtcNow, Ct);
        var r2 = await store.TryRenewAsync(aviso.ID_AVISO_EXPIRACAO, user.ID_USUARIO_SASE, user.DH_EXPIRACAO, 90, "chefe@x.gov.br", DateTime.UtcNow, Ct);

        Assert.Equal(RenewOutcome.Renewed, r1);
        Assert.Equal(RenewOutcome.AlreadyRenewed, r2);
        Assert.Equal(user.DH_EXPIRACAO.AddDays(90), (await Pg.GetUserAsync(user.ID_USUARIO_SASE)).DH_EXPIRACAO);
    }

    [PostgresFact]
    public async Task TryRenew_ExpiracaoMudou_StateChanged_SemFecharCiclo()
    {
        var user = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        await using var db = Pg.NewContext();
        var store = new PostgresAvisoStore(db);
        var aviso = await store.GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO.AddDays(-1), Ct);

        var r = await store.TryRenewAsync(aviso.ID_AVISO_EXPIRACAO, user.ID_USUARIO_SASE, user.DH_EXPIRACAO.AddDays(-1), 30, "c@x.gov.br", DateTime.UtcNow, Ct);

        Assert.Equal(RenewOutcome.StateChanged, r);
        var again = await store.GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO.AddDays(-1), Ct);
        Assert.Null(again.DH_RENOVACAO);
        Assert.Equal(user.DH_EXPIRACAO, (await Pg.GetUserAsync(user.ID_USUARIO_SASE)).DH_EXPIRACAO);
    }

    [PostgresFact]
    public async Task TryRenew_Concorrente_SoUmRenova()
    {
        var user = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        Guid avisoId;
        await using (var db0 = Pg.NewContext())
            avisoId = (await new PostgresAvisoStore(db0).GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO, Ct)).ID_AVISO_EXPIRACAO;

        async Task<RenewOutcome> Renew(string chefia)
        {
            await using var db = Pg.NewContext();
            return await new PostgresAvisoStore(db).TryRenewAsync(avisoId, user.ID_USUARIO_SASE, user.DH_EXPIRACAO, 30, chefia, DateTime.UtcNow, Ct);
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Renew($"c{i}@x.gov.br")));

        Assert.Equal(1, results.Count(r => r == RenewOutcome.Renewed));
        Assert.Equal(user.DH_EXPIRACAO.AddDays(30), (await Pg.GetUserAsync(user.ID_USUARIO_SASE)).DH_EXPIRACAO);
    }

    [PostgresFact]
    public async Task RunLock_SegundaInstanciaNaoPega_AteLiberar()
    {
        await using var db1 = Pg.NewContext();
        await using var db2 = Pg.NewContext();

        var lock1 = await new PostgresAvisoStore(db1).TryAcquireRunLockAsync(Ct);
        Assert.NotNull(lock1);
        Assert.Null(await new PostgresAvisoStore(db2).TryAcquireRunLockAsync(Ct));

        await lock1!.DisposeAsync();
        var lock2 = await new PostgresAvisoStore(db2).TryAcquireRunLockAsync(Ct);
        Assert.NotNull(lock2);
        await lock2!.DisposeAsync();
    }

    [PostgresFact]
    public async Task GetLatestCycles_RetornaUltimoCicloComRenovacao()
    {
        var user = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        await using var db = Pg.NewContext();
        var store = new PostgresAvisoStore(db);
        var aviso = await store.GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO, Ct);
        await store.MarkUserSentAsync(aviso.ID_AVISO_EXPIRACAO, NoticeKind.Aviso, DateTime.UtcNow, Ct);
        await store.TryRenewAsync(aviso.ID_AVISO_EXPIRACAO, user.ID_USUARIO_SASE, user.DH_EXPIRACAO, 30, "c@x.gov.br", DateTime.UtcNow, Ct);

        var cycles = await store.GetLatestCyclesAsync(Ct);

        var s = cycles[user.ID_USUARIO_SASE];
        Assert.NotNull(s.PrimeiroAvisoUtc);
        Assert.NotNull(s.RenovacaoUtc);
        Assert.Equal("c@x.gov.br", s.Renovador);
        Assert.Equal(30, s.Dias);
    }
}
