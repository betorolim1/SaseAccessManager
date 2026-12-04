using System.Text.Json;
using SaseAccessManager.Notifications;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class CycleTooltipTests
{
    private static readonly DateTime D = new(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SemCiclo_SemSelo() => Assert.Null(CycleTooltip.Badge(null));

    [Fact]
    public void CicloSemEnvio_SemSelo() =>
        Assert.Null(CycleTooltip.Badge(new CycleSummary(Guid.NewGuid(), null, null, null, null)));

    [Fact]
    public void AvisoEnviado_SeloAvisado()
    {
        var b = CycleTooltip.Badge(new CycleSummary(Guid.NewGuid(), D, null, null, null))!;

        Assert.Equal("avisado", b.Kind);
        Assert.Equal("Avisado", b.Label);
        Assert.Equal("Aviso de expiração", b.Title);
        Assert.Equal([new("Enviado às chefias em", "02/12/2026")], b.Rows);
    }

    [Fact]
    public void Renovado_TemPrioridadeSobreAviso()
    {
        var b = CycleTooltip.Badge(new CycleSummary(Guid.NewGuid(), D, D.AddDays(1), "c1@x.gov.br", 90))!;

        Assert.Equal("renovado", b.Kind);
        Assert.Equal("Renovado", b.Label);
        Assert.Equal("Renovação pela chefia", b.Title);
        Assert.Equal(
            [new("Por", "c1@x.gov.br"), new("Em", "03/12/2026"), new("Prazo adicionado", "+90 dias")],
            b.Rows);
    }

    [Fact]
    public void Json_TemTituloELinhas_ParaOTooltipDaGrid()
    {
        var b = CycleTooltip.Badge(new CycleSummary(Guid.NewGuid(), D, D, "c1@x.gov.br", 30))!;

        using var doc = JsonDocument.Parse(b.Json);
        Assert.Equal("Renovação pela chefia", doc.RootElement.GetProperty("title").GetString());
        var first = doc.RootElement.GetProperty("rows")[0];
        Assert.Equal("Por", first[0].GetString());
        Assert.Equal("c1@x.gov.br", first[1].GetString());
    }
}
