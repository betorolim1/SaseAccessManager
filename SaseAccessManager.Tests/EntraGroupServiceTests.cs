using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SaseAccessManager.Options;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class EntraGroupServiceTests
{
    private const string GroupId = "grp-1";

    /// <summary>Responde pela função informada e guarda as requisições.</summary>
    private sealed class RouteHandler(Func<HttpRequestMessage, HttpResponseMessage> route) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Method, Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri)));
            return Task.FromResult(route(request));
        }
    }

    private sealed class StubToken : IEntraGroupTokenProvider
    {
        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("tok");
    }

    private sealed class Monitor(EntraGroupOptions value) : IOptionsMonitor<EntraGroupOptions>
    {
        public EntraGroupOptions CurrentValue => value;
        public EntraGroupOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<EntraGroupOptions, string?> listener) => null;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private static (EntraGroupService Service, RouteHandler Handler, List<TimeSpan> Esperas) Novo(
        Func<HttpRequestMessage, HttpResponseMessage> route, bool enabled = true)
    {
        var handler = new RouteHandler(route);
        var esperas = new List<TimeSpan>();
        var service = new EntraGroupService(
            new HttpClient(handler), new StubToken(),
            new Monitor(new EntraGroupOptions { Enabled = enabled, GroupId = GroupId }),
            NullLogger<EntraGroupService>.Instance)
        {
            Delay = (t, _) => { esperas.Add(t); return Task.CompletedTask; }
        };
        return (service, handler, esperas);
    }

    [Theory]
    [InlineData("fulano@agro.gov.br", "fulano@agricultura.gov.br")]
    [InlineData("fulano@apoio.agro.gov.br", "fulano@agricultura.gov.br")]
    [InlineData("fulano@agricultura.gov.br", "fulano@agricultura.gov.br")]
    [InlineData("fulano@apoio.mda.gov.br", "fulano@mdaunmanaged.online")]
    [InlineData("fulano@mda.gov.br", "fulano@mdaunmanaged.online")]
    [InlineData("fulano@mdaunmanaged.online", "fulano@mdaunmanaged.online")]
    [InlineData("fulano@apoio.mpa.gov.br", "fulano@mpa.gov.br")]
    [InlineData("fulano@mpa.gov.br", "fulano@mpa.gov.br")]
    [InlineData("fulano@inmet.gov.br", "fulano@inmet.gov.br")]
    [InlineData("  Fulano.Silva@AGRO.gov.br ", "fulano.silva@agricultura.gov.br")]
    public void MapearParaUpn_DominiosDoEntra(string email, string upn) =>
        Assert.Equal(upn, EntraGroupService.MapearParaUpn(email));

    [Theory]
    [InlineData("x@labware.com")]
    [InlineData("x@iblsoft.com")]
    [InlineData("x@gestao.gov.br")]
    [InlineData("x@gmail.com")]
    [InlineData("sem-arroba")]
    [InlineData("@agro.gov.br")]
    [InlineData("")]
    [InlineData(null)]
    public void MapearParaUpn_ExternosEInvalidos_Null(string? email) =>
        Assert.Null(EntraGroupService.MapearParaUpn(email));

    [Fact]
    public async Task Desabilitado_NaoChamaOGraph()
    {
        var (service, handler, _) = Novo(_ => throw new InvalidOperationException("não deveria chamar"), enabled: false);

        Assert.Equal(EntraGroupStatus.Ignorado, (await service.AdicionarAsync("a@agro.gov.br", "teste")).Status);
        Assert.Equal(EntraGroupStatus.Ignorado, (await service.RemoverAsync("a@agro.gov.br", "teste")).Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Externo_Ignorado_SemChamarOGraph()
    {
        var (service, handler, _) = Novo(_ => throw new InvalidOperationException("não deveria chamar"));

        var r = await service.AdicionarAsync("x@labware.com", "teste");

        Assert.Equal(EntraGroupStatus.Ignorado, r.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Adicionar_JaMembro_400AlreadyExist_ContaComoSucesso()
    {
        var (service, handler, _) = Novo(req => req.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, """{"id":"u1","userPrincipalName":"a@agricultura.gov.br"}""")
            : Json(HttpStatusCode.BadRequest, """{"error":{"message":"One or more added object references already exist for the following modified properties: 'members'."}}"""));

        var r = await service.AdicionarAsync("a@agro.gov.br", "teste");

        Assert.Equal(EntraGroupStatus.Ok, r.Status);
        Assert.Equal("a@agricultura.gov.br", r.Upn);
        Assert.Equal((HttpMethod.Get, "https://graph.microsoft.com/v1.0/users/a@agricultura.gov.br?$select=id,userPrincipalName"), handler.Requests[0]);
        Assert.Equal((HttpMethod.Post, $"https://graph.microsoft.com/v1.0/groups/{GroupId}/members/$ref"), handler.Requests[1]);
    }

    [Fact]
    public async Task Adicionar_Outro400_Falha()
    {
        var (service, _, _) = Novo(req => req.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, """{"id":"u1"}""")
            : Json(HttpStatusCode.BadRequest, """{"error":{"message":"Invalid request"}}"""));

        var r = await service.AdicionarAsync("a@agro.gov.br", "teste");

        Assert.True(r.Falhou);
        Assert.Contains("Invalid request", r.Error);
    }

    [Fact]
    public async Task Adicionar_UsuarioInexistenteNoEntra_Falha()
    {
        var (service, handler, _) = Novo(_ => Json(HttpStatusCode.NotFound, "{}"));

        var r = await service.AdicionarAsync("a@agro.gov.br", "teste");

        Assert.True(r.Falhou);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Remover_NaoMembro_404_ContaComoSucesso()
    {
        var (service, handler, _) = Novo(req => req.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, """{"id":"u1"}""")
            : Json(HttpStatusCode.NotFound, "{}"));

        var r = await service.RemoverAsync("a@mpa.gov.br", "teste");

        Assert.Equal(EntraGroupStatus.Ok, r.Status);
        Assert.Equal((HttpMethod.Delete, $"https://graph.microsoft.com/v1.0/groups/{GroupId}/members/u1/$ref"), handler.Requests[1]);
    }

    [Fact]
    public async Task Status429_RespeitaRetryAfter_ETentaDeNovo()
    {
        var chamadas = 0;
        var (service, handler, esperas) = Novo(_ =>
        {
            if (chamadas++ == 0)
            {
                var r = Json(HttpStatusCode.TooManyRequests, "{}");
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
                return r;
            }
            return Json(HttpStatusCode.OK, """{"id":"u1"}""");
        });

        Assert.Equal("u1", await service.ObterUserIdAsync("a@agricultura.gov.br"));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(7)], esperas);
    }

    [Fact]
    public async Task Status429_Persistente_DesisteDepoisDoLimite()
    {
        var (service, handler, esperas) = Novo(_ => Json(HttpStatusCode.TooManyRequests, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(() => service.ObterUserIdAsync("a@agricultura.gov.br"));
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal(3, esperas.Count);
    }

    [Fact]
    public async Task ListarMembros_SeguePaginacao_EIgnoraNaoUsuarios()
    {
        const string pagina2 = "https://graph.microsoft.com/v1.0/groups/grp-1/members?$skiptoken=abc";

        var (service, handler, _) = Novo(req => req.RequestUri!.AbsoluteUri.Contains("skiptoken")
            ? Json(HttpStatusCode.OK, """{"value":[{"@odata.type":"#microsoft.graph.user","id":"u3","userPrincipalName":"c@mpa.gov.br"}]}""")
            : Json(HttpStatusCode.OK, $$"""
                {"value":[
                  {"@odata.type":"#microsoft.graph.user","id":"u1","userPrincipalName":"a@agricultura.gov.br"},
                  {"@odata.type":"#microsoft.graph.group","id":"g9"},
                  {"@odata.type":"#microsoft.graph.user","id":"u2","userPrincipalName":"b@agricultura.gov.br"}
                ],"@odata.nextLink":"{{pagina2}}"}
                """));

        var membros = await service.ListarMembrosAsync();

        Assert.Equal(["u1", "u2", "u3"], membros.Select(m => m.Id));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("$top=999", handler.Requests[0].Url);
    }
}
