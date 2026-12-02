namespace SaseAccessManager.Models
{
    /// <summary>Link de renovação de uma chefia dentro de um ciclo de aviso.</summary>
    public class LinkRenovacao
    {
        public Guid ID_LINK_RENOVACAO { get; set; }
        public Guid ID_AVISO_EXPIRACAO { get; set; }

        /// <summary>E-mail normalizado (trim + minúsculas).</summary>
        public string DS_EMAIL_CHEFIA { get; set; } = default!;
        public DateTime DH_CRIACAO { get; set; }
        public DateTime? DH_ENVIO_AVISO { get; set; }
        public DateTime? DH_ENVIO_LEMBRETE { get; set; }
    }
}
