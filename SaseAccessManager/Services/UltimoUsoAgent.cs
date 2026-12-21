using SaseAccessManager.DTOs;
using SaseAccessManager.Models;

namespace SaseAccessManager.Services
{
    /// <summary>Último login pelo agent: o que a API do SASE trouxe de mais novo que o gravado no SAM.</summary>
    public static class UltimoUsoAgent
    {
        /// <summary>
        /// Usuários não removidos, encontrados no SASE pelo ID_USUARIO_PERIMETER, cuja data na API é mais recente
        /// que a gravada. Sem data na API, nada muda (nunca apaga o que já se sabe).
        /// </summary>
        public static List<(Guid Id, DateTime DataUtc)> Calcular(
            IEnumerable<TemporarySaseUser> locais, IEnumerable<SaseUserDto> sase)
        {
            var porId = sase
                .Where(s => !string.IsNullOrWhiteSpace(s.Id) && s.LastVPNSuccessLoginAt is not null)
                .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Max(s => ParaUtc(s.LastVPNSuccessLoginAt!.Value)),
                    StringComparer.OrdinalIgnoreCase);

            var resultado = new List<(Guid, DateTime)>();

            foreach (var u in locais)
            {
                if (u.ST_USUARIO == UserStatus.Removed || string.IsNullOrWhiteSpace(u.ID_USUARIO_PERIMETER))
                    continue;

                if (!porId.TryGetValue(u.ID_USUARIO_PERIMETER, out var data))
                    continue;

                if (u.DH_ULTIMO_LOGIN_AGENT is null || u.DH_ULTIMO_LOGIN_AGENT < data)
                    resultado.Add((u.ID_USUARIO_SASE, data));
            }

            return resultado;
        }

        /// <summary>O Npgsql só grava DateTime UTC em timestamptz; data sem fuso vinda da API é tratada como UTC.</summary>
        public static DateTime ParaUtc(DateTime d) => d.Kind switch
        {
            DateTimeKind.Utc => d,
            DateTimeKind.Local => d.ToUniversalTime(),
            _ => DateTime.SpecifyKind(d, DateTimeKind.Utc)
        };
    }
}
