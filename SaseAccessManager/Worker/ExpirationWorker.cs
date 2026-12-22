using SaseAccessManager.Models;
using SaseAccessManager.Services;

namespace SaseAccessManager.Worker
{
    public class ExpirationWorker : BackgroundService
    {
        private readonly IServiceProvider _provider;
        private readonly ILogger<ExpirationWorker> _logger;

        public ExpirationWorker(IServiceProvider provider, ILogger<ExpirationWorker> logger)
        {
            _provider = provider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Expiration Worker iniciado.");

            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitUntilNextRun(stoppingToken);

                try
                {
                    using var scope = _provider.CreateScope();
                    var store = scope.ServiceProvider.GetRequiredService<PostgresUserStore>();
                    var userService = scope.ServiceProvider.GetRequiredService<UserService>();

                    var users = await store.GetAll();

                    // Admins não expiram: a API do SASE não permite excluí-los
                    var expired = users
                        .Where(x => x.ST_USUARIO == UserStatus.Active &&
                                    !x.IsAdmin &&
                                    x.DH_EXPIRACAO <= DateTime.UtcNow)
                        .ToList();

                    if (expired.Count == 0)
                    {
                        _logger.LogInformation("Nenhum usuário expirado para remover da lista hoje.");
                    }
                    else
                    {
                        _logger.LogInformation($"Encontrados {expired.Count} usuários expirados.");

                        foreach (var user in expired)
                        {
                            var brasilia = TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");
                            var dataBrasilia = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, brasilia);

                            var texto = $"{dataBrasilia:dd/MM/yyyy HH:mm} Horário de Brasília";

                            _logger.LogInformation($"Removendo usuário expirado: {user.DS_EMAIL}");
                            await userService.Remove(user.ID_USUARIO_SASE, $"Removido automaticamente por expiração em {texto}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Erro ao processar expiração: {Erro}", ex.GetBaseException().Message);
                }
            }
        }

        private async Task WaitUntilNextRun(CancellationToken token)
        {
            var now = DateTime.Now;
            var nextRun = DateTime.Today.AddHours(3);

            if (now >= nextRun)
                nextRun = nextRun.AddDays(1);

            var delay = nextRun - now;

            await Task.Delay(delay, token);
        }
    }
}