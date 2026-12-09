using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace SaseAccessManager.Notifications.Email
{
    /// <summary>Envia pelo endpoint sendMail do Microsoft Graph, a partir da caixa Notificacao:Remetente.</summary>
    public class GraphEmailSender : IEmailSender
    {
        private readonly HttpClient _http;
        private readonly IGraphTokenProvider _tokens;
        private readonly NotificacaoOptions _options;

        public GraphEmailSender(HttpClient http, IGraphTokenProvider tokens, IOptions<NotificacaoOptions> options)
        {
            _http = http;
            _tokens = tokens;
            _options = options.Value;
        }

        public async Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            if (NotificacaoOptions.IsUnset(_options.Remetente))
                throw new InvalidOperationException("Notificacao:Remetente não configurado.");

            var url = $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(_options.Remetente.Trim())}/sendMail";

            var payload = new
            {
                message = new
                {
                    subject = message.Subject,
                    body = new { contentType = "HTML", content = message.HtmlBody },
                    toRecipients = message.To.Select(a => new { emailAddress = new { address = a } })
                },
                // Cópia nos Itens Enviados da caixa remetente: a equipe acompanha os envios por lá
                saveToSentItems = true
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(payload)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetTokenAsync(ct));

            using var response = await _http.SendAsync(request, ct);

            if (response.StatusCode != HttpStatusCode.Accepted)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                throw new HttpRequestException(
                    $"Graph sendMail retornou {(int)response.StatusCode} {response.StatusCode}: {body}",
                    null, response.StatusCode);
            }
        }
    }
}
