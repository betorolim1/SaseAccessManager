using SaseAccessManager.Helper;
using SaseAccessManager.Models;

namespace SaseAccessManager.Tests;

public class UltimoUsoTests
{
    private static readonly DateTime Agora = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static TemporarySaseUser Novo(DateTime criacao, DateTime? agent = null, DateTime? entra = null,
        UserStatus status = UserStatus.Active, string perfil = "User") => new()
    {
        ID_USUARIO_SASE = Guid.NewGuid(),
        DS_EMAIL = "a@agro.gov.br",
        NM_USUARIO = "A",
        DH_CRIACAO = criacao,
        DH_EXPIRACAO = Agora.AddDays(30),
        ST_USUARIO = status,
        DS_PERFIL_SASE = perfil,
        DH_ULTIMO_LOGIN_AGENT = agent,
        DH_ULTIMO_LOGIN_ENTRA = entra
    };

    [Fact]
    public void Ultimo_PegaAMaisRecente()
    {
        var d10 = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        var d12 = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal((d12, "Microsoft"), UltimoUso.Ultimo(Novo(Agora.AddDays(-100), agent: d10, entra: d12)));
        Assert.Equal((d12, "agent"), UltimoUso.Ultimo(Novo(Agora.AddDays(-100), agent: d12, entra: d10)));
        Assert.Equal((d12, "agent"), UltimoUso.Ultimo(Novo(Agora.AddDays(-100), agent: d12, entra: d12)));
        Assert.Equal((d10, "Microsoft"), UltimoUso.Ultimo(Novo(Agora.AddDays(-100), entra: d10)));
    }

    [Fact]
    public void Ultimo_SemDatas_Null()
    {
        Assert.Equal(((DateTime?)null, (string?)null), UltimoUso.Ultimo(Novo(Agora.AddDays(-100))));
    }

    [Fact]
    public void Inativo_SemUso_UsaCriacao()
    {
        Assert.True(UltimoUso.Inativo(Novo(Agora.AddDays(-46)), 45, Agora));
        Assert.False(UltimoUso.Inativo(Novo(Agora.AddDays(-10)), 45, Agora));
        Assert.Equal(Agora.AddDays(-46), UltimoUso.Referencia(Novo(Agora.AddDays(-46))));
    }

    [Fact]
    public void Inativo_UsoRecenteVence()
    {
        Assert.False(UltimoUso.Inativo(Novo(Agora.AddDays(-200), entra: Agora.AddDays(-3)), 45, Agora));
    }

    [Fact]
    public void Inativo_ReativadoRecente_NaoAparece()
    {
        // A reativação zera DH_CRIACAO, mas mantém o último uso antigo (de antes da remoção)
        var reativado = Novo(Agora.AddDays(-2), entra: Agora.AddDays(-100));

        Assert.False(UltimoUso.Inativo(reativado, 45, Agora));
        Assert.Equal(Agora.AddDays(-2), UltimoUso.Referencia(reativado));
    }

    [Fact]
    public void Inativo_Limite()
    {
        Assert.False(UltimoUso.Inativo(Novo(Agora.AddDays(-200), agent: Agora.AddDays(-45)), 45, Agora));
        Assert.True(UltimoUso.Inativo(Novo(Agora.AddDays(-200), agent: Agora.AddDays(-45).AddHours(-1)), 45, Agora));
    }

    [Fact]
    public void Inativo_IgnoraAdminERemovidoEErro()
    {
        var velho = Agora.AddDays(-100);
        Assert.False(UltimoUso.Inativo(Novo(velho, perfil: "Admin"), 45, Agora));
        Assert.False(UltimoUso.Inativo(Novo(velho, status: UserStatus.Removed), 45, Agora));
        Assert.False(UltimoUso.Inativo(Novo(velho, status: UserStatus.Error), 45, Agora));
    }
}
