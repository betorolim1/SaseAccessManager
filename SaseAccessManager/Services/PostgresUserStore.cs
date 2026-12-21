using Microsoft.EntityFrameworkCore;
using SaseAccessManager.Data;
using SaseAccessManager.Models;

namespace SaseAccessManager.Services
{
    public class PostgresUserStore
    {
        private readonly AppDbContext _db;

        public PostgresUserStore(AppDbContext db)
        {
            _db = db;
        }

        public async Task<List<TemporarySaseUser>> GetAll()
        {
            return await _db.S_USUARIO_SASE.ToListAsync();
        }

        public async Task SaveAll(List<TemporarySaseUser> users)
        {
            _db.S_USUARIO_SASE.RemoveRange(_db.S_USUARIO_SASE);
            _db.S_USUARIO_SASE.AddRange(users);
            await _db.SaveChangesAsync();
        }

        public async Task Add(TemporarySaseUser user)
        {
            _db.S_USUARIO_SASE.Add(user);
            await _db.SaveChangesAsync();
        }

        public async Task Update(TemporarySaseUser user)
        {
            _db.S_USUARIO_SASE.Update(user);
            await _db.SaveChangesAsync();
        }

        /// <summary>
        /// Grava só as colunas que o SyncWorker altera. Não usa Update (entidade inteira) para não
        /// sobrescrever, com a cópia lida no início do sync, uma expiração renovada em paralelo.
        /// </summary>
        public async Task UpdateSyncFields(TemporarySaseUser user)
        {
            await _db.S_USUARIO_SASE
                .Where(u => u.ID_USUARIO_SASE == user.ID_USUARIO_SASE)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.DS_PERFIL_SASE, user.DS_PERFIL_SASE)
                    .SetProperty(u => u.ST_USUARIO, user.ST_USUARIO)
                    .SetProperty(u => u.DS_ERRO, user.DS_ERRO)
                    .SetProperty(u => u.DH_TENTATIVA_REMOCAO, user.DH_TENTATIVA_REMOCAO));
        }

        /// <summary>
        /// Grava o último login pelo agent só se for mais recente que o gravado (a condição fica no SQL para não
        /// sobrescrever um valor mais novo gravado em paralelo). Retorna true quando gravou.
        /// </summary>
        public async Task<bool> RegistrarLoginAgent(Guid id, DateTime dataUtc)
        {
            var linhas = await _db.S_USUARIO_SASE
                .Where(u => u.ID_USUARIO_SASE == id &&
                            (u.DH_ULTIMO_LOGIN_AGENT == null || u.DH_ULTIMO_LOGIN_AGENT < dataUtc))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DH_ULTIMO_LOGIN_AGENT, dataUtc));
            return linhas > 0;
        }

        /// <summary>Igual a <see cref="RegistrarLoginAgent"/>, para o último login pela Microsoft (Entra).</summary>
        public async Task<bool> RegistrarLoginEntra(Guid id, DateTime dataUtc)
        {
            var linhas = await _db.S_USUARIO_SASE
                .Where(u => u.ID_USUARIO_SASE == id &&
                            (u.DH_ULTIMO_LOGIN_ENTRA == null || u.DH_ULTIMO_LOGIN_ENTRA < dataUtc))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DH_ULTIMO_LOGIN_ENTRA, dataUtc));
            return linhas > 0;
        }

        public async Task<TemporarySaseUser?> GetById(Guid id)
        {
            return await _db.S_USUARIO_SASE.FindAsync(id);
        }

        public async Task Remove(Guid id)
        {
            var user = await _db.S_USUARIO_SASE.FindAsync(id);
            if (user != null)
            {
                _db.S_USUARIO_SASE.Remove(user);
                await _db.SaveChangesAsync();
            }
        }
    }
}
