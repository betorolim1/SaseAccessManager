namespace SaseAccessManager.Notifications
{
    /// <summary>Seção "Notificacao" do appsettings / variáveis de ambiente (Notificacao__*).</summary>
    public class NotificacaoOptions
    {
        public const string Section = "Notificacao";

        public bool Habilitado { get; set; }
        public string Remetente { get; set; } = "";
        public string UrlBase { get; set; } = "";
        public string ChaveAssinatura { get; set; } = "";
        public int DiasAviso { get; set; } = 15;
        public int DiasLembrete { get; set; } = 3;
        public int HoraExecucao { get; set; } = 8;

        /// <summary>Só em DEBUG: todos os e-mails vão para este endereço.</summary>
        public string? RedirecionarPara { get; set; }

        /// <summary>Caixa da equipe avisada a cada renovação feita por chefia (vazio = não envia).</summary>
        public string? EmailEquipe { get; set; }

        /// <summary>
        /// Máximo de avisos/lembretes enviados por execução do worker (vazio = sem limite).
        /// O que passar do limite fica para a próxima execução. Em DEBUG vale 5 se não configurado.
        /// </summary>
        public int? LimiteEnviosPorExecucao { get; set; }

        /// <summary>Valor vazio ou o marcador "ENV" do appsettings.</summary>
        public static bool IsUnset(string? value) =>
            string.IsNullOrWhiteSpace(value) || value.Trim().Equals("ENV", StringComparison.OrdinalIgnoreCase);
    }
}
