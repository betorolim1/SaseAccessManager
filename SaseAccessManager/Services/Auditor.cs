using System.Security.Claims;
using SaseAccessManager.Helper;
using SaseAccessManager.Models;

namespace SaseAccessManager.Services
{
    /// <summary>Códigos gravados em TP_ACAO e o texto mostrado na tela.</summary>
    public static class AuditoriaAcao
    {
        public const string Criacao = "Criacao";
        public const string Importacao = "Importacao";
        public const string Grupos = "Grupos";
        public const string Dados = "Dados";
        public const string Remocao = "Remocao";
        public const string Reativacao = "Reativacao";
        public const string Renovacao = "Renovacao";
        public const string RemocaoSemCadastro = "RemocaoSemCadastro";
        public const string EntradaGrupoEntra = "EntradaGrupoEntra";
        public const string SaidaGrupoEntra = "SaidaGrupoEntra";

        /// <summary>Código → (nome da ação, texto quando falha). A ordem é a do filtro da tela.</summary>
        private static readonly Dictionary<string, (string Nome, string Falha)> Textos = new()
        {
            [Criacao] = ("Criação", "Criação recusada"),
            [Importacao] = ("Importação", "Importação recusada"),
            [Grupos] = ("Alteração de grupos", "Alteração de grupos com falha"),
            [Dados] = ("Alteração de dados", "Alteração de dados com falha"),
            [Remocao] = ("Remoção", "Remoção com falha"),
            [Reativacao] = ("Reativação", "Reativação recusada"),
            [Renovacao] = ("Renovação pela chefia", "Renovação com falha"),
            [RemocaoSemCadastro] = ("Remoção de conta sem cadastro", "Remoção de conta sem cadastro com falha"),
            [EntradaGrupoEntra] = ("Entrada no grupo do Entra", "Entrada no grupo do Entra com falha"),
            [SaidaGrupoEntra] = ("Saída do grupo do Entra", "Saída do grupo do Entra com falha"),
        };

        public static IEnumerable<(string Codigo, string Nome)> Todas => Textos.Select(t => (t.Key, t.Value.Nome));

        public static string Rotulo(string acao, bool sucesso) =>
            Textos.TryGetValue(acao, out var t) ? (sucesso ? t.Nome : t.Falha) : acao;
    }

    /// <summary>Valores gravados em TP_ORIGEM.</summary>
    public static class AuditoriaOrigem
    {
        public const string Tela = "Tela";
        public const string Api = "Api";
        public const string Chefia = "Chefia";
        public const string Expiracao = "Expiracao";
        public const string Sincronizacao = "Sincronizacao";
    }

    public record AuditoriaAutor(string Nome, string? Email, string Origem);

    /// <param name="OrigemAutomatica">Origem usada quando não há requisição web (operação feita por um worker).</param>
    /// <param name="Autor">Só para quem não é a pessoa logada, como a chefia que renovou pelo link.</param>
    public record AuditoriaEvento(
        string Acao, string EmailUsuario, Guid? UsuarioId, bool Sucesso, string? Detalhe,
        string OrigemAutomatica, AuditoriaAutor? Autor = null);

    public interface IAuditor
    {
        /// <summary>Grava a operação. Nunca lança: falha da auditoria não pode atrapalhar a operação.</summary>
        Task RegistrarAsync(AuditoriaEvento e);
    }

    public class Auditor : IAuditor
    {
        private readonly IAuditoriaStore _store;
        private readonly IHttpContextAccessor _http;
        private readonly ILogger<Auditor> _logger;

        public Auditor(IAuditoriaStore store, IHttpContextAccessor http, ILogger<Auditor> logger)
        {
            _store = store;
            _http = http;
            _logger = logger;
        }

        public async Task RegistrarAsync(AuditoriaEvento e)
        {
            AuditoriaAutor? autor = null;
            try
            {
                autor = e.Autor ?? AutorAtual(e.OrigemAutomatica);

                // Sem o token da requisição: a operação já aconteceu e precisa ficar registrada
                await _store.GravarAsync(new Auditoria
                {
                    ID_AUDITORIA = Guid.NewGuid(),
                    DH_OPERACAO = DateTime.UtcNow,
                    TP_ACAO = e.Acao,
                    TP_ORIGEM = autor.Origem,
                    NM_AUTOR = Limitar(autor.Nome, 200)!,
                    DS_EMAIL_AUTOR = Limitar(autor.Email, 254),
                    DS_EMAIL_USUARIO = Limitar(EmailNormalizer.Normalize(e.EmailUsuario), 254)!,
                    ID_USUARIO_SASE = e.UsuarioId,
                    ST_SUCESSO = e.Sucesso,
                    DS_DETALHE = e.Detalhe
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Auditoria NÃO gravada: {Acao} de {Usuario} por {Autor} (sucesso: {Sucesso}). Detalhe: {Detalhe}",
                    e.Acao, e.EmailUsuario, autor?.Nome ?? "?", e.Sucesso, e.Detalhe);
            }
        }

        private AuditoriaAutor AutorAtual(string origemAutomatica)
        {
            if (_http.HttpContext is not { } ctx)
                return new AuditoriaAutor("Sistema", null, origemAutomatica);

            var user = ctx.User;
            var login = user.FindFirstValue("preferred_username")
                ?? user.FindFirstValue(ClaimTypes.Email)
                ?? user.FindFirstValue("email")
                ?? user.Identity?.Name;
            var email = login?.Contains('@') == true ? login : null;
            var nome = user.FindFirstValue("name") ?? user.Identity?.Name ?? email ?? "usuário desconhecido";
            var origem = ctx.Request.Path.StartsWithSegments("/api") ? AuditoriaOrigem.Api : AuditoriaOrigem.Tela;

            return new AuditoriaAutor(nome, email, origem);
        }

        private static string? Limitar(string? texto, int max) =>
            texto?.Length > max ? texto[..max] : texto;
    }
}
