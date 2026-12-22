namespace SaseAccessManager.Models
{
    /// <summary>Uma operação que mudou (ou tentou mudar) o acesso de um usuário. Só é incluída, nunca alterada.</summary>
    public class Auditoria
    {
        public Guid ID_AUDITORIA { get; set; }
        public DateTime DH_OPERACAO { get; set; }
        public string TP_ACAO { get; set; } = default!;
        public string TP_ORIGEM { get; set; } = default!;
        public string NM_AUTOR { get; set; } = default!;
        public string? DS_EMAIL_AUTOR { get; set; }

        /// <summary>E-mail normalizado (trim + minúsculas).</summary>
        public string DS_EMAIL_USUARIO { get; set; } = default!;

        /// <summary>Sem FK: o histórico não depende do cadastro.</summary>
        public Guid? ID_USUARIO_SASE { get; set; }
        public bool ST_SUCESSO { get; set; }
        public string? DS_DETALHE { get; set; }
    }
}
