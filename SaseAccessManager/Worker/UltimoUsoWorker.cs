using SaseAccessManager.Helper;
using SaseAccessManager.Services;

namespace SaseAccessManager.Worker
{
    /// <summary>
    /// Todo dia à 01:00 (Brasília) lê os logins no app "SASE" pelos logs de entrada da Microsoft e grava o último
    /// de cada usuário (dh_ultimo_login_entra). Se uma noite falhar, a seguinte recupera o período (ver CalcularDesde).
    /// </summary>
    public class UltimoUsoWorker : BackgroundService
    {
        private const int HoraExecucao = 1;

        private readonly IServiceProvider _provider;
        private readonly ILogger<UltimoUsoWorker> _logger;

        public UltimoUsoWorker(IServiceProvider provider, ILogger<UltimoUsoWorker> logger)
        {
            _provider = provider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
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
                using var scope = _provider.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<PostgresUserStore>();
                var collector = scope.ServiceProvider.GetRequiredService<EntraSignInCollector>();

                var users = await store.GetAll();
                var desde = EntraSignInCollector.CalcularDesde(users.Max(u => u.DH_ULTIMO_LOGIN_ENTRA), DateTime.UtcNow);

                var porUpn = await collector.LerAsync(desde, ct);
                if (porUpn is null)
                    return; // desligado, sem app configurado ou sem permissão (o coletor já registrou o motivo)

                var atualizados = 0;
                foreach (var (id, data) in EntraSignInCollector.Cruzar(users, porUpn))
                {
                    if (await store.RegistrarLoginEntra(id, data))
                        atualizados++;
                }

                _logger.LogInformation(
                    "Último uso (Microsoft): login de {Lidos} usuário(s) lido(s) desde {Desde:dd/MM HH:mm} (Brasília), {Atualizados} usuário(s) atualizado(s).",
                    porUpn.Count, BrasiliaTime.ToBrasilia(desde), atualizados);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao coletar o último uso pela Microsoft: {Erro}", ex.GetBaseException().Message);
            }
        }

        private async Task WaitUntilNextRun(CancellationToken token)
        {
            var nowBrasilia = BrasiliaTime.ToBrasilia(DateTime.UtcNow);

            var next = nowBrasilia.Date.AddHours(HoraExecucao);
            if (nowBrasilia >= next)
                next = next.AddDays(1);

            var delay = next - nowBrasilia;
            _logger.LogInformation("Próxima coleta de último uso em {Delay} ({NextRun:dd/MM/yyyy HH:mm}, Brasília).", delay, next);

            await Task.Delay(delay, token);
        }
    }
}
