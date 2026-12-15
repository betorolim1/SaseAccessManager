using SaseAccessManager.Models;
using SaseAccessManager.Notifications;

namespace SaseAccessManager.Services
{
    public record LinkContext(LinkRenovacao Link, AvisoExpiracao Aviso, TemporarySaseUser User);

    /// <summary>Resumo do ciclo mais recente de um usuário, para o tooltip da grid.</summary>
    public record CycleSummary(Guid UserId, DateTime? PrimeiroAvisoUtc, DateTime? RenovacaoUtc, string? Renovador, int? Dias);

    public enum RenewOutcome
    {
        Renewed,
        AlreadyRenewed,
        StateChanged
    }

    public interface IAvisoStore
    {
        Task<AvisoExpiracao> GetOrCreateCycleAsync(Guid userId, DateTime expiracaoUtc, CancellationToken ct);

        Task<LinkRenovacao> GetOrCreateLinkAsync(Guid avisoId, string emailChefia, DateTime nowUtc, CancellationToken ct);

        Task MarkLinkSentAsync(Guid linkId, NoticeKind kind, DateTime nowUtc, CancellationToken ct);

        Task MarkUserSentAsync(Guid avisoId, NoticeKind kind, DateTime nowUtc, CancellationToken ct);

        Task<LinkContext?> GetLinkContextAsync(Guid linkId, CancellationToken ct);

        /// <summary>
        /// Renova de forma atômica: fecha o ciclo (se ainda aberto) e soma <paramref name="dias"/> à expiração,
        /// desde que o usuário continue ativo, não expirado e com a mesma expiração do ciclo.
        /// </summary>
        Task<RenewOutcome> TryRenewAsync(Guid avisoId, Guid userId, DateTime expiracaoReferenciaUtc, int dias,
            string emailRenovador, DateTime nowUtc, CancellationToken ct);

        Task<Dictionary<Guid, CycleSummary>> GetLatestCyclesAsync(CancellationToken ct);

        /// <summary>Ciclos renovados pela chefia com DH_RENOVACAO em [inicioUtc, fimUtc).</summary>
        Task<List<AvisoExpiracao>> GetRenovacoesAsync(DateTime inicioUtc, DateTime fimUtc, CancellationToken ct);

        /// <summary>Trava de execução entre instâncias. Null = outra instância já está rodando.</summary>
        Task<IAsyncDisposable?> TryAcquireRunLockAsync(CancellationToken ct);
    }
}
