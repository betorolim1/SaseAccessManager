using Microsoft.EntityFrameworkCore;
using SaseAccessManager.Models;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests.Integration;

[Collection("postgres")]
public class PostgresUserStoreTests : IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Pg.DeleteTestUsersAsync();

    [PostgresFact]
    public async Task UpdateSyncFields_NaoSobrescreveExpiracaoAlteradaEmParalelo()
    {
        var created = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10), UserStatus.Error);

        // o sync lê o usuário...
        await using var syncDb = Pg.NewContext();
        var local = await syncDb.S_USUARIO_SASE.SingleAsync(u => u.ID_USUARIO_SASE == created.ID_USUARIO_SASE);

        // ...enquanto isso a chefia renova
        var renovada = created.DH_EXPIRACAO.AddDays(90);
        await using (var other = Pg.NewContext())
            await other.S_USUARIO_SASE.Where(u => u.ID_USUARIO_SASE == created.ID_USUARIO_SASE)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DH_EXPIRACAO, renovada));

        // ...e o sync grava perfil/status com a cópia antiga
        local.DS_PERFIL_SASE = "Admin";
        local.ST_USUARIO = UserStatus.Active;
        local.DS_ERRO = null;
        await new PostgresUserStore(syncDb).UpdateSyncFields(local);

        var after = await Pg.GetUserAsync(created.ID_USUARIO_SASE);
        Assert.Equal(renovada, after.DH_EXPIRACAO);
        Assert.Equal("Admin", after.DS_PERFIL_SASE);
        Assert.Equal(UserStatus.Active, after.ST_USUARIO);
    }

    [PostgresFact]
    public async Task RegistrarLoginAgent_SoGravaSeMaisRecente()
    {
        var u = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        await using var db = Pg.NewContext();
        var store = new PostgresUserStore(db);
        var d1 = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(await store.RegistrarLoginAgent(u.ID_USUARIO_SASE, d1));
        Assert.False(await store.RegistrarLoginAgent(u.ID_USUARIO_SASE, d1.AddDays(-1)));   // mais antiga: ignora
        Assert.False(await store.RegistrarLoginAgent(u.ID_USUARIO_SASE, d1));               // igual: ignora
        Assert.True(await store.RegistrarLoginAgent(u.ID_USUARIO_SASE, d1.AddHours(1)));

        var after = await Pg.GetUserAsync(u.ID_USUARIO_SASE);
        Assert.Equal(d1.AddHours(1), after.DH_ULTIMO_LOGIN_AGENT);
        Assert.Null(after.DH_ULTIMO_LOGIN_ENTRA);
    }

    [PostgresFact]
    public async Task RegistrarLoginEntra_SoGravaSeMaisRecente()
    {
        var u = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
        await using var db = Pg.NewContext();
        var store = new PostgresUserStore(db);
        var d1 = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(await store.RegistrarLoginEntra(u.ID_USUARIO_SASE, d1));
        Assert.False(await store.RegistrarLoginEntra(u.ID_USUARIO_SASE, d1.AddDays(-1)));
        Assert.False(await store.RegistrarLoginEntra(u.ID_USUARIO_SASE, d1));
        Assert.True(await store.RegistrarLoginEntra(u.ID_USUARIO_SASE, d1.AddHours(1)));

        var after = await Pg.GetUserAsync(u.ID_USUARIO_SASE);
        Assert.Equal(d1.AddHours(1), after.DH_ULTIMO_LOGIN_ENTRA);
        Assert.Null(after.DH_ULTIMO_LOGIN_AGENT);
    }
}
