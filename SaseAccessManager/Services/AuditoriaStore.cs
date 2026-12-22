using Microsoft.EntityFrameworkCore;
using SaseAccessManager.Data;
using SaseAccessManager.Helper;
using SaseAccessManager.Models;

namespace SaseAccessManager.Services
{
    /// <summary>Filtro da auditoria geral. Período em UTC, com fim exclusivo; página começa em 1.</summary>
    public record AuditoriaFiltro(
        DateTime? InicioUtc = null, DateTime? FimUtc = null, string? Acao = null,
        bool? Sucesso = null, string? Busca = null, int Pagina = 1);

    public record AuditoriaPagina(IReadOnlyList<Auditoria> Itens, int Total);

    public interface IAuditoriaStore
    {
        Task GravarAsync(Auditoria registro, CancellationToken ct);
        Task<AuditoriaPagina> ListarAsync(AuditoriaFiltro filtro, CancellationToken ct);
        Task<IReadOnlyList<Auditoria>> HistoricoAsync(string email, CancellationToken ct);
    }

    /// <summary>
    /// Usa um AppDbContext próprio por chamada: a gravação da auditoria não leva junto alterações pendentes
    /// da operação auditada, nem falha por causa delas.
    /// </summary>
    public class AuditoriaStore : IAuditoriaStore
    {
        public const int PorPagina = 50;

        private readonly IServiceScopeFactory _scopes;

        public AuditoriaStore(IServiceScopeFactory scopes) => _scopes = scopes;

        public async Task GravarAsync(Auditoria registro, CancellationToken ct)
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.S_AUDITORIA.Add(registro);
            await db.SaveChangesAsync(ct);
        }

        public async Task<AuditoriaPagina> ListarAsync(AuditoriaFiltro filtro, CancellationToken ct)
        {
            await using var scope = _scopes.CreateAsyncScope();
            var query = scope.ServiceProvider.GetRequiredService<AppDbContext>().S_AUDITORIA.AsNoTracking();

            if (filtro.InicioUtc is { } inicio)
                query = query.Where(a => a.DH_OPERACAO >= inicio);
            if (filtro.FimUtc is { } fim)
                query = query.Where(a => a.DH_OPERACAO < fim);
            if (!string.IsNullOrWhiteSpace(filtro.Acao))
                query = query.Where(a => a.TP_ACAO == filtro.Acao);
            if (filtro.Sucesso is { } sucesso)
                query = query.Where(a => a.ST_SUCESSO == sucesso);
            if (!string.IsNullOrWhiteSpace(filtro.Busca))
            {
                var termo = "%" + filtro.Busca.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
                query = query.Where(a =>
                    EF.Functions.ILike(a.NM_AUTOR, termo, @"\") ||
                    (a.DS_EMAIL_AUTOR != null && EF.Functions.ILike(a.DS_EMAIL_AUTOR, termo, @"\")) ||
                    EF.Functions.ILike(a.DS_EMAIL_USUARIO, termo, @"\"));
            }

            var total = await query.CountAsync(ct);
            var itens = await query
                .OrderByDescending(a => a.DH_OPERACAO).ThenByDescending(a => a.ID_AUDITORIA)
                .Skip((filtro.Pagina - 1) * PorPagina)
                .Take(PorPagina)
                .ToListAsync(ct);

            return new AuditoriaPagina(itens, total);
        }

        /// <summary>
        /// Tudo da pessoa, mesmo removida e criada de novo. Inclui o login Microsoft equivalente, usado nas saídas
        /// do grupo do Entra.
        /// </summary>
        public async Task<IReadOnlyList<Auditoria>> HistoricoAsync(string email, CancellationToken ct)
        {
            var normalizado = EmailNormalizer.Normalize(email);
            var emails = new List<string> { normalizado };
            if (EntraGroupService.MapearParaUpn(normalizado) is { } upn && upn != normalizado)
                emails.Add(upn);

            await using var scope = _scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().S_AUDITORIA.AsNoTracking()
                .Where(a => emails.Contains(a.DS_EMAIL_USUARIO))
                .OrderByDescending(a => a.DH_OPERACAO).ThenByDescending(a => a.ID_AUDITORIA)
                .ToListAsync(ct);
        }
    }
}
