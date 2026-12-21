using SaseAccessManager.Auth;
using SaseAccessManager.DTOs;
using SaseAccessManager.Helper;
using System.Net;
using System.Text.Json;

namespace SaseAccessManager.Services;

public class HttpSaseClient : ISaseClient
{
    private readonly HttpClient _http;
    private readonly ISaseAuthProvider _auth;
    private readonly ILogger<HttpSaseClient> _logger;

    public HttpSaseClient(HttpClient http, ISaseAuthProvider auth, ILogger<HttpSaseClient> logger)
    {
        _http = http;
        _auth = auth;
        _logger = logger;
    }

    public async Task<(bool Success, bool AlreadyExists, string? UserId, string? Error)> CreateUser(SaseCreateUserRequest request)
    {
        try
        {
            var body = new SaseCreateUserRequest
            {
                IdpType = request.IdpType,
                Email = request.Email,
                AccessGroups = request.AccessGroups,
                EmailVerified = request.EmailVerified,
                InviteMessage = request.InviteMessage,
                Origin = request.Origin,
                ProfileData = new SaseProfileData
                {
                    FirstName = request.ProfileData.FirstName,
                    LastName = request.ProfileData.LastName
                }
            };

            var httpRequest = new HttpRequestMessage(HttpMethod.Post, "users")
            {
                Content = JsonContent.Create(
                    body,
                    options: new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                    })
            };

            var response = await SendAsync(httpRequest, CancellationToken.None);

            var content = await response.Content.ReadAsStringAsync();

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                _logger.LogWarning("SASE recusou a criação de {Email}: e-mail já existe (409). Resposta: {Corpo}",
                    request.Email, content);
                return (false, true, null, "USER_ALREADY_EXISTS");
            }

            if (!response.IsSuccessStatusCode)
                return (false, false, null, $"HTTP {(int)response.StatusCode}: {content}");

            using var json = JsonDocument.Parse(content);
            var id = json.RootElement.GetProperty("id").GetString();

            return (true, false, id, null);
        }
        catch (Exception ex)
        {
            return (false, false, null, ex.Message);
        }
    }

    public async Task<SaseUserDto?> GetUserByEmailAsync(string email, CancellationToken ct = default)
    {
        var lookup = await LookupUserByEmailAsync(email, ct);
        return lookup.Status == SaseLookupStatus.Active ? lookup.User : null;
    }

    public async Task<SaseUserLookup> LookupUserByEmailAsync(string email, CancellationToken ct = default)
    {
        try
        {
            // O SASE recusa (409) se o e-mail bater com o email OU com o username de outra conta,
            // inclusive encerrada. Busca primeiro pelo email; se nada bater, varre a lista inteira,
            // porque a API não filtra por username. Só roda depois de um 409, então o custo é aceitável.
            var (mesmoEmail, erro) = await BuscarAsync(email, ct);
            if (erro == null && mesmoEmail.Count == 0)
                (mesmoEmail, erro) = await VarrerListaAsync(email, ct);

            if (erro != null)
            {
                _logger.LogWarning("Busca de {Email} no SASE falhou: {Erro}", email, erro);
                return new SaseUserLookup(SaseLookupStatus.Failed, null, erro);
            }

            var ativo = mesmoEmail.FirstOrDefault(u => !u.Terminated);
            if (ativo != null)
                return new SaseUserLookup(SaseLookupStatus.Active, ativo, null);

            var encerrado = mesmoEmail.FirstOrDefault();
            if (encerrado != null)
                return new SaseUserLookup(SaseLookupStatus.Terminated, encerrado, null);

            return new SaseUserLookup(SaseLookupStatus.NotFound, null, null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Busca de {Email} no SASE falhou", email);
            return new SaseUserLookup(SaseLookupStatus.Failed, null, ex.Message);
        }
    }

    private async Task<(List<SaseUserDto> Encontrados, string? Erro)> BuscarAsync(string email, CancellationToken ct)
    {
        var q = Uri.EscapeDataString(JsonSerializer.Serialize(new { email }));
        var (pagina, erro) = await LerPaginaAsync($"users?page=1&limit=25&q={q}&qType=partial", ct);
        return (Coincidentes(pagina, email), erro);
    }

    private async Task<(List<SaseUserDto> Encontrados, string? Erro)> VarrerListaAsync(string email, CancellationToken ct)
    {
        const int limit = 100;
        const int maxPaginas = 100; // trava de segurança contra laço infinito
        var encontrados = new List<SaseUserDto>();

        for (var page = 1; page <= maxPaginas; page++)
        {
            var (pagina, erro) = await LerPaginaAsync($"users?page={page}&limit={limit}", ct);
            if (erro != null)
                return (encontrados, erro);

            encontrados.AddRange(Coincidentes(pagina, email));

            if (pagina.Count < limit)
                break;
        }

        return (encontrados, null);
    }

    private async Task<(List<SaseUserDto> Pagina, string? Erro)> LerPaginaAsync(string url, CancellationToken ct)
    {
        var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, url), ct);

        if (!response.IsSuccessStatusCode)
            return ([], $"HTTP {(int)response.StatusCode}");

        var stream = await response.Content.ReadAsStreamAsync(ct);
        var result = await JsonSerializer.DeserializeAsync<SaseUserSearchResponse>(
            stream, JsonOptions.Default, ct);

        return (result?.Data ?? [], null);
    }

    // O 409 vale tanto para o email quanto para o username de outra conta.
    private static List<SaseUserDto> Coincidentes(List<SaseUserDto> usuarios, string email) =>
        usuarios
            .Where(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(u.Username, email, StringComparison.OrdinalIgnoreCase))
            .ToList();

    public async Task<(bool Success, string? Error)> DeleteUser(string saseUserId)
    {
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, $"users/{saseUserId}");

            var response = await SendAsync(request, CancellationToken.None);

            if (response.IsSuccessStatusCode ||
                response.StatusCode == HttpStatusCode.NotFound)
                return (true, null);

            var content = await response.Content.ReadAsStringAsync();
            return (false, $"HTTP {(int)response.StatusCode}: {content}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<IReadOnlyList<GroupItem>> GetGroupsAsync(CancellationToken ct)
    {
        try
        {
            var request = new HttpRequestMessage(
                HttpMethod.Get,
                "groups?page=1&limit=200");

            var response = await SendAsync(request, ct);

            if (!response.IsSuccessStatusCode)
                return [];

            var stream = await response.Content.ReadAsStreamAsync(ct);

            var result = await JsonSerializer.DeserializeAsync<GroupResponse>(
                stream,
                JsonOptions.Default,
                ct);

            return result?.Data ?? [];
        }
        catch
        {
            return [];
        }
    }

    public async Task<(bool Success, string? Error)> AddUserToGroup(string groupId, string userId)
    {
        try
        {
            var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"groups/{groupId}/member/{userId}");

            var response = await SendAsync(request, CancellationToken.None);

            if (response.IsSuccessStatusCode)
                return (true, null);

            var content = await response.Content.ReadAsStringAsync();

            return (false, $"HTTP {(int)response.StatusCode}: {content}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Success, string? Error)> RemoveUserFromGroup(string groupId, string userId)
    {
        try
        {
            var request = new HttpRequestMessage(
                HttpMethod.Delete,
                $"groups/{groupId}/member/{userId}");

            var response = await SendAsync(request, CancellationToken.None);

            if (response.IsSuccessStatusCode ||
                response.StatusCode == HttpStatusCode.NotFound)
                return (true, null);

            var content = await response.Content.ReadAsStringAsync();

            return (false, $"HTTP {(int)response.StatusCode}: {content}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var token = await _auth.GetAccessTokenAsync(ct);
        request.Headers.Authorization = new("Bearer", token);

        var response = await _http.SendAsync(request, ct);

        if (response.StatusCode != HttpStatusCode.Unauthorized)
            return response;

        await _auth.InvalidateAsync();

        var retry = await CloneAsync(request);

        token = await _auth.GetAccessTokenAsync(ct);
        retry.Headers.Authorization = new("Bearer", token);

        response.Dispose();

        return await _http.SendAsync(retry, ct);
    }

    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage request)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);

        foreach (var h in request.Headers)
            clone.Headers.TryAddWithoutValidation(h.Key, h.Value);

        if (request.Content != null)
        {
            var ms = new MemoryStream();
            await request.Content.CopyToAsync(ms);
            ms.Position = 0;

            clone.Content = new StreamContent(ms);

            foreach (var h in request.Content.Headers)
                clone.Content.Headers.Add(h.Key, h.Value);
        }

        return clone;
    }

    public async Task<List<SaseUserDto>> GetAllUsersAsync(CancellationToken ct = default)
    {
        var allUsers = new List<SaseUserDto>();
        var page = 1;
        const int limit = 100;

        while (true)
        {
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Get,
                    $"users?page={page}&limit={limit}");

                var response = await SendAsync(request, ct);

                if (!response.IsSuccessStatusCode)
                    break;

                var stream = await response.Content.ReadAsStreamAsync(ct);
                var result = await JsonSerializer.DeserializeAsync<SaseUserSearchResponse>(
                    stream, JsonOptions.Default, ct);

                if (result?.Data == null || result.Data.Count == 0)
                    break;

                allUsers.AddRange(result.Data.Where(u => !u.Terminated));

                if (result.Data.Count < limit)
                    break;

                page++;
            }
            catch
            {
                break;
            }
        }

        return allUsers;
    }
}