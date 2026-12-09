using Microsoft.Identity.Client;

namespace SaseAccessManager.Notifications.Email
{
    public interface IGraphTokenProvider
    {
        Task<string> GetTokenAsync(CancellationToken ct);
    }

    /// <summary>
    /// Token de aplicação (client credentials) para o Microsoft Graph, com o app registration da seção AzureAd.
    /// Usa o MSAL direto porque o Microsoft.Identity.Web não é registrado em DEBUG. Singleton: o MSAL guarda o token em cache.
    /// </summary>
    public class GraphTokenProvider : IGraphTokenProvider
    {
        private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];

        private readonly Lazy<IConfidentialClientApplication> _app;

        public GraphTokenProvider(IConfiguration configuration)
        {
            _app = new Lazy<IConfidentialClientApplication>(() =>
            {
                var section = configuration.GetSection("AzureAd");
                var tenantId = section["TenantId"];
                var clientId = section["ClientId"];
                var secret = section["ClientSecret"];

                if (NotificacaoOptions.IsUnset(tenantId) || NotificacaoOptions.IsUnset(clientId) || NotificacaoOptions.IsUnset(secret))
                    throw new InvalidOperationException(
                        "AzureAd:TenantId/ClientId/ClientSecret não configurados; necessários para enviar e-mail pelo Graph.");

                return ConfidentialClientApplicationBuilder.Create(clientId)
                    .WithTenantId(tenantId)
                    .WithClientSecret(secret)
                    .Build();
            });
        }

        public async Task<string> GetTokenAsync(CancellationToken ct)
        {
            var result = await _app.Value.AcquireTokenForClient(Scopes).ExecuteAsync(ct);
            return result.AccessToken;
        }
    }
}
