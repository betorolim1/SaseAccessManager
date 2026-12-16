using System.Text;
using Microsoft.Extensions.Options;
using SaseAccessManager.Options;

namespace SaseAccessManager.Monitoring
{
    /// <summary>Posta um payload no Workflow do Teams, com até 3 tentativas. Nunca loga a URL.</summary>
    public class TeamsWebhookSender
    {
        private const int MaxTentativas = 3;

        private readonly HttpClient _http;
        private readonly IOptionsMonitor<MonitoramentoOptions> _options;
        private readonly ILogger<TeamsWebhookSender> _logger;

        /// <summary>Espera entre tentativas; substituível nos testes.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        public TeamsWebhookSender(HttpClient http, IOptionsMonitor<MonitoramentoOptions> options, ILogger<TeamsWebhookSender> logger)
        {
            _http = http;
            _options = options;
            _logger = logger;
        }

        public async Task<bool> EnviarAsync(string payloadJson, CancellationToken ct)
        {
            var url = _options.CurrentValue.WebhookUrl;
            if (MonitoramentoOptions.IsUnset(url))
            {
                _logger.LogWarning("Resumo do Teams não enviado: configure a variável Monitoramento__WebhookUrl.");
                return false;
            }

            string ultimoErro = "";
            for (var tentativa = 1; tentativa <= MaxTentativas; tentativa++)
            {
                try
                {
                    using var content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                    using var response = await _http.PostAsync(url, content, ct);
                    if (response.IsSuccessStatusCode)
                        return true;

                    var corpo = await response.Content.ReadAsStringAsync(ct);
                    ultimoErro = $"HTTP {(int)response.StatusCode}: {(corpo.Length <= 300 ? corpo : corpo[..300] + "…")}";
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    ultimoErro = DescreverErro(ex);
                }

                if (tentativa < MaxTentativas)
                    await Delay(TimeSpan.FromSeconds(2 * tentativa), ct);
            }

            _logger.LogError("Falha ao enviar o resumo ao Teams após {Tentativas} tentativas. Último erro: {Erro}", MaxTentativas, ultimoErro);
            return false;
        }

        /// <summary>
        /// Mensagem do erro mais a causa raiz. Em falhas de rede/TLS a mensagem de fora é genérica ("SSL connection
        /// could not be established") e o motivo real ("Connection reset by peer" = bloqueio de firewall,
        /// "remote certificate is invalid" = proxy inspecionando HTTPS) fica na exceção mais interna.
        /// </summary>
        public static string DescreverErro(Exception ex)
        {
            var raiz = ex.GetBaseException();
            return ReferenceEquals(raiz, ex) ? ex.Message : $"{ex.Message} → {raiz.Message}";
        }
    }
}
