using Microsoft.Extensions.Options;

namespace SaseAccessManager.Notifications.Email
{
    /// <summary>
    /// Usado em DEBUG: nenhum e-mail sai para o destinatário real. Tudo vai para Notificacao:RedirecionarPara,
    /// com os destinatários originais no assunto. Sem endereço de teste configurado, recusa o envio.
    /// </summary>
    public class RedirectingEmailSender : IEmailSender
    {
        private readonly IEmailSender _inner;
        private readonly NotificacaoOptions _options;

        public RedirectingEmailSender(IEmailSender inner, IOptions<NotificacaoOptions> options)
        {
            _inner = inner;
            _options = options.Value;
        }

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            if (NotificacaoOptions.IsUnset(_options.RedirecionarPara))
                throw new InvalidOperationException(
                    "DEBUG: Notificacao:RedirecionarPara não configurado; envio recusado para não chegar a destinatários reais.");

            var redirected = message with
            {
                To = [_options.RedirecionarPara!.Trim()],
                Subject = $"[TESTE → {string.Join(", ", message.To)}] {message.Subject}"
            };

            return _inner.SendAsync(redirected, ct);
        }
    }
}
