using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SaseAccessManager.Options;

namespace SaseAccessManager.Services
{
    public enum EntraGroupStatus { Ok, Ignorado, Erro }

    public record EntraGroupResult(EntraGroupStatus Status, string? Upn = null, string? Error = null)
    {
        public bool Falhou => Status == EntraGroupStatus.Erro;

        public static readonly EntraGroupResult Desabilitado = new(EntraGroupStatus.Ignorado);
    }

    /// <summary>Membro (usuário) do grupo no Entra.</summary>
    public record EntraGroupMember(string Id, string Upn);

    public interface IEntraGroupService
    {
        bool Enabled { get; }

        /// <summary>Adiciona ao grupo (idempotente). Externos e integração desligada voltam como Ignorado.</summary>
        Task<EntraGroupResult> AdicionarAsync(string emailSam, string origem, CancellationToken ct = default);

        /// <summary>Remove do grupo (idempotente). Externos e integração desligada voltam como Ignorado.</summary>
        Task<EntraGroupResult> RemoverAsync(string emailSam, string origem, CancellationToken ct = default);

        Task<string?> ObterUserIdAsync(string upn, CancellationToken ct = default);
        Task<List<EntraGroupMember>> ListarMembrosAsync(CancellationToken ct = default);
        Task AdicionarPorIdAsync(string userId, CancellationToken ct = default);
        Task RemoverPorIdAsync(string userId, CancellationToken ct = default);
    }

    /// <summary>
    /// Controla a associação ao grupo "Allow Sase VPN" pelo Microsoft Graph (HttpClient + MSAL, mesmo padrão
    /// do GraphEmailSender). Com o app SASE exigindo atribuição, só quem está no grupo consegue logar via Microsoft.
    /// </summary>
    public class EntraGroupService : IEntraGroupService
    {
        private const string GraphBase = "https://graph.microsoft.com/v1.0/";
        private const int MaxTentativas = 4;

        /// <summary>Domínio do e-mail no SAM → domínio do UPN no Entra. Outros domínios são externos (login próprio do SASE).</summary>
        private static readonly Dictionary<string, string> DominioUpn = new(StringComparer.OrdinalIgnoreCase)
        {
            ["agro.gov.br"] = "agricultura.gov.br",
            ["apoio.agro.gov.br"] = "agricultura.gov.br",
            ["agricultura.gov.br"] = "agricultura.gov.br",
            ["apoio.mda.gov.br"] = "mdaunmanaged.online",
            ["mda.gov.br"] = "mdaunmanaged.online",
            ["mdaunmanaged.online"] = "mdaunmanaged.online",
            ["apoio.mpa.gov.br"] = "mpa.gov.br",
            ["mpa.gov.br"] = "mpa.gov.br",
            ["inmet.gov.br"] = "inmet.gov.br",
        };

        private readonly HttpClient _http;
        private readonly IEntraGroupTokenProvider _tokens;
        private readonly IOptionsMonitor<EntraGroupOptions> _options;
        private readonly ILogger<EntraGroupService> _logger;

        /// <summary>Espera entre tentativas após 429/503 (substituível nos testes).</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        public EntraGroupService(
            HttpClient http, IEntraGroupTokenProvider tokens,
            IOptionsMonitor<EntraGroupOptions> options, ILogger<EntraGroupService> logger)
        {
            _http = http;
            _tokens = tokens;
            _options = options;
            _logger = logger;
        }

        public bool Enabled => _options.CurrentValue.Enabled;

        private string GroupId
        {
            get
            {
                var id = _options.CurrentValue.GroupId;
                if (EntraGroupOptions.IsUnset(id))
                    throw new InvalidOperationException("EntraGroup:GroupId não configurado.");
                return id.Trim();
            }
        }

        /// <summary>UPN do Entra para o e-mail do SAM, ou null para usuário externo.</summary>
        public static string? MapearParaUpn(string? emailSam)
        {
            if (string.IsNullOrWhiteSpace(emailSam))
                return null;

            var email = emailSam.Trim().ToLowerInvariant();
            var at = email.LastIndexOf('@');
            if (at <= 0 || at == email.Length - 1)
                return null;

            return DominioUpn.TryGetValue(email[(at + 1)..], out var dominio)
                ? $"{email[..at]}@{dominio}"
                : null;
        }

        public async Task<EntraGroupResult> AdicionarAsync(string emailSam, string origem, CancellationToken ct = default)
        {
            if (!Enabled)
                return EntraGroupResult.Desabilitado;

            var upn = MapearParaUpn(emailSam);
            if (upn is null)
            {
                _logger.LogInformation("Grupo Entra: {Email} é externo (login próprio do SASE); não entra no grupo ({Origem}).", emailSam, origem);
                return new EntraGroupResult(EntraGroupStatus.Ignorado);
            }

            try
            {
                var userId = await ObterUserIdAsync(upn, ct);
                if (userId is null)
                {
                    var erro = $"Usuário {upn} não encontrado no Entra ID.";
                    _logger.LogError("Grupo Entra: falha ao adicionar {Email} ({Origem}): {Erro}", emailSam, origem, erro);
                    return new EntraGroupResult(EntraGroupStatus.Erro, upn, erro);
                }

                await AdicionarPorIdAsync(userId, ct);
                _logger.LogInformation("Grupo Entra: {Email} (UPN {Upn}) adicionado ao grupo ({Origem}).", emailSam, upn, origem);
                return new EntraGroupResult(EntraGroupStatus.Ok, upn);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError("Grupo Entra: falha ao adicionar {Email} (UPN {Upn}) ({Origem}): {Erro}", emailSam, upn, origem, ex.Message);
                return new EntraGroupResult(EntraGroupStatus.Erro, upn, ex.Message);
            }
        }

        public async Task<EntraGroupResult> RemoverAsync(string emailSam, string origem, CancellationToken ct = default)
        {
            if (!Enabled)
                return EntraGroupResult.Desabilitado;

            var upn = MapearParaUpn(emailSam);
            if (upn is null)
            {
                _logger.LogInformation("Grupo Entra: {Email} é externo; nada a remover do grupo ({Origem}).", emailSam, origem);
                return new EntraGroupResult(EntraGroupStatus.Ignorado);
            }

            try
            {
                var userId = await ObterUserIdAsync(upn, ct);
                if (userId is null)
                {
                    // Sem conta no Entra não há como estar no grupo
                    _logger.LogWarning("Grupo Entra: {Upn} não existe no Entra; nada a remover ({Origem}).", upn, origem);
                    return new EntraGroupResult(EntraGroupStatus.Ok, upn);
                }

                await RemoverPorIdAsync(userId, ct);
                _logger.LogInformation("Grupo Entra: {Email} (UPN {Upn}) removido do grupo ({Origem}).", emailSam, upn, origem);
                return new EntraGroupResult(EntraGroupStatus.Ok, upn);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError("Grupo Entra: falha ao remover {Email} (UPN {Upn}) ({Origem}): {Erro}", emailSam, upn, origem, ex.Message);
                return new EntraGroupResult(EntraGroupStatus.Erro, upn, ex.Message);
            }
        }

        public async Task<string?> ObterUserIdAsync(string upn, CancellationToken ct = default)
        {
            var url = $"{GraphBase}users/{Uri.EscapeDataString(upn)}?$select=id,userPrincipalName";

            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);

            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            await EnsureSuccess(response, "consultar usuário", ct);

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.GetProperty("id").GetString();
        }

        public async Task AdicionarPorIdAsync(string userId, CancellationToken ct = default)
        {
            var url = $"{GraphBase}groups/{GroupId}/members/$ref";
            var body = new Dictionary<string, string> { ["@odata.id"] = $"{GraphBase}directoryObjects/{userId}" };

            using var response = await SendAsync(
                () => new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) }, ct);

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var text = await response.Content.ReadAsStringAsync(ct);
                // Já é membro: o Graph responde 400 "One or more added object references already exist"
                if (text.Contains("already exist", StringComparison.OrdinalIgnoreCase))
                    return;

                throw new HttpRequestException($"Graph retornou 400 ao adicionar ao grupo: {Resumo(text)}", null, response.StatusCode);
            }

            await EnsureSuccess(response, "adicionar ao grupo", ct);
        }

        public async Task RemoverPorIdAsync(string userId, CancellationToken ct = default)
        {
            var url = $"{GraphBase}groups/{GroupId}/members/{Uri.EscapeDataString(userId)}/$ref";

            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, url), ct);

            // 404: já não era membro
            if (response.StatusCode == HttpStatusCode.NotFound)
                return;

            await EnsureSuccess(response, "remover do grupo", ct);
        }

        public async Task<List<EntraGroupMember>> ListarMembrosAsync(CancellationToken ct = default)
        {
            var members = new List<EntraGroupMember>();
            string? url = $"{GraphBase}groups/{GroupId}/members?$select=id,userPrincipalName&$top=999";

            while (url is not null)
            {
                var pagina = url;
                using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, pagina), ct);
                await EnsureSuccess(response, "listar membros do grupo", ct);

                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

                foreach (var item in json.RootElement.GetProperty("value").EnumerateArray())
                {
                    // Só usuários: grupos aninhados ou dispositivos não são controlados pelo SAM
                    var tipo = item.TryGetProperty("@odata.type", out var t) ? t.GetString() : null;
                    if (tipo is not null && tipo != "#microsoft.graph.user")
                        continue;

                    var id = item.GetProperty("id").GetString();
                    var upn = item.TryGetProperty("userPrincipalName", out var u) ? u.GetString() : null;

                    if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(upn))
                        members.Add(new EntraGroupMember(id, upn));
                }

                url = json.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
            }

            return members;
        }

        /// <summary>Envia com o token do SAM-Graph, repetindo em 429/503 conforme o Retry-After.</summary>
        private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build, CancellationToken ct)
        {
            for (var tentativa = 1; ; tentativa++)
            {
                using var request = build();
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetTokenAsync(ct));

                var response = await _http.SendAsync(request, ct);

                var limitado = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable;
                if (!limitado || tentativa >= MaxTentativas)
                    return response;

                var espera = response.Headers.RetryAfter?.Delta
                             ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow)
                             ?? TimeSpan.FromSeconds(5 * tentativa);
                espera = TimeSpan.FromSeconds(Math.Clamp(espera.TotalSeconds, 1, 60));

                _logger.LogWarning("Graph respondeu {Status}; nova tentativa em {Espera:N0}s ({Tentativa}/{Max}).",
                    (int)response.StatusCode, espera.TotalSeconds, tentativa, MaxTentativas - 1);

                response.Dispose();
                await Delay(espera, ct);
            }
        }

        private static async Task EnsureSuccess(HttpResponseMessage response, string acao, CancellationToken ct)
        {
            if (response.IsSuccessStatusCode)
                return;

            var text = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"Graph retornou {(int)response.StatusCode} ao {acao}: {Resumo(text)}", null, response.StatusCode);
        }

        private static string Resumo(string text) => text.Length <= 300 ? text : text[..300] + "…";
    }
}
