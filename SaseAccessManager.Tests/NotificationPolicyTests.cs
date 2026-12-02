using SaseAccessManager.Helper;
using SaseAccessManager.Notifications;

namespace SaseAccessManager.Tests;

public class NotificationPolicyTests
{
    // 02/12/2026 08:00 em Brasília
    private static readonly DateTime Now = new(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc);
    private static readonly NotificacaoOptions Opt = new();

    private static DateTime InDays(int days) => Now.AddDays(days);

    [Fact]
    public void DiasRestantes_UsaCalendarioDeBrasilia()
    {
        // 17/12 02:00 UTC = 16/12 23:00 em Brasília → 14 dias de calendário
        var exp = new DateTime(2026, 12, 17, 2, 0, 0, DateTimeKind.Utc);
        Assert.Equal(14, BrasiliaTime.DiasRestantes(exp, Now));
    }

    [Fact]
    public void Format_UsaDataDeBrasilia()
    {
        Assert.Equal("16/12/2026", BrasiliaTime.Format(new DateTime(2026, 12, 17, 2, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void InWindow_15Dias_True() => Assert.True(NotificationPolicy.InWindow(InDays(15), Now, Opt));

    [Fact]
    public void InWindow_16Dias_False() => Assert.False(NotificationPolicy.InWindow(InDays(16), Now, Opt));

    [Fact]
    public void InWindow_JaExpirado_False() => Assert.False(NotificationPolicy.InWindow(Now.AddMinutes(-1), Now, Opt));

    [Fact]
    public void Due_SemAvisoDentroDaJanela_Aviso() =>
        Assert.Equal(NoticeKind.Aviso, NotificationPolicy.Due(InDays(15), Now, null, null, Opt));

    [Fact]
    public void Due_AvisoEnviado_AindaMaisDe3Dias_Nada() =>
        Assert.Null(NotificationPolicy.Due(InDays(10), Now, Now.AddDays(-5), null, Opt));

    [Fact]
    public void Due_3Dias_AvisoEnviadoCom15_Lembrete()
    {
        var exp = InDays(3);
        var avisoEnviado = exp.AddDays(-15);
        Assert.Equal(NoticeKind.Lembrete, NotificationPolicy.Due(exp, Now, avisoEnviado, null, Opt));
    }

    [Fact]
    public void Due_3Dias_LembreteJaEnviado_Nada()
    {
        var exp = InDays(3);
        Assert.Null(NotificationPolicy.Due(exp, Now, exp.AddDays(-15), Now.AddHours(-1), Opt));
    }

    [Fact]
    public void Due_EntrouNaJanelaCom2Dias_SoAviso_NuncaLembrete()
    {
        var exp = InDays(2);
        Assert.Equal(NoticeKind.Aviso, NotificationPolicy.Due(exp, Now, null, null, Opt));

        // aviso enviado hoje com 2 dias restantes; amanhã (1 dia) não manda lembrete
        Assert.Null(NotificationPolicy.Due(exp, Now.AddDays(1), Now, null, Opt));
    }

    [Fact]
    public void Due_ForaDaJanela_Nada() =>
        Assert.Null(NotificationPolicy.Due(InDays(20), Now, null, null, Opt));
}
