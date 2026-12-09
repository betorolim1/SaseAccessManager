using System.Net;
using System.Text.Json;
using SaseAccessManager.Notifications;
using SaseAccessManager.Notifications.Email;

namespace SaseAccessManager.Tests;

public class GraphEmailSenderTests
{
    private sealed class StubHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"x\"}") };
        }
    }

    private sealed class StubToken : IGraphTokenProvider
    {
        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("tok123");
    }

    private static GraphEmailSender NewSender(StubHandler handler, string remetente = "sam@x.gov.br") =>
        new(new HttpClient(handler), new StubToken(),
            Microsoft.Extensions.Options.Options.Create(new NotificacaoOptions { Remetente = remetente }));

    private static readonly EmailMessage Msg = new(["a@x.gov.br", "b@x.gov.br"], "Assunto", "<p>oi</p>");

    [Fact]
    public async Task Envia_SendMail_DoRemetente_ComBearerEHtml()
    {
        var handler = new StubHandler(HttpStatusCode.Accepted);

        await NewSender(handler).SendAsync(Msg, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://graph.microsoft.com/v1.0/users/sam%40x.gov.br/sendMail", handler.Request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer", handler.Request.Headers.Authorization!.Scheme);
        Assert.Equal("tok123", handler.Request.Headers.Authorization.Parameter);

        using var json = JsonDocument.Parse(handler.Body!);
        var message = json.RootElement.GetProperty("message");
        Assert.Equal("Assunto", message.GetProperty("subject").GetString());
        Assert.Equal("HTML", message.GetProperty("body").GetProperty("contentType").GetString());
        Assert.Equal("<p>oi</p>", message.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal(["a@x.gov.br", "b@x.gov.br"],
            message.GetProperty("toRecipients").EnumerateArray()
                .Select(r => r.GetProperty("emailAddress").GetProperty("address").GetString()));
        Assert.False(json.RootElement.GetProperty("saveToSentItems").GetBoolean());
    }

    [Fact]
    public async Task StatusDiferenteDe202_Lanca()
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            NewSender(new StubHandler(HttpStatusCode.Forbidden)).SendAsync(Msg, CancellationToken.None));
        Assert.Contains("403", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ENV")]
    public async Task SemRemetente_Lanca(string remetente)
    {
        var handler = new StubHandler(HttpStatusCode.Accepted);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NewSender(handler, remetente).SendAsync(Msg, CancellationToken.None));
        Assert.Null(handler.Request);
    }
}
