using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SaseAccessManager.Models;
using SaseAccessManager.Options;

namespace SaseAccessManager.Services
{
    /// <summary>
    /// Lê os logins bem-sucedidos (interativos e não interativos) no app empresarial "SASE" pelos logs de entrada
    /// do Entra, com o token do SAM-Graph. Exige AuditLog.Read.All e licença P1 (logs de 30 dias). Usa a versão
    /// beta porque a v1.0 só traz logins interativos.
    /// </summary>
    public class EntraSignInCollector
    {
        private const string SignInsUrl = "https://graph.microsoft.com/beta/auditLogs/signIns";
        private const int MaxTentativas = 4;

        private readonly HttpClient _http;
        private readonly IEntraGroupTokenProvider _tokens;
        private readonly IOptionsMonitor<UltimoUsoOptions> _options;
        private readonly ILogger<EntraSignInCollector> _logger;

        /// <summary>Espera entre tentativas após 429/503 (substituível nos testes).</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        public EntraSignInCollector(
            HttpClient http, IEntraGroupTokenProvider tokens,
            IOptionsMonitor<UltimoUsoOptions> options, ILogger<EntraSignInCollector> logger)
        {
            _http = http;
            _tokens = tokens;
            _options = options;
            _logger = logger;
        }

        /// <summary>
        /// UPN (minúsculas) → último login (UTC) desde <paramref name="desdeUtc"/>. Null quando a coleta está
        /// desligada, sem app configurado ou sem permissão (401/403); outros erros viram HttpRequestException.
        /// </summary>
        public async Task<Dictionary<string, DateTime>?> LerAsync(DateTime desdeUtc, CancellationToken ct)
        {
            var o = _options.CurrentValue;
            if (!o.Habilitado || UltimoUsoOptions.IsUnset(o.SaseAppId))
                return null;

            var filtro =
                $"appId eq '{o.SaseAppId.Trim()}' and createdDateTime ge {desdeUtc.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ} " +
                "and status/errorCode eq 0 " +
                "and signInEventTypes/any(t: t eq 'interactiveUser' or t eq 'nonInteractiveUser')";

            string? url = $"{SignInsUrl}?$filter={Uri.EscapeDataString(filtro)}&$top=500";
            var porUpn = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

            while (url is not null)
            {
                using var response = await SendAsync(url, ct);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    _logger.LogWarning(
                        "Último uso: sem permissão para ler os logs de entrada (falta AuditLog.Read.All no SAM-Graph?). Só o agent será usado.");
                    return null;
                }

                if (!response.IsSuccessStatusCode)
                {
                    var texto = await response.Content.ReadAsStringAsync(ct);
                    throw new HttpRequestException(
                        $"Graph retornou {(int)response.StatusCode} ao ler os logs de entrada: {(texto.Length <= 300 ? texto : texto[..300] + "…")}",
                        null, response.StatusCode);
                }

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

                foreach (var item in json.RootElement.GetProperty("value").EnumerateArray())
                {
                    if (!item.TryGetProperty("userPrincipalName", out var upnEl) || upnEl.GetString() is not { Length: > 0 } upn)
                        continue;
                    if (!item.TryGetProperty("createdDateTime", out var dataEl) || !dataEl.TryGetDateTimeOffset(out var data))
                        continue;

                    var chave = upn.Trim().ToLowerInvariant();
                    var utc = data.UtcDateTime;
                    if (!porUpn.TryGetValue(chave, out var atual) || utc > atual)
                        porUpn[chave] = utc;
                }

                url = json.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
            }

            return porUpn;
        }

        /// <summary>De onde ler: o maior login já gravado menos 1 dia de folga, nunca antes dos 30 dias que o Entra guarda.</summary>
        public static DateTime CalcularDesde(DateTime? maiorGravadaUtc, DateTime agoraUtc)
        {
            var limite = agoraUtc.AddDays(-30);
            if (maiorGravadaUtc is null)
                return limite;

            var desde = maiorGravadaUtc.Value.AddDays(-1);
            return desde > limite ? desde : limite;
        }

        /// <summary>
        /// Usuários não removidos cujo UPN (e-mail do SAM convertido para o domínio do Entra) tem login mais recente
        /// que o gravado. Externos (sem UPN no Entra) ficam só com o agent.
        /// </summary>
        public static List<(Guid Id, DateTime DataUtc)> Cruzar(
            IEnumerable<TemporarySaseUser> locais, IReadOnlyDictionary<string, DateTime> porUpn)
        {
            var mapa = new Dictionary<string, DateTime>(porUpn, StringComparer.OrdinalIgnoreCase);
            var resultado = new List<(Guid, DateTime)>();

            foreach (var u in locais)
            {
                if (u.ST_USUARIO == UserStatus.Removed)
                    continue;

                var upn = EntraGroupService.MapearParaUpn(u.DS_EMAIL);
                if (upn is null || !mapa.TryGetValue(upn, out var data))
                    continue;

                if (u.DH_ULTIMO_LOGIN_ENTRA is null || u.DH_ULTIMO_LOGIN_ENTRA < data)
                    resultado.Add((u.ID_USUARIO_SASE, data));
            }

            return resultado;
        }

        /// <summary>GET com o token do SAM-Graph, repetindo em 429/503 conforme o Retry-After (1 a 60 s).</summary>
        private async Task<HttpResponseMessage> SendAsync(string url, CancellationToken ct)
        {
            for (var tentativa = 1; ; tentativa++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetTokenAsync(ct));

                var response = await _http.SendAsync(request, ct);

                var limitado = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable;
                if (!limitado || tentativa >= MaxTentativas)
                    return response;

                var espera = response.Headers.RetryAfter?.Delta
                             ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow)
                             ?? TimeSpan.FromSeconds(5 * tentativa);
                espera = TimeSpan.FromSeconds(Math.Clamp(espera.TotalSeconds, 1, 60));

                _logger.LogWarning("Graph respondeu {Status} nos logs de entrada; nova tentativa em {Espera:N0}s ({Tentativa}/{Max}).",
                    (int)response.StatusCode, espera.TotalSeconds, tentativa, MaxTentativas - 1);

                response.Dispose();
                await Delay(espera, ct);
            }
        }
    }
}
