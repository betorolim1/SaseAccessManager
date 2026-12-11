namespace SaseAccessManager.Options
{
    /// <summary>
    /// Integração com o grupo "Allow Sase VPN" do Entra ID (app SAM-Graph).
    /// Com Enabled = false o SAM se comporta exatamente como antes da integração.
    /// O ClientSecret vem só da variável de ambiente EntraGroup__ClientSecret.
    /// </summary>
    public class EntraGroupOptions
    {
        public const string Section = "EntraGroup";

        public bool Enabled { get; set; }

        /// <summary>Só na reconciliação (SyncWorker e botão Sincronizar): loga o que faria, sem alterar o grupo.</summary>
        public bool DryRun { get; set; } = true;

        public string TenantId { get; set; } = "";
        public string ClientId { get; set; } = "";
        public string ClientSecret { get; set; } = "";
        public string GroupId { get; set; } = "";

        /// <summary>Vencimento do client secret: a tela inicial avisa 30 dias antes.</summary>
        public DateTime? SecretExpiresOn { get; set; }

        /// <summary>Trava da reconciliação: acima de qualquer um dos limites, nenhuma remoção é feita na rodada.</summary>
        public int MaxRemocoes { get; set; } = 20;
        public int MaxRemocoesPercentual { get; set; } = 10;

        public const int DiasAvisoSegredo = 30;

        /// <summary>Valor vazio ou o marcador "ENV" do appsettings.</summary>
        public static bool IsUnset(string? value) =>
            string.IsNullOrWhiteSpace(value) || value.Trim().Equals("ENV", StringComparison.OrdinalIgnoreCase);
    }
}
