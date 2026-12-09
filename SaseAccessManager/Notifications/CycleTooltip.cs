using System.Text.Json;
using SaseAccessManager.Helper;
using SaseAccessManager.Services;

namespace SaseAccessManager.Notifications
{
    /// <summary>Uma linha "rótulo: valor" do tooltip.</summary>
    public record CycleBadgeRow(string Label, string Value);

    /// <summary>Selo da coluna "Expira em" na grid (aviso enviado ou renovação pela chefia) e o conteúdo do tooltip.</summary>
    public record CycleBadge(string Kind, string Label, string Title, IReadOnlyList<CycleBadgeRow> Rows)
    {
        /// <summary>Conteúdo do tooltip para o atributo data-cycle (lido pelo JS da grid).</summary>
        public string Json => JsonSerializer.Serialize(new
        {
            title = Title,
            rows = Rows.Select(r => new[] { r.Label, r.Value })
        });
    }

    public static class CycleTooltip
    {
        public static CycleBadge? Badge(CycleSummary? s)
        {
            if (s?.RenovacaoUtc is { } renovado)
                return new CycleBadge("renovado", "Renovado", "Renovação pela chefia",
                [
                    new("Por", s.Renovador ?? "—"),
                    new("Em", BrasiliaTime.Format(renovado)),
                    new("Prazo adicionado", $"+{s.Dias} dias")
                ]);

            if (s?.PrimeiroAvisoUtc is { } aviso)
                return new CycleBadge("avisado", "Avisado", "Aviso de expiração",
                [
                    new("Enviado às chefias em", BrasiliaTime.Format(aviso))
                ]);

            return null;
        }
    }
}
