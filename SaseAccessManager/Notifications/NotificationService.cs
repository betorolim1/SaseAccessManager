using Microsoft.Extensions.Options;
using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Notifications.Email;
using SaseAccessManager.Services;

namespace SaseAccessManager.Notifications
{
    /// <summary>Uma execução diária: decide e envia avisos/lembretes às chefias e ao usuário.</summary>
    public class NotificationService
    {
        private readonly IAvisoStore _store;
        private readonly IEmailSender _email;
        private readonly RenewalTokenService _tokens;
        private readonly NotificacaoOptions _options;
        private readonly ILogger<NotificationService> _logger;

        public NotificationService(
            IAvisoStore store, IEmailSender email, RenewalTokenService tokens,
            IOptions<NotificacaoOptions> options, ILogger<NotificationService> logger)
        {
            _store = store;
            _email = email;
            _tokens = tokens;
            _options = options.Value;
            _logger = logger;
        }

        public async Task RunOnceAsync(IReadOnlyList<TemporarySaseUser> users, DateTime nowUtc, CancellationToken ct)
        {
            var candidates = users
                .Where(u => u.ST_USUARIO == UserStatus.Active &&
                            !u.IsAdmin &&
                            !string.IsNullOrWhiteSpace(u.DS_EMAIL_CHEFIA_1) &&
                            NotificationPolicy.InWindow(u.DH_EXPIRACAO, nowUtc, _options))
                .ToList();

            var sent = 0;
            var limite = _options.LimiteEnviosPorExecucao;
            bool LimiteAtingido() => limite.HasValue && sent >= limite.Value;

            foreach (var user in candidates)
            {
                ct.ThrowIfCancellationRequested();

                // O que não sair agora fica sem marca de envio e sai na próxima execução
                if (LimiteAtingido())
                {
                    _logger.LogWarning("Aviso de expiração: limite de {Limite} e-mail(s) por execução atingido; o restante fica para a próxima execução.", limite);
                    break;
                }

                // O próprio usuário nunca recebe link de renovação, mesmo cadastrado como chefia
                var proprio = EmailNormalizer.Normalize(user.DS_EMAIL);
                var chefias = new[] { user.DS_EMAIL_CHEFIA_1, user.DS_EMAIL_CHEFIA_2 }
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Select(c => EmailNormalizer.Normalize(c!))
                    .Where(c => c != proprio)
                    .Distinct()
                    .ToList();

                if (chefias.Count == 0)
                {
                    _logger.LogWarning("Aviso de expiração não enviado para {Usuario}: nenhuma chefia válida (a chefia cadastrada é o próprio usuário).", user.DS_EMAIL);
                    continue;
                }

                var aviso = await _store.GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO, ct);
                if (aviso.DH_RENOVACAO != null)
                    continue;

                foreach (var chefia in chefias)
                {
                    if (LimiteAtingido())
                        break;

                    var link = await _store.GetOrCreateLinkAsync(aviso.ID_AVISO_EXPIRACAO, chefia, nowUtc, ct);
                    var kind = NotificationPolicy.Due(user.DH_EXPIRACAO, nowUtc, link.DH_ENVIO_AVISO, link.DH_ENVIO_LEMBRETE, _options);
                    if (kind is null)
                        continue;

                    var url = _tokens.BuildUrl(link.ID_LINK_RENOVACAO);
#if DEBUG
                    _logger.LogInformation("[DEBUG] Link de renovação de {Usuario} para {Chefia}: {Url}", user.DS_EMAIL, chefia, url);
#endif
                    if (await TrySendAsync(EmailTemplates.AvisoChefia(user, chefia, url, nowUtc, kind.Value), user, kind.Value, ct))
                    {
                        await _store.MarkLinkSentAsync(link.ID_LINK_RENOVACAO, kind.Value, nowUtc, ct);
                        sent++;
                    }
                }

                var userKind = NotificationPolicy.Due(user.DH_EXPIRACAO, nowUtc, aviso.DH_ENVIO_AVISO_USUARIO, aviso.DH_ENVIO_LEMBRETE_USUARIO, _options);
                if (userKind is not null && !LimiteAtingido() &&
                    await TrySendAsync(EmailTemplates.AvisoUsuario(user, nowUtc, userKind.Value), user, userKind.Value, ct))
                {
                    await _store.MarkUserSentAsync(aviso.ID_AVISO_EXPIRACAO, userKind.Value, nowUtc, ct);
                    sent++;
                }
            }

            _logger.LogInformation("Aviso de expiração: {Candidatos} usuário(s) na janela, {Enviados} e-mail(s) enviado(s).",
                candidates.Count, sent);
        }

        private async Task<bool> TrySendAsync(EmailMessage message, TemporarySaseUser user, NoticeKind kind, CancellationToken ct)
        {
            try
            {
                await _email.SendAsync(message, ct);
                _logger.LogInformation("{Tipo} de expiração de {Usuario} enviado para {Destino}.",
                    kind, user.DS_EMAIL, string.Join(", ", message.To));
                return true;
            }
            // Timeout do HttpClient/MSAL também é OperationCanceledException: só para se o cancelamento foi pedido
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "Falha ao enviar {Tipo} de expiração de {Usuario} para {Destino}: {Erro}",
                    kind, user.DS_EMAIL, string.Join(", ", message.To), ex.GetBaseException().Message);
                return false;
            }
        }
    }
}
