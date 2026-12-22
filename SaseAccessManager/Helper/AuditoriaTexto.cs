using SaseAccessManager.Models;

namespace SaseAccessManager.Helper
{
    /// <summary>Campos editáveis comparados na auditoria.</summary>
    public record DadosAuditados(DateTime ExpiracaoUtc, string? Chamado, string? Chefia1, string? Chefia2)
    {
        public static DadosAuditados De(TemporarySaseUser u) =>
            new(u.DH_EXPIRACAO, u.DS_CHAMADO, u.DS_EMAIL_CHEFIA_1, u.DS_EMAIL_CHEFIA_2);
    }

    /// <summary>Textos do detalhe da auditoria. Os grupos chegam por id; id sem nome conhecido aparece como está.</summary>
    public static class AuditoriaTexto
    {
        /// <summary>Junta as partes preenchidas; null se não sobrar nenhuma.</summary>
        public static string? Juntar(params string?[] partes)
        {
            var texto = string.Join("; ", partes.Where(p => !string.IsNullOrWhiteSpace(p)));
            return texto.Length == 0 ? null : texto;
        }

        public static string Concessao(TemporarySaseUser u, IReadOnlyDictionary<string, string> nomes) =>
            Juntar(
                $"Prazo: {BrasiliaTime.Format(u.DH_EXPIRACAO)}",
                Lista("Grupos", u.DS_GRUPO_ACESSO ?? [], nomes),
                Campo("Chamado", u.DS_CHAMADO),
                Campo("Chefia", u.DS_EMAIL_CHEFIA_1),
                Campo("2ª chefia", u.DS_EMAIL_CHEFIA_2))!;

        public static string? Grupos(
            IEnumerable<string> incluidos, IEnumerable<string> retirados, IReadOnlyDictionary<string, string> nomes) =>
            Juntar(Lista("Incluídos", incluidos, nomes), Lista("Retirados", retirados, nomes));

        /// <summary>Antes → depois só do que mudou; null se nada mudou. O prazo é comparado por dia de Brasília.</summary>
        public static string? Dados(DadosAuditados antes, DadosAuditados depois) =>
            Juntar(
                Mudanca("Prazo", BrasiliaTime.Format(antes.ExpiracaoUtc), BrasiliaTime.Format(depois.ExpiracaoUtc)),
                Mudanca("Chamado", antes.Chamado, depois.Chamado),
                Mudanca("Chefia", antes.Chefia1, depois.Chefia1),
                Mudanca("2ª chefia", antes.Chefia2, depois.Chefia2));

        public static string? Campo(string rotulo, string? valor) =>
            string.IsNullOrWhiteSpace(valor) ? null : $"{rotulo}: {valor.Trim()}";

        public static string Nome(string grupoId, IReadOnlyDictionary<string, string> nomes) =>
            nomes.TryGetValue(grupoId, out var nome) ? nome : grupoId;

        private static string? Lista(string rotulo, IEnumerable<string> ids, IReadOnlyDictionary<string, string> nomes) =>
            Campo(rotulo, string.Join(", ", ids.Select(id => Nome(id, nomes))));

        private static string? Mudanca(string rotulo, string? antes, string? depois)
        {
            var a = Limpo(antes);
            var d = Limpo(depois);
            return a == d ? null : $"{rotulo}: {a} → {d}";
        }

        private static string Limpo(string? valor) => string.IsNullOrWhiteSpace(valor) ? "(vazio)" : valor.Trim();
    }
}
