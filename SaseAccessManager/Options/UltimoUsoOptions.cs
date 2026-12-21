namespace SaseAccessManager.Options
{
    /// <summary>Último uso do SASE por usuário (seção "UltimoUso").</summary>
    public class UltimoUsoOptions
    {
        public const string Section = "UltimoUso";

        /// <summary>Liga a coleta pelos logs de entrada da Microsoft. A do agent (SyncWorker) é sempre feita.</summary>
        public bool Habilitado { get; set; } = true;

        /// <summary>ID do Aplicativo (appId) do aplicativo empresarial "SASE" no Entra. Não é segredo.</summary>
        public string SaseAppId { get; set; } = "";

        /// <summary>Dias sem uso a partir dos quais o usuário aparece no filtro "Sem uso".</summary>
        public int DiasInatividade { get; set; } = 45;

        public static bool IsUnset(string? value) =>
            string.IsNullOrWhiteSpace(value) || value.Trim().Equals("ENV", StringComparison.OrdinalIgnoreCase);
    }
}
