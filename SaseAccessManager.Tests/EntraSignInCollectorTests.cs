using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SaseAccessManager.Models;
using SaseAccessManager.Options;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class EntraSignInCollectorTests
{
    private const string AppId = "f9ad4fab-8957-479e-8a2a-682e5b445821";

    private sealed class RouteHandler(Func<HttpRequestMessage, int, HttpResponseMessage> route) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri));
            return Task.FromResult(route(request, Urls.Count));
        }
    }

    private sealed class StubToken : IEntraGroupTokenProvider
    {
        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("tok");
    }

    private sealed class Monitor(UltimoUsoOptions value) : IOptionsMonitor<UltimoUsoOptions>
    {
        public UltimoUsoOptions CurrentValue => value;
        public UltimoUsoOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<UltimoUsoOptions, string?> listener) => null;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private static HttpResponseMessage Vazio() => Json(HttpStatusCode.OK, """{"value":[]}""");

    private static (EntraSignInCollector Collector, RouteHandler Handler, List<TimeSpan> Esperas) Novo(
        Func<HttpRequestMessage, int, HttpResponseMessage> route, bool habilitado = true, string appId = AppId)
    {
        var handler = new RouteHandler(route);
        var esperas = new List<TimeSpan>();
        var collector = new EntraSignInCollector(
            new HttpClient(handler), new StubToken(),
            new Monitor(new UltimoUsoOptions { Habilitado = habilitado, SaseAppId = appId }),
            NullLogger<EntraSignInCollector>.Instance)
        {
            Delay = (t, _) => { esperas.Add(t); return Task.CompletedTask; }
        };
        return (collector, handler, esperas);
    }

    private static readonly DateTime Desde = new(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Ler_MontaUrlEFiltro()
    {
        var (collector, handler, _) = Novo((_, _) => Vazio());

        var r = await collector.LerAsync(Desde, CancellationToken.None);

        Assert.NotNull(r);
        var url = Assert.Single(handler.Urls);
        Assert.StartsWith("https://graph.microsoft.com/beta/auditLogs/signIns?", url);
        Assert.Contains($"appId eq '{AppId}'", url);
        Assert.Contains("status/errorCode eq 0", url);
        Assert.Contains("createdDateTime ge 2026-11-16T00:00:00Z", url);
        Assert.Contains("signInEventTypes/any(t: t eq 'interactiveUser' or t eq 'nonInteractiveUser')", url);
    }

    [Fact]
    public async Task Ler_SeguePaginacaoEAgrupaPorUpn()
    {
        const string next = "https://graph.microsoft.com/beta/auditLogs/signIns?$skiptoken=abc";
        var (collector, handler, _) = Novo((_, n) => n == 1
            ? Json(HttpStatusCode.OK, $$"""{"value":[{"userPrincipalName":"A@agricultura.gov.br","createdDateTime":"2026-12-10T10:00:00Z"}],"@odata.nextLink":"{{next}}"}""")
            : Json(HttpStatusCode.OK, """{"value":[{"userPrincipalName":"a@agricultura.gov.br","createdDateTime":"2026-12-12T10:00:00Z"},{"userPrincipalName":"b@mpa.gov.br","createdDateTime":"2026-12-11T10:00:00Z"}]}"""));

        var r = (await collector.LerAsync(Desde, CancellationToken.None))!;

        Assert.Equal(2, handler.Urls.Count);
        Assert.Equal(Uri.UnescapeDataString(next), handler.Urls[1]);
        Assert.Equal(2, r.Count);
        Assert.Equal(new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc), r["a@agricultura.gov.br"]);
        Assert.Equal(DateTimeKind.Utc, r["a@agricultura.gov.br"].Kind);
        Assert.Equal(new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc), r["b@mpa.gov.br"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Ler_SemPermissao_RetornaNullSemExcecao(HttpStatusCode status)
    {
        var (collector, _, _) = Novo((_, _) => Json(status, """{"error":{"code":"Authorization_RequestDenied"}}"""));

        Assert.Null(await collector.LerAsync(Desde, CancellationToken.None));
    }

    [Theory]
    [InlineData(false, AppId)]
    [InlineData(true, "")]
    public async Task Ler_DesabilitadoOuSemApp_NenhumaChamada(bool habilitado, string appId)
    {
        var (collector, handler, _) = Novo((_, _) => Vazio(), habilitado, appId);

        Assert.Null(await collector.LerAsync(Desde, CancellationToken.None));
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task Ler_429_RespeitaRetryAfter()
    {
        var (collector, handler, esperas) = Novo((_, n) =>
        {
            if (n > 1) return Vazio();
            var r = Json(HttpStatusCode.TooManyRequests, "{}");
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
            return r;
        });

        Assert.NotNull(await collector.LerAsync(Desde, CancellationToken.None));
        Assert.Equal(2, handler.Urls.Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], esperas);
    }

    [Fact]
    public async Task Ler_Erro500_LancaHttpRequestException()
    {
        var (collector, _, _) = Novo((_, _) => Json(HttpStatusCode.InternalServerError, "falhou"));

        await Assert.ThrowsAsync<HttpRequestException>(() => collector.LerAsync(Desde, CancellationToken.None));
    }

    [Fact]
    public void CalcularDesde()
    {
        var agora = new DateTime(2026, 12, 16, 3, 0, 0, DateTimeKind.Utc);

        Assert.Equal(new DateTime(2026, 11, 16, 3, 0, 0, DateTimeKind.Utc), EntraSignInCollector.CalcularDesde(null, agora));
        Assert.Equal(new DateTime(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc),
            EntraSignInCollector.CalcularDesde(new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc), agora));
        Assert.Equal(new DateTime(2026, 11, 16, 3, 0, 0, DateTimeKind.Utc),
            EntraSignInCollector.CalcularDesde(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), agora));
    }

    private static TemporarySaseUser Local(string email, DateTime? entra = null, UserStatus status = UserStatus.Active) => new()
    {
        ID_USUARIO_SASE = Guid.NewGuid(),
        DS_EMAIL = email,
        NM_USUARIO = "A",
        ST_USUARIO = status,
        DH_ULTIMO_LOGIN_ENTRA = entra
    };

    [Fact]
    public void Cruzar_MapeiaDominioDoSam()
    {
        var d = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var interno = Local("Fulano@agro.gov.br");
        var externo = Local("x@empresa.com.br");
        var porUpn = new Dictionary<string, DateTime>
        {
            ["fulano@agricultura.gov.br"] = d,
            ["x@empresa.com.br"] = d
        };

        var r = EntraSignInCollector.Cruzar([interno, externo], porUpn);

        Assert.Equal([(interno.ID_USUARIO_SASE, d)], r);
    }

    [Fact]
    public void Cruzar_SoMaisRecenteEIgnoraRemovido()
    {
        var d10 = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        var d12 = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var jaTemMaisNovo = Local("a@agro.gov.br", entra: d12);
        var removido = Local("b@agro.gov.br", status: UserStatus.Removed);
        var atualiza = Local("c@agro.gov.br", entra: d10);
        var porUpn = new Dictionary<string, DateTime>
        {
            ["a@agricultura.gov.br"] = d10,
            ["b@agricultura.gov.br"] = d12,
            ["c@agricultura.gov.br"] = d12
        };

        var r = EntraSignInCollector.Cruzar([jaTemMaisNovo, removido, atualiza], porUpn);

        Assert.Equal([(atualiza.ID_USUARIO_SASE, d12)], r);
    }
}
