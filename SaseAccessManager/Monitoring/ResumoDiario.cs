using SaseAccessManager.Helper;
using SaseAccessManager.Models;

namespace SaseAccessManager.Monitoring
{
    /// <summary>Uma pessoa numa lista do resumo. Data = dia do movimento (Brasília).</summary>
    public record ResumoPessoa(string Nome, string Email, string? Detalhe, DateOnly Data);

    /// <summary>Movimentação do SAM num período (um dia, ou sábado+domingo). LicencasAtivas = usuários ativos no SAM no momento do envio.</summary>
    public record ResumoDiario(
        DateOnly Inicio,
        DateOnly Fim,
        List<ResumoPessoa> Criados,
        List<ResumoPessoa> Renovados,
        List<ResumoPessoa> Vencidos,
        List<ResumoPessoa> Removidos,
        int LicencasAtivas)
    {
        public const string PrefixoMotivoExpiracao = "Removido automaticamente por expiração";

        public bool Vazio => Criados.Count == 0 && Renovados.Count == 0 && Vencidos.Count == 0 && Removidos.Count == 0;

        public bool VariosDias => Inicio != Fim;

        /// <summary>
        /// Período coberto pela execução de <paramref name="hoje"/> (Brasília):
        /// domingo não envia; segunda cobre sábado e domingo; os demais dias cobrem o dia anterior.
        /// </summary>
        public static (DateOnly Inicio, DateOnly Fim)? PeriodoParaExecucao(DateOnly hoje) => hoje.DayOfWeek switch
        {
            DayOfWeek.Sunday => null,
            DayOfWeek.Monday => (hoje.AddDays(-2), hoje.AddDays(-1)),
            _ => (hoje.AddDays(-1), hoje.AddDays(-1))
        };

        public static ResumoDiario Montar(DateOnly inicio, DateOnly fim,
            IEnumerable<TemporarySaseUser> usuarios, IEnumerable<AvisoExpiracao> renovacoes)
        {
            var (de, ate) = BrasiliaTime.PeriodoEmUtc(inicio, fim);
            bool NoPeriodo(DateTime? utc) => utc >= de && utc < ate;

            var lista = usuarios.ToList();

            var criados = lista
                .Where(u => NoPeriodo(u.DH_CRIACAO))
                .Select(u => Pessoa(u, DetalheCriado(u), u.DH_CRIACAO));

            var removidos = lista
                .Where(u => u.ST_USUARIO is UserStatus.Removed or UserStatus.Error && NoPeriodo(u.DH_TENTATIVA_REMOCAO))
                .ToList();

            bool PorExpiracao(TemporarySaseUser u) =>
                u.DS_MOTIVO_REMOCAO?.StartsWith(PrefixoMotivoExpiracao, StringComparison.OrdinalIgnoreCase) == true;

            var vencidos = removidos.Where(PorExpiracao)
                .Select(u => Pessoa(u, null, u.DH_TENTATIVA_REMOCAO!.Value));

            var manuais = removidos.Where(u => !PorExpiracao(u))
                .Select(u => Pessoa(u, DetalheRemovido(u), u.DH_TENTATIVA_REMOCAO!.Value));

            var porId = lista.ToDictionary(u => u.ID_USUARIO_SASE);
            var renovados = renovacoes
                .Where(a => NoPeriodo(a.DH_RENOVACAO) && porId.ContainsKey(a.ID_USUARIO_SASE))
                .Select(a => Pessoa(porId[a.ID_USUARIO_SASE],
                    $"por {a.DS_EMAIL_RENOVADOR}, {a.NR_DIAS_RENOVACAO} dias", a.DH_RENOVACAO!.Value));

            return new ResumoDiario(inicio, fim, Ordenar(criados), Ordenar(renovados), Ordenar(vencidos), Ordenar(manuais),
                lista.Count(u => u.ST_USUARIO == UserStatus.Active));
        }

        private static ResumoPessoa Pessoa(TemporarySaseUser u, string? detalhe, DateTime quandoUtc) =>
            new($"{u.NM_USUARIO} {u.NM_SOBRENOME}".Trim(), u.DS_EMAIL, detalhe, BrasiliaTime.Today(quandoUtc));

        private static string DetalheCriado(TemporarySaseUser u)
        {
            var vence = $"vence {BrasiliaTime.Format(u.DH_EXPIRACAO)}";
            return string.IsNullOrWhiteSpace(u.DS_CHAMADO) ? vence : $"chamado {u.DS_CHAMADO}, {vence}";
        }

        private static string? DetalheRemovido(TemporarySaseUser u) =>
            string.IsNullOrWhiteSpace(u.DS_OBSERVACAO_REMOCAO)
                ? u.DS_MOTIVO_REMOCAO
                : $"{u.DS_MOTIVO_REMOCAO} — {u.DS_OBSERVACAO_REMOCAO}";

        private static List<ResumoPessoa> Ordenar(IEnumerable<ResumoPessoa> pessoas) =>
            pessoas.OrderBy(p => p.Data).ThenBy(p => p.Nome, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
