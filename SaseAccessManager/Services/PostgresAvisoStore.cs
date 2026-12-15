using Microsoft.EntityFrameworkCore;
using Npgsql;
using SaseAccessManager.Data;
using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Notifications;

namespace SaseAccessManager.Services
{
    public class PostgresAvisoStore : IAvisoStore
    {
        // Chave arbitrária do advisory lock do NotificationWorker
        private const long RunLockKey = 73100801;

        private readonly AppDbContext _db;

        public PostgresAvisoStore(AppDbContext db)
        {
            _db = db;
        }

        public async Task<AvisoExpiracao> GetOrCreateCycleAsync(Guid userId, DateTime expiracaoUtc, CancellationToken ct)
        {
            var existing = await _db.S_AVISO_EXPIRACAO.AsNoTracking().FirstOrDefaultAsync(a =>
                a.ID_USUARIO_SASE == userId && a.DH_EXPIRACAO_REFERENCIA == expiracaoUtc, ct);

            if (existing != null)
                return existing;

            var aviso = new AvisoExpiracao
            {
                ID_AVISO_EXPIRACAO = Guid.NewGuid(),
                ID_USUARIO_SASE = userId,
                DH_EXPIRACAO_REFERENCIA = expiracaoUtc
            };

            if (await TryInsertAsync(aviso, ct))
                return aviso;

            return await _db.S_AVISO_EXPIRACAO.AsNoTracking().FirstAsync(a =>
                a.ID_USUARIO_SASE == userId && a.DH_EXPIRACAO_REFERENCIA == expiracaoUtc, ct);
        }

        public async Task<LinkRenovacao> GetOrCreateLinkAsync(Guid avisoId, string emailChefia, DateTime nowUtc, CancellationToken ct)
        {
            var email = EmailNormalizer.Normalize(emailChefia);

            var existing = await _db.S_LINK_RENOVACAO.AsNoTracking().FirstOrDefaultAsync(l =>
                l.ID_AVISO_EXPIRACAO == avisoId && l.DS_EMAIL_CHEFIA == email, ct);

            if (existing != null)
                return existing;

            var link = new LinkRenovacao
            {
                ID_LINK_RENOVACAO = Guid.NewGuid(),
                ID_AVISO_EXPIRACAO = avisoId,
                DS_EMAIL_CHEFIA = email,
                DH_CRIACAO = nowUtc
            };

            if (await TryInsertAsync(link, ct))
                return link;

            return await _db.S_LINK_RENOVACAO.AsNoTracking().FirstAsync(l =>
                l.ID_AVISO_EXPIRACAO == avisoId && l.DS_EMAIL_CHEFIA == email, ct);
        }

        public Task MarkLinkSentAsync(Guid linkId, NoticeKind kind, DateTime nowUtc, CancellationToken ct)
        {
            var query = _db.S_LINK_RENOVACAO.Where(l => l.ID_LINK_RENOVACAO == linkId);

            return kind == NoticeKind.Aviso
                ? query.ExecuteUpdateAsync(s => s.SetProperty(l => l.DH_ENVIO_AVISO, nowUtc), ct)
                : query.ExecuteUpdateAsync(s => s.SetProperty(l => l.DH_ENVIO_LEMBRETE, nowUtc), ct);
        }

        public Task MarkUserSentAsync(Guid avisoId, NoticeKind kind, DateTime nowUtc, CancellationToken ct)
        {
            var query = _db.S_AVISO_EXPIRACAO.Where(a => a.ID_AVISO_EXPIRACAO == avisoId);

            return kind == NoticeKind.Aviso
                ? query.ExecuteUpdateAsync(s => s.SetProperty(a => a.DH_ENVIO_AVISO_USUARIO, nowUtc), ct)
                : query.ExecuteUpdateAsync(s => s.SetProperty(a => a.DH_ENVIO_LEMBRETE_USUARIO, nowUtc), ct);
        }

        public async Task<LinkContext?> GetLinkContextAsync(Guid linkId, CancellationToken ct)
        {
            var row = await (
                from l in _db.S_LINK_RENOVACAO.AsNoTracking()
                join a in _db.S_AVISO_EXPIRACAO.AsNoTracking() on l.ID_AVISO_EXPIRACAO equals a.ID_AVISO_EXPIRACAO
                join u in _db.S_USUARIO_SASE.AsNoTracking() on a.ID_USUARIO_SASE equals u.ID_USUARIO_SASE
                where l.ID_LINK_RENOVACAO == linkId
                select new { l, a, u }).FirstOrDefaultAsync(ct);

            return row == null ? null : new LinkContext(row.l, row.a, row.u);
        }

        public async Task<RenewOutcome> TryRenewAsync(Guid avisoId, Guid userId, DateTime expiracaoReferenciaUtc, int dias,
            string emailRenovador, DateTime nowUtc, CancellationToken ct)
        {
            var renovador = EmailNormalizer.Normalize(emailRenovador);

            await using var tx = await _db.Database.BeginTransactionAsync(ct);

            var closed = await _db.S_AVISO_EXPIRACAO
                .Where(a => a.ID_AVISO_EXPIRACAO == avisoId && a.DH_RENOVACAO == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.DH_RENOVACAO, nowUtc)
                    .SetProperty(a => a.DS_EMAIL_RENOVADOR, renovador)
                    .SetProperty(a => a.NR_DIAS_RENOVACAO, dias), ct);

            if (closed == 0)
            {
                await tx.RollbackAsync(ct);
                return RenewOutcome.AlreadyRenewed;
            }

            // Só a coluna de expiração: não sobrescreve o que o SyncWorker ou a tela gravarem em paralelo
            var renewed = await _db.S_USUARIO_SASE
                .Where(u => u.ID_USUARIO_SASE == userId &&
                            u.DH_EXPIRACAO == expiracaoReferenciaUtc &&
                            u.ST_USUARIO == UserStatus.Active &&
                            u.DH_EXPIRACAO > nowUtc)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DH_EXPIRACAO, u => u.DH_EXPIRACAO.AddDays(dias)), ct);

            if (renewed == 0)
            {
                await tx.RollbackAsync(ct);
                return RenewOutcome.StateChanged;
            }

            await tx.CommitAsync(ct);
            return RenewOutcome.Renewed;
        }

        public Task<List<AvisoExpiracao>> GetRenovacoesAsync(DateTime inicioUtc, DateTime fimUtc, CancellationToken ct) =>
            _db.S_AVISO_EXPIRACAO.AsNoTracking()
                .Where(a => a.DH_RENOVACAO >= inicioUtc && a.DH_RENOVACAO < fimUtc)
                .ToListAsync(ct);

        public async Task<Dictionary<Guid, CycleSummary>> GetLatestCyclesAsync(CancellationToken ct)
        {
            var avisos = await _db.S_AVISO_EXPIRACAO.AsNoTracking().ToListAsync(ct);
            var links = await _db.S_LINK_RENOVACAO.AsNoTracking().ToListAsync(ct);

            var linksByAviso = links.ToLookup(l => l.ID_AVISO_EXPIRACAO);

            return avisos
                .GroupBy(a => a.ID_USUARIO_SASE)
                .Select(g => g.MaxBy(a => a.DH_EXPIRACAO_REFERENCIA)!)
                .ToDictionary(a => a.ID_USUARIO_SASE, a =>
                {
                    var envios = linksByAviso[a.ID_AVISO_EXPIRACAO]
                        .Select(l => l.DH_ENVIO_AVISO)
                        .Append(a.DH_ENVIO_AVISO_USUARIO)
                        .Where(d => d.HasValue)
                        .Select(d => d!.Value)
                        .ToList();

                    return new CycleSummary(
                        a.ID_USUARIO_SASE,
                        envios.Count > 0 ? envios.Min() : null,
                        a.DH_RENOVACAO,
                        a.DS_EMAIL_RENOVADOR,
                        a.NR_DIAS_RENOVACAO);
                });
        }

        public async Task<IAsyncDisposable?> TryAcquireRunLockAsync(CancellationToken ct)
        {
            await _db.Database.OpenConnectionAsync(ct);

            var acquired = await _db.Database
                .SqlQuery<bool>($"SELECT pg_try_advisory_lock({RunLockKey}) AS \"Value\"")
                .SingleAsync(ct);

            if (!acquired)
            {
                await _db.Database.CloseConnectionAsync();
                return null;
            }

            return new RunLock(_db);
        }

        private async Task<bool> TryInsertAsync<T>(T entity, CancellationToken ct) where T : class
        {
            _db.Add(entity);

            try
            {
                await _db.SaveChangesAsync(ct);
                _db.Entry(entity).State = EntityState.Detached;
                return true;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Outra execução criou o mesmo registro: descarta o nosso e relê
                _db.Entry(entity).State = EntityState.Detached;
                return false;
            }
        }

        private sealed class RunLock : IAsyncDisposable
        {
            private readonly AppDbContext _db;

            public RunLock(AppDbContext db) => _db = db;

            public async ValueTask DisposeAsync()
            {
                await _db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({RunLockKey})");
                await _db.Database.CloseConnectionAsync();
            }
        }
    }
}
