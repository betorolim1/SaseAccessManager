namespace SaseAccessManager.Options
{
    /// <summary>Resumo diário do SAM no Teams (seção "Monitoramento").</summary>
    public class MonitoramentoOptions
    {
        public const string Section = "Monitoramento";

        public bool Habilitado { get; set; } = true;

        /// <summary>Hora de Brasília em que o resumo sai (minuto 05).</summary>
        public int HoraExecucao { get; set; } = 0;

        /// <summary>URL do Workflow do Teams. É segredo: vem da variável Monitoramento__WebhookUrl.</summary>
        public string WebhookUrl { get; set; } = "ENV";

        public static bool IsUnset(string? value) =>
            string.IsNullOrWhiteSpace(value) || value.Trim().Equals("ENV", StringComparison.OrdinalIgnoreCase);
    }
}
