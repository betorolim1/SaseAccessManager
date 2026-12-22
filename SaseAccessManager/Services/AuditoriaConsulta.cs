using SaseAccessManager.Helper;
using SaseAccessManager.Models;

namespace SaseAccessManager.Services
{
    /// <summary>Registro da auditoria pronto para a tela.</summary>
    public record AuditoriaItem(
        string Quando, string Acao, string Autor, string? EmailAutor, string Usuario, string Origem, bool Sucesso, string? Detalhe);

    public record AuditoriaListagem(IReadOnlyList<AuditoriaItem> Itens, int Total, int Pagina, int PorPagina);

    /// <summary>Leitura da auditoria para as modais. Resultado null = auditoria indisponível (ex.: script 10 não executado).</summary>
    public class AuditoriaConsulta
    {
        public const int DiasPadrao = 30;
        private const int MaxPagina = 100_000;

        private readonly IAuditoriaStore _store;
        private readonly ILogger<AuditoriaConsulta> _logger;

        public AuditoriaConsulta(IAuditoriaStore store, ILogger<AuditoriaConsulta> logger)
        {
            _store = store;
            _logger = logger;
        }

        /// <summary>Converte os parâmetros da tela. Datas são dias de Brasília; sem nenhuma, vale os últimos 30 dias.</summary>
        public static AuditoriaFiltro Filtro(
            DateOnly? de, DateOnly? ate, string? acao, string? resultado, string? busca, int? pagina, DateTime nowUtc)
        {
            if (de is null && ate is null)
                de = BrasiliaTime.Today(nowUtc).AddDays(-DiasPadrao);

            return new AuditoriaFiltro(
                de is { } d ? BrasiliaTime.PeriodoEmUtc(d, d).InicioUtc : null,
                ate is { } a ? BrasiliaTime.PeriodoEmUtc(a, a).FimUtc : null,
                acao,
                resultado switch { "ok" => true, "falha" => false, _ => null },
                busca,
                Math.Clamp(pagina ?? 1, 1, MaxPagina));
        }

        public Task<AuditoriaListagem?> ListarAsync(AuditoriaFiltro filtro, CancellationToken ct) =>
            Tentar(async () =>
            {
                var pagina = await _store.ListarAsync(filtro, ct);
                return new AuditoriaListagem(pagina.Itens.Select(Item).ToList(), pagina.Total, filtro.Pagina, AuditoriaStore.PorPagina);
            }, ct);

        public Task<List<AuditoriaItem>?> HistoricoAsync(string email, CancellationToken ct) =>
            Tentar(async () => (await _store.HistoricoAsync(email, ct)).Select(Item).ToList(), ct);

        private async Task<T?> Tentar<T>(Func<Task<T>> consulta, CancellationToken ct) where T : class
        {
            try
            {
                return await consulta();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "Consulta da auditoria falhou. O script 10_criar_auditoria.sql foi executado?");
                return null;
            }
        }

        private static AuditoriaItem Item(Auditoria a) => new(
            BrasiliaTime.ToBrasilia(a.DH_OPERACAO).ToString("dd/MM/yyyy HH:mm"),
            AuditoriaAcao.Rotulo(a.TP_ACAO, a.ST_SUCESSO),
            a.NM_AUTOR, a.DS_EMAIL_AUTOR, a.DS_EMAIL_USUARIO, Origem(a.TP_ORIGEM), a.ST_SUCESSO, a.DS_DETALHE);

        private static string Origem(string origem) => origem switch
        {
            AuditoriaOrigem.Tela => "tela",
            AuditoriaOrigem.Api => "API",
            AuditoriaOrigem.Chefia => "link da chefia",
            AuditoriaOrigem.Expiracao => "expiração",
            AuditoriaOrigem.Sincronizacao => "sincronização",
            _ => origem
        };
    }
}
