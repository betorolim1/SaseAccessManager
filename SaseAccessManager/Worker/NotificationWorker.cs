using Microsoft.Extensions.Options;
using SaseAccessManager.Helper;
using SaseAccessManager.Notifications;
using SaseAccessManager.Services;

namespace SaseAccessManager.Worker
{
    /// <summary>
    /// Avisa as chefias (e o usuário) antes da expiração. Roda uma vez por dia em Notificacao:HoraExecucao (Brasília).
    /// Em DEBUG roda também logo ao iniciar, para testar sem esperar o horário.
    /// </summary>
    public class NotificationWorker : BackgroundService
    {
        private readonly IServiceProvider _provider;
        private readonly ILogger<NotificationWorker> _logger;
        private readonly IOptionsMonitor<NotificacaoOptions> _options;

        public NotificationWorker(IServiceProvider provider, ILogger<NotificationWorker> logger, IOptionsMonitor<NotificacaoOptions> options)
        {
            _provider = provider;
            _logger = logger;
            _options = options;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Notification Worker iniciado.");

#if DEBUG
            await RunAsync(stoppingToken);
#endif

            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitUntilNextRun(stoppingToken);
                await RunAsync(stoppingToken);
            }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            var o = _options.CurrentValue;

            if (!o.Habilitado)
            {
                _logger.LogInformation("Aviso de expiração desabilitado (Notificacao:Habilitado = false).");
                return;
            }

            if (NotificacaoOptions.IsUnset(o.ChaveAssinatura) || NotificacaoOptions.IsUnset(o.Remetente) || NotificacaoOptions.IsUnset(o.UrlBase))
            {
                _logger.LogError("Aviso de expiração não executado: configure Notificacao:ChaveAssinatura, Remetente e UrlBase.");
                return;
            }

            try
            {
                using var scope = _provider.CreateScope();
                var avisos = scope.ServiceProvider.GetRequiredService<IAvisoStore>();
                var users = scope.ServiceProvider.GetRequiredService<PostgresUserStore>();
                var service = scope.ServiceProvider.GetRequiredService<NotificationService>();

                await using var runLock = await avisos.TryAcquireRunLockAsync(ct);
                if (runLock == null)
                {
                    _logger.LogWarning("Aviso de expiração já está rodando em outra instância; execução ignorada.");
                    return;
                }

                await service.RunOnceAsync(await users.GetAll(), DateTime.UtcNow, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao processar aviso de expiração: {Erro}", ex.GetBaseException().Message);
            }
        }

        private async Task WaitUntilNextRun(CancellationToken token)
        {
            var nowUtc = DateTime.UtcNow;
            var nowBrasilia = BrasiliaTime.ToBrasilia(nowUtc);

            var hora = _options.CurrentValue.HoraExecucao;
            var next = nowBrasilia.Date.AddHours(hora);
            if (nowBrasilia >= next)
                next = next.AddDays(1);

            var delay = next - nowBrasilia;

            // Mostra no modal Logs o horário que vale de fato (appsettings ou variável de ambiente)
            _logger.LogInformation(
                "Próximo aviso de expiração em {Delay} ({NextRun:dd/MM/yyyy HH:mm}, Brasília; Notificacao:HoraExecucao = {Hora}).",
                delay, next, hora);

            await Task.Delay(delay, token);
        }
    }
}
