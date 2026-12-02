using SaseAccessManager.Helper;

namespace SaseAccessManager.Notifications
{
    public enum NoticeKind
    {
        Aviso,
        Lembrete
    }

    /// <summary>Regra única de "o que mandar hoje" para um destinatário de um ciclo de aviso.</summary>
    public static class NotificationPolicy
    {
        public static bool InWindow(DateTime expiracaoUtc, DateTime nowUtc, NotificacaoOptions o) =>
            expiracaoUtc > nowUtc && BrasiliaTime.DiasRestantes(expiracaoUtc, nowUtc) <= o.DiasAviso;

        public static NoticeKind? Due(
            DateTime expiracaoUtc, DateTime nowUtc,
            DateTime? avisoEnviadoUtc, DateTime? lembreteEnviadoUtc,
            NotificacaoOptions o)
        {
            if (!InWindow(expiracaoUtc, nowUtc, o))
                return null;

            if (avisoEnviadoUtc is null)
                return NoticeKind.Aviso;

            // Lembrete só para quem recebeu o aviso com folga; quem entrou na janela já perto
            // do vencimento recebe só o aviso.
            var avisoComFolga = BrasiliaTime.DiasRestantes(expiracaoUtc, avisoEnviadoUtc.Value) > o.DiasLembrete;

            if (lembreteEnviadoUtc is null &&
                avisoComFolga &&
                BrasiliaTime.DiasRestantes(expiracaoUtc, nowUtc) <= o.DiasLembrete)
                return NoticeKind.Lembrete;

            return null;
        }
    }
}
