using SaseAccessManager.Notifications;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class CycleTooltipTests
{
    private static readonly DateTime D = new(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SemCiclo_Null() => Assert.Null(CycleTooltip.For(null));

    [Fact]
    public void CicloSemEnvio_Null() =>
        Assert.Null(CycleTooltip.For(new CycleSummary(Guid.NewGuid(), null, null, null, null)));

    [Fact]
    public void AvisoEnviado() =>
        Assert.Equal("Aviso enviado às chefias em 02/12/2026",
            CycleTooltip.For(new CycleSummary(Guid.NewGuid(), D, null, null, null)));

    [Fact]
    public void Renovado_TemPrioridade() =>
        Assert.Equal("Renovado por c1@x.gov.br em 03/12/2026 (+90 dias)",
            CycleTooltip.For(new CycleSummary(Guid.NewGuid(), D, D.AddDays(1), "c1@x.gov.br", 90)));
}
