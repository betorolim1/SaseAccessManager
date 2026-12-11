using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using SaseAccessManager.Options;

namespace SaseAccessManager.Services
{
    public interface IEntraGroupTokenProvider
    {
        Task<string> GetTokenAsync(CancellationToken ct);
    }

    /// <summary>
    /// Token de aplicação (client credentials) do app SAM-Graph, separado do app da seção AzureAd:
    /// ele só tem permissão no grupo "Allow Sase VPN". Singleton: o MSAL guarda o token em cache.
    /// </summary>
    public class EntraGroupTokenProvider : IEntraGroupTokenProvider
    {
        private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];

        private readonly Lazy<IConfidentialClientApplication> _app;

        public EntraGroupTokenProvider(IOptions<EntraGroupOptions> options)
        {
            _app = new Lazy<IConfidentialClientApplication>(() =>
            {
                var o = options.Value;

                if (EntraGroupOptions.IsUnset(o.TenantId) || EntraGroupOptions.IsUnset(o.ClientId) || EntraGroupOptions.IsUnset(o.ClientSecret))
                    throw new InvalidOperationException(
                        "EntraGroup:TenantId/ClientId/ClientSecret não configurados (o segredo vem da variável EntraGroup__ClientSecret).");

                return ConfidentialClientApplicationBuilder.Create(o.ClientId.Trim())
                    .WithTenantId(o.TenantId.Trim())
                    .WithClientSecret(o.ClientSecret.Trim())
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
