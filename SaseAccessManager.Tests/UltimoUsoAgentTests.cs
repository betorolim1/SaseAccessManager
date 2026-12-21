using System.Text.Json;
using SaseAccessManager.DTOs;
using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class UltimoUsoAgentTests
{
    private static readonly DateTime D10 = new(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime D12 = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);

    private static TemporarySaseUser Local(string? perimeter, DateTime? agent = null, UserStatus status = UserStatus.Active) => new()
    {
        ID_USUARIO_SASE = Guid.NewGuid(),
        DS_EMAIL = "a@agro.gov.br",
        NM_USUARIO = "A",
        ST_USUARIO = status,
        ID_USUARIO_PERIMETER = perimeter,
        DH_ULTIMO_LOGIN_AGENT = agent
    };

    private static SaseUserDto Sase(string id, DateTime? ultimo) =>
        new() { Id = id, Email = "a@agro.gov.br", FirstName = "A", LastName = "B", LastVPNSuccessLoginAt = ultimo };

    [Fact]
    public void Dto_LeCampo()
    {
        const string json = """{"data":[{"id":"p1","email":"a@x","firstName":"A","lastName":"B","lastVPNSuccessLoginAt":"2026-12-15T17:18:31.826Z"}]}""";

        var r = JsonSerializer.Deserialize<SaseUserSearchResponse>(json, JsonOptions.Default)!;

        Assert.Equal(new DateTime(2026, 12, 15, 17, 18, 31, 826, DateTimeKind.Utc), r.Data[0].LastVPNSuccessLoginAt);
        Assert.Equal(DateTimeKind.Utc, r.Data[0].LastVPNSuccessLoginAt!.Value.Kind);
    }

    [Fact]
    public void Dto_CampoAusente_Null()
    {
        const string json = """{"data":[{"id":"p1","email":"a@x","firstName":"A","lastName":"B"}]}""";

        var r = JsonSerializer.Deserialize<SaseUserSearchResponse>(json, JsonOptions.Default)!;

        Assert.Null(r.Data[0].LastVPNSuccessLoginAt);
    }

    [Fact]
    public void Calcular_SoMaisRecentes()
    {
        var semData = Local("p1");
        var localMaisNovo = Local("p2", agent: D12);
        var apiSemData = Local("p3", agent: D10);
        var atualiza = Local("p4", agent: D10);

        var r = UltimoUsoAgent.Calcular(
            [semData, localMaisNovo, apiSemData, atualiza],
            [Sase("p1", D10), Sase("p2", D10), Sase("p3", null), Sase("p4", D12)]);

        Assert.Equal(2, r.Count);
        Assert.Contains((semData.ID_USUARIO_SASE, D10), r);
        Assert.Contains((atualiza.ID_USUARIO_SASE, D12), r);
    }

    [Fact]
    public void Calcular_IgnoraRemovidoESemPerimeter()
    {
        var r = UltimoUsoAgent.Calcular(
            [Local("p1", status: UserStatus.Removed), Local(null)],
            [Sase("p1", D12)]);

        Assert.Empty(r);
    }

    [Fact]
    public void Calcular_IdSemDiferenciarMaiusculas()
    {
        var u = Local("ABC");

        var r = UltimoUsoAgent.Calcular([u], [Sase("abc", D12)]);

        Assert.Equal([(u.ID_USUARIO_SASE, D12)], r);
    }

    [Fact]
    public void Calcular_ConverteParaUtc()
    {
        var u = Local("p1");
        var unspecified = new DateTime(2026, 12, 12, 8, 0, 0, DateTimeKind.Unspecified);

        var r = UltimoUsoAgent.Calcular([u], [Sase("p1", unspecified)]);

        Assert.Equal(DateTimeKind.Utc, r[0].DataUtc.Kind);
        Assert.Equal(D12, r[0].DataUtc);
    }
}
