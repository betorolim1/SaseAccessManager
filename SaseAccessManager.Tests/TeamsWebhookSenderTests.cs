using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SaseAccessManager.Monitoring;
using SaseAccessManager.Options;

namespace SaseAccessManager.Tests;

public class TeamsWebhookSenderTests
{
    private sealed class SeqHandler(params HttpStatusCode[] respostas) : HttpMessageHandler
    {
        public int Chamadas { get; private set; }
        public string? UltimoCorpo { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            UltimoCorpo = await request.Content!.ReadAsStringAsync(ct);
            var status = respostas[Math.Min(Chamadas, respostas.Length - 1)];
            Chamadas++;
            return new HttpResponseMessage(status) { Content = new StringContent("detalhe") };
        }
    }

    private sealed class Monitor(MonitoramentoOptions value) : IOptionsMonitor<MonitoramentoOptions>
    {
        public MonitoramentoOptions CurrentValue => value;
        public MonitoramentoOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<MonitoramentoOptions, string?> listener) => null;
    }

    private static (TeamsWebhookSender Sender, List<TimeSpan> Esperas) Novo(SeqHandler handler, string url = "https://example.test/hook")
    {
        var esperas = new List<TimeSpan>();
        var sender = new TeamsWebhookSender(new HttpClient(handler),
            new Monitor(new MonitoramentoOptions { WebhookUrl = url }), NullLogger<TeamsWebhookSender>.Instance)
        {
            Delay = (t, _) => { esperas.Add(t); return Task.CompletedTask; }
        };
        return (sender, esperas);
    }

    [Fact]
    public async Task Sucesso202_UmaChamada_True()
    {
        var handler = new SeqHandler(HttpStatusCode.Accepted);
        var (sender, esperas) = Novo(handler);

        Assert.True(await sender.EnviarAsync("{\"a\":1}", CancellationToken.None));
        Assert.Equal(1, handler.Chamadas);
        Assert.Equal("{\"a\":1}", handler.UltimoCorpo);
        Assert.Empty(esperas);
    }

    [Fact]
    public async Task Falha500_TentaTresVezes_False()
    {
        var handler = new SeqHandler(HttpStatusCode.InternalServerError);
        var (sender, esperas) = Novo(handler);

        Assert.False(await sender.EnviarAsync("{}", CancellationToken.None));
        Assert.Equal(3, handler.Chamadas);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], esperas);
    }

    [Fact]
    public async Task Falha_DepoisSucesso_True()
    {
        var handler = new SeqHandler(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        var (sender, _) = Novo(handler);

        Assert.True(await sender.EnviarAsync("{}", CancellationToken.None));
        Assert.Equal(2, handler.Chamadas);
    }

    [Theory]
    [InlineData("ENV")]
    [InlineData("")]
    public async Task UrlNaoConfigurada_NenhumaChamada_False(string url)
    {
        var handler = new SeqHandler(HttpStatusCode.OK);
        var (sender, _) = Novo(handler, url);

        Assert.False(await sender.EnviarAsync("{}", CancellationToken.None));
        Assert.Equal(0, handler.Chamadas);
    }

    [Fact]
    public void DescreverErro_ComExcecaoInterna_MostraAsDuas()
    {
        var ex = new HttpRequestException("The SSL connection could not be established, see inner exception.",
            new IOException("Unable to read data from the transport connection.",
                new System.Net.Sockets.SocketException(104, "Connection reset by peer")));

        Assert.Equal("The SSL connection could not be established, see inner exception. → Connection reset by peer",
            TeamsWebhookSender.DescreverErro(ex));
    }

    [Fact]
    public void DescreverErro_SemExcecaoInterna_SoAMensagem()
    {
        Assert.Equal("Timeout", TeamsWebhookSender.DescreverErro(new TaskCanceledException("Timeout")));
    }
}
