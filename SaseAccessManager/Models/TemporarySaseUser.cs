using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SaseAccessManager.Models
{
    public enum UserStatus
    {
        Active = 1,
        Removed = 2,
        Error = 3
    }

    public static class SaseRoles
    {
        public const string Admin = "Admin";

        /// <summary>
        /// Qualquer role administrativa do SASE ("Admin", "Primary Administrator", ...).
        /// O SASE não permite excluir esses usuários, então o SAM nunca tenta.
        /// </summary>
        public static bool IsAdmin(string? role) =>
            !string.IsNullOrWhiteSpace(role) &&
            role.Contains("admin", StringComparison.OrdinalIgnoreCase);
    }

    public class TemporarySaseUser
    {
        public Guid ID_USUARIO_SASE { get; set; }

        public string DS_EMAIL { get; set; } = default!;

        public string NM_USUARIO { get; set; } = default!;
        public string? NM_SOBRENOME { get; set; }

        public DateTime DH_CRIACAO { get; set; }
        public DateTime DH_EXPIRACAO { get; set; }

        public UserStatus ST_USUARIO { get; set; }

        public string? ID_USUARIO_PERIMETER { get; set; }

        public DateTime? DH_TENTATIVA_REMOCAO { get; set; }

        public string? DS_ERRO { get; set; }

        public List<string> DS_GRUPO_ACESSO { get; set; } = [];

        public string? DS_CHAMADO { get; set; }

        public string? DS_MOTIVO_REMOCAO { get; set; }

        public string? DS_OBSERVACAO_REMOCAO { get; set; }

        /// <summary>Email da chefia imediata (obrigatório em novos cadastros/edições).</summary>
        public string? DS_EMAIL_CHEFIA_1 { get; set; }

        /// <summary>Email de uma segunda chefia (opcional).</summary>
        public string? DS_EMAIL_CHEFIA_2 { get; set; }

        /// <summary>Perfil do usuário no SASE (ex: "Admin", "User"). Atualizado pelo SyncWorker.</summary>
        public string? DS_PERFIL_SASE { get; set; }

        /// <summary>Último login bem-sucedido pelo agent do SASE (lastVPNSuccessLoginAt), UTC. Atualizado pelo SyncWorker.</summary>
        public DateTime? DH_ULTIMO_LOGIN_AGENT { get; set; }

        /// <summary>Último login bem-sucedido no app SASE pela Microsoft (logs de entrada do Entra), UTC. Atualizado pelo UltimoUsoWorker.</summary>
        public DateTime? DH_ULTIMO_LOGIN_ENTRA { get; set; }

        /// <summary>Admins não podem ser excluídos pela API do SASE — o sistema não tenta removê-los.</summary>
        [NotMapped]
        public bool IsAdmin => SaseRoles.IsAdmin(DS_PERFIL_SASE);
    }
}