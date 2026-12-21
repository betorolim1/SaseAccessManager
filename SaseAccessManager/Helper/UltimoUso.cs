using SaseAccessManager.Models;

namespace SaseAccessManager.Helper
{
    /// <summary>Regras do "último uso" do SASE: a data mais recente entre o agent e a Microsoft.</summary>
    public static class UltimoUso
    {
        public const string FonteAgent = "agent";
        public const string FonteMicrosoft = "Microsoft";

        /// <summary>Data (UTC) e fonte do último uso; (null, null) se nunca houve registro. Empate fica com o agent.</summary>
        public static (DateTime? DataUtc, string? Fonte) Ultimo(TemporarySaseUser u)
        {
            var agent = u.DH_ULTIMO_LOGIN_AGENT;
            var entra = u.DH_ULTIMO_LOGIN_ENTRA;

            if (agent is null && entra is null)
                return (null, null);

            if (entra is null || (agent is not null && agent >= entra))
                return (agent, FonteAgent);

            return (entra, FonteMicrosoft);
        }

        /// <summary>
        /// Data usada para contar a inatividade: a mais recente entre o último uso e a criação. Sem uso, vale a
        /// criação (recém-criado não aparece); e a reativação, que zera a criação mas mantém o último uso antigo,
        /// também recomeça a contagem.
        /// </summary>
        public static DateTime Referencia(TemporarySaseUser u) =>
            Ultimo(u).DataUtc is { } uso && uso > u.DH_CRIACAO ? uso : u.DH_CRIACAO;

        /// <summary>Ativo, não admin (não pode ser removido) e sem uso há mais de <paramref name="dias"/> dias.</summary>
        public static bool Inativo(TemporarySaseUser u, int dias, DateTime agoraUtc) =>
            u.ST_USUARIO == UserStatus.Active &&
            !u.IsAdmin &&
            agoraUtc - Referencia(u) > TimeSpan.FromDays(dias);
    }
}
