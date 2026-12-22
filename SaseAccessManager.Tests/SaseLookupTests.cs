using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SaseAccessManager.Auth;
using SaseAccessManager.Helper;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class SaseLookupTests
{
    private sealed class StubHandler(HttpStatusCode status, string corpo) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(corpo, Encoding.UTF8, "application/json")
            });
    }

    private sealed class FakeAuth : ISaseAuthProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken ct = default) => Task.FromResult("t");
        public Task InvalidateAsync() => Task.CompletedTask;
    }

    private static HttpSaseClient Cliente(HttpStatusCode status, string corpo) =>
        new(new HttpClient(new StubHandler(status, corpo)) { BaseAddress = new Uri("https://sase.test/") },
            new FakeAuth(), NullLogger<HttpSaseClient>.Instance);

    private const string Email = "fulano@agro.gov.br";

    private static string Usuario(string id, string email, bool terminated) =>
        $$"""{"id":"{{id}}","email":"{{email}}","firstName":"F","lastName":"L","terminated":{{(terminated ? "true" : "false")}}}""";

    [Fact]
    public async Task Lookup_conta_encerrada_retorna_Terminated()
    {
        var c = Cliente(HttpStatusCode.OK, $$"""{"data":[{{Usuario("u1", Email, true)}}]}""");

        var r = await c.LookupUserByEmailAsync(Email);

        Assert.Equal(SaseLookupStatus.Terminated, r.Status);
        Assert.Equal("u1", r.User!.Id);
    }

    [Fact]
    public async Task Lookup_conta_ativa_tem_prioridade_sobre_encerrada()
    {
        var c = Cliente(HttpStatusCode.OK,
            $$"""{"data":[{{Usuario("velho", Email, true)}},{{Usuario("novo", Email.ToUpperInvariant(), false)}}]}""");

        var r = await c.LookupUserByEmailAsync(Email);

        Assert.Equal(SaseLookupStatus.Active, r.Status);
        Assert.Equal("novo", r.User!.Id);
    }

    [Fact]
    public async Task Lookup_ignora_email_parecido()
    {
        var c = Cliente(HttpStatusCode.OK, $$"""{"data":[{{Usuario("x", "outro." + Email, false)}}]}""");

        var r = await c.LookupUserByEmailAsync(Email);

        Assert.Equal(SaseLookupStatus.NotFound, r.Status);
        Assert.Null(r.User);
    }

    [Fact]
    public async Task Lookup_erro_http_retorna_Failed_com_status()
    {
        var c = Cliente(HttpStatusCode.InternalServerError, "boom");

        var r = await c.LookupUserByEmailAsync(Email);

        Assert.Equal(SaseLookupStatus.Failed, r.Status);
        Assert.Contains("500", r.Error);
    }

    // Busca com q={"email":...} devolve porEmail; listagem geral (sem q) devolve porLista.
    // A API não filtra por username, então o SAM precisa varrer a lista.
    private sealed class BuscaOuListaHandler(string porEmail, string porLista) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.Query;
            var corpo = url.Contains("q=") ? porEmail : porLista;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(corpo, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task Lookup_acha_conta_encerrada_pelo_username_quando_email_e_outro()
    {
        // Caso real: conta encerrada com email @onmicrosoft.com e username igual ao e-mail que se tenta criar.
        var registro = $$"""{"data":[{"id":"t1","email":"fulano@tenant.onmicrosoft.com","username":"{{Email}}","firstName":"","lastName":"","terminated":true}]}""";
        var c = new HttpSaseClient(
            new HttpClient(new BuscaOuListaHandler("""{"data":[]}""", registro)) { BaseAddress = new Uri("https://sase.test/") },
            new FakeAuth(), NullLogger<HttpSaseClient>.Instance);

        var r = await c.LookupUserByEmailAsync(Email);

        Assert.Equal(SaseLookupStatus.Terminated, r.Status);
        Assert.Equal("t1", r.User!.Id);
    }

    [Fact]
    public async Task GetUserByEmail_continua_ignorando_conta_encerrada()
    {
        var c = Cliente(HttpStatusCode.OK, $$"""{"data":[{{Usuario("u1", Email, true)}}]}""");

        Assert.Null(await c.GetUserByEmailAsync(Email));
    }

    [Fact]
    public void Mensagem_conta_encerrada_com_mesmo_email_sugere_tentar_de_novo()
    {
        // O SASE reaproveita conta encerrada com o mesmo e-mail, então ela não explica o 409 sozinha.
        var conta = new SaseAccessManager.DTOs.SaseUserDto { Id = "u1", Email = Email, Username = Email, Terminated = true };

        var msg = SaseConflito.Mensagem(new SaseUserLookup(SaseLookupStatus.Terminated, conta, null), Email);

        Assert.Contains(Email, msg);
        Assert.Contains("encerrada", msg);
        Assert.Contains("Tente novamente", msg);
        Assert.DoesNotContain("não foi possível localizá-lo", msg);
    }

    [Fact]
    public void Mensagem_conta_encerrada_pelo_username_explica_o_bloqueio()
    {
        var conta = new SaseAccessManager.DTOs.SaseUserDto { Id = "t1", Email = "fulano@tenant.onmicrosoft.com", Username = Email, Terminated = true };

        var msg = SaseConflito.Mensagem(new SaseUserLookup(SaseLookupStatus.Terminated, conta, null), Email);

        Assert.Contains("fulano@tenant.onmicrosoft.com", msg);
        Assert.Contains("login", msg);
        Assert.DoesNotContain("suporte", msg);
        Assert.DoesNotContain("Tente novamente", msg);
    }

    [Fact]
    public void Mensagem_falha_na_consulta_mostra_o_erro()
    {
        var msg = SaseConflito.Mensagem(new SaseUserLookup(SaseLookupStatus.Failed, null, "HTTP 500"), Email);

        Assert.Contains("HTTP 500", msg);
    }

    [Fact]
    public void Mensagem_nao_encontrado_orienta_verificar_portal()
    {
        var msg = SaseConflito.Mensagem(new SaseUserLookup(SaseLookupStatus.NotFound, null, null), Email);

        Assert.Contains("portal do SASE", msg);
    }
}
