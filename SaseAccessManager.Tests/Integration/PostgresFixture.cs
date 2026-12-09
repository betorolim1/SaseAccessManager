using Microsoft.EntityFrameworkCore;
using SaseAccessManager.Data;
using SaseAccessManager.Models;

namespace SaseAccessManager.Tests.Integration;

/// <summary>
/// Testes contra o Postgres local. Só rodam com a variável SAM_TEST_DB definida com a connection string
/// (ex.: Host=localhost;Port=5432;Database=sase_manager;Username=sase_access;Password=...).
/// Criam usuários de teste com e-mail "*@sam-teste.invalid" e os apagam no fim.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SAM_TEST_DB")))
            Skip = "Defina SAM_TEST_DB para rodar os testes de integração com o Postgres.";
    }
}

public static class Pg
{
    public static AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("SAM_TEST_DB"))
            .Options);

    public static async Task<TemporarySaseUser> CreateUserAsync(DateTime expiracaoUtc, UserStatus status = UserStatus.Active)
    {
        await using var db = NewContext();
        var user = new TemporarySaseUser
        {
            ID_USUARIO_SASE = Guid.NewGuid(),
            DS_EMAIL = $"{Guid.NewGuid():N}@sam-teste.invalid",
            NM_USUARIO = "Teste",
            DH_CRIACAO = DateTime.UtcNow,
            DH_EXPIRACAO = expiracaoUtc,
            ST_USUARIO = status,
            DS_EMAIL_CHEFIA_1 = "chefia@sam-teste.invalid"
        };
        db.S_USUARIO_SASE.Add(user);
        await db.SaveChangesAsync();

        // relê para ter a expiração com a precisão do banco (microssegundos)
        return await db.S_USUARIO_SASE.AsNoTracking().SingleAsync(u => u.ID_USUARIO_SASE == user.ID_USUARIO_SASE);
    }

    public static async Task<TemporarySaseUser> GetUserAsync(Guid id)
    {
        await using var db = NewContext();
        return await db.S_USUARIO_SASE.AsNoTracking().SingleAsync(u => u.ID_USUARIO_SASE == id);
    }

    public static async Task DeleteTestUsersAsync()
    {
        await using var db = NewContext();
        await db.S_USUARIO_SASE.Where(u => u.DS_EMAIL.EndsWith("@sam-teste.invalid")).ExecuteDeleteAsync();
    }
}
