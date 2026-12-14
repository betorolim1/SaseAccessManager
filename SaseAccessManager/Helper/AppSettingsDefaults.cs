using Microsoft.Extensions.Configuration.Json;

namespace SaseAccessManager.Helper
{
    /// <summary>
    /// Carrega o appsettings.Defaults.json (vem na imagem) ANTES do appsettings.json.
    /// Em produção o appsettings.json é um arquivo do servidor montado por cima do da imagem;
    /// assim os padrões do deploy valem para o que esse arquivo não define, e ele continua vencendo no resto.
    /// </summary>
    public static class AppSettingsDefaults
    {
        public const string FileName = "appsettings.Defaults.json";

        public static void Add(IConfigurationBuilder config)
        {
            var defaults = new JsonConfigurationSource { Path = FileName, Optional = true, ReloadOnChange = false };

            var appsettings = config.Sources
                .Select((source, index) => (source, index))
                .FirstOrDefault(s => s.source is JsonConfigurationSource j &&
                                     string.Equals(j.Path, "appsettings.json", StringComparison.OrdinalIgnoreCase));

            if (appsettings.source is null)
                config.Sources.Insert(0, defaults);
            else
                config.Sources.Insert(appsettings.index, defaults);
        }
    }
}
