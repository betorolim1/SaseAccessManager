using Microsoft.Extensions.Options;
using SaseAccessManager.Helper;
using SaseAccessManager.Monitoring;
using SaseAccessManager.Options;
using SaseAccessManager.Services;

namespace SaseAccessManager.Worker
{
    /// <summary>
    /// Posta no Teams o resumo da movimentação: terça a sábado, o dia anterior; segunda, o fim de semana;
    /// domingo não envia. Roda às Monitoramento:HoraExecucao:05 (Brasília).
    /// </summary>
    public class MonitoramentoWorker : BackgroundService
    {
        private readonly IServiceProvider _provider;
        private readonly IOptionsMonitor<MonitoramentoOptions> _options;
        private readonly ILogger<MonitoramentoWorker> _logger;

        public MonitoramentoWorker(IServiceProvider provider, IOptionsMonitor<MonitoramentoOptions> options, ILogger<MonitoramentoWorker> logger)
        {
            _provider = provider;
            _options = options;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Monitoramento iniciado.");

            // Sem execução ao iniciar, nem em DEBUG: não postar no canal a cada F5
            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitUntilNextRun(stoppingToken);
                await RunAsync(stoppingToken);
            }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            try
            {
                var o = _options.CurrentValue;
                if (!o.Habilitado)
                {
                    _logger.LogInformation("Resumo do Teams desligado (Monitoramento:Habilitado = false).");
                    return;
                }

                if (MonitoramentoOptions.IsUnset(o.WebhookUrl))
                {
                    _logger.LogWarning("Resumo do Teams não enviado: configure a variável Monitoramento__WebhookUrl.");
                    return;
                }

                var periodo = ResumoDiario.PeriodoParaExecucao(BrasiliaTime.Today(DateTime.UtcNow));
                if (periodo is not var (inicio, fim))
                {
                    _logger.LogInformation("Domingo: o resumo fica para segunda (fim de semana).");
                    return;
                }

                // HttpClient tipado é transitório: resolve por execução, não guarda no worker singleton
                using var scope = _provider.CreateScope();
                var sender = scope.ServiceProvider.GetRequiredService<TeamsWebhookSender>();
                var users = scope.ServiceProvider.GetRequiredService<PostgresUserStore>();
                var avisos = scope.ServiceProvider.GetRequiredService<IAvisoStore>();
                var (de, ate) = BrasiliaTime.PeriodoEmUtc(inicio, fim);
                var resumo = ResumoDiario.Montar(inicio, fim, await users.GetAll(), await avisos.GetRenovacoesAsync(de, ate, ct));

                var payloads = ResumoDiarioCard.Montar(resumo);
                for (var i = 0; i < payloads.Count; i++)
                {
                    if (!await sender.EnviarAsync(payloads[i], ct))
                    {
                        _logger.LogError("Resumo de {Inicio:dd/MM}–{Fim:dd/MM/yyyy} não enviado ao Teams (parou na mensagem {Parte} de {Total}).",
                            inicio, fim, i + 1, payloads.Count);
                        return;
                    }
                }

                _logger.LogInformation(
                    "Resumo de {Inicio:dd/MM}–{Fim:dd/MM/yyyy} enviado ao Teams (Criados {Criados}, Renovados {Renovados}, Vencidos {Vencidos}, Removidos {Removidos}, Licenças ativas {Licencas}; {Mensagens} mensagem(ns)).",
                    inicio, fim, resumo.Criados.Count, resumo.Renovados.Count, resumo.Vencidos.Count, resumo.Removidos.Count, resumo.LicencasAtivas, payloads.Count);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao montar ou enviar o resumo do Teams.");
            }
        }

        private async Task WaitUntilNextRun(CancellationToken token)
        {
            var nowBrasilia = BrasiliaTime.ToBrasilia(DateTime.UtcNow);
            var hora = _options.CurrentValue.HoraExecucao;

            var next = nowBrasilia.Date.AddHours(hora).AddMinutes(5);
            if (nowBrasilia >= next)
                next = next.AddDays(1);

            var delay = next - nowBrasilia;
            _logger.LogInformation("Próximo resumo do Teams em {Delay} ({NextRun:dd/MM/yyyy HH:mm}, Brasília).", delay, next);

            await Task.Delay(delay, token);
        }
    }
}
