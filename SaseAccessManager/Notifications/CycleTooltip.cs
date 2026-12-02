using SaseAccessManager.Helper;
using SaseAccessManager.Services;

namespace SaseAccessManager.Notifications
{
    /// <summary>Linha extra no tooltip da expiração na grid: aviso enviado ou renovação pela chefia.</summary>
    public static class CycleTooltip
    {
        public static string? For(CycleSummary? s)
        {
            if (s?.RenovacaoUtc is { } renovado)
                return $"Renovado por {s.Renovador} em {BrasiliaTime.Format(renovado)} (+{s.Dias} dias)";

            if (s?.PrimeiroAvisoUtc is { } aviso)
                return $"Aviso enviado às chefias em {BrasiliaTime.Format(aviso)}";

            return null;
        }
    }
}
