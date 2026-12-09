namespace SaseAccessManager.Models
{
    /// <summary>
    /// Ciclo de aviso de expiração: um por (usuário, DH_EXPIRACAO vigente).
    /// Quando a expiração muda, começa um ciclo novo.
    /// </summary>
    public class AvisoExpiracao
    {
        public Guid ID_AVISO_EXPIRACAO { get; set; }
        public Guid ID_USUARIO_SASE { get; set; }
        public DateTime DH_EXPIRACAO_REFERENCIA { get; set; }
        public DateTime? DH_ENVIO_AVISO_USUARIO { get; set; }
        public DateTime? DH_ENVIO_LEMBRETE_USUARIO { get; set; }

        /// <summary>Preenchido = ciclo encerrado; nenhum link dele vale mais (uso único).</summary>
        public DateTime? DH_RENOVACAO { get; set; }
        public string? DS_EMAIL_RENOVADOR { get; set; }
        public int? NR_DIAS_RENOVACAO { get; set; }
    }
}
