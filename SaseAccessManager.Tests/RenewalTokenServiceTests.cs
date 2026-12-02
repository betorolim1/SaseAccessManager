using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SaseAccessManager.Notifications;

namespace SaseAccessManager.Tests;

public class RenewalTokenServiceTests
{
    public static readonly string TestKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    public static RenewalTokenService NewService(string? key = null, string urlBase = "https://sam.teste/") =>
        new(Microsoft.Extensions.Options.Options.Create(new NotificacaoOptions { ChaveAssinatura = key ?? TestKey, UrlBase = urlBase }));

    [Fact]
    public void Create_TryRead_RoundTrip()
    {
        var svc = NewService();
        var id = Guid.NewGuid();

        Assert.True(svc.TryRead(svc.Create(id), out var read));
        Assert.Equal(id, read);
    }

    [Fact]
    public void TryRead_AssinaturaAlterada_False()
    {
        var svc = NewService();
        var token = svc.Create(Guid.NewGuid());
        var last = token[^1] == 'A' ? 'B' : 'A';

        Assert.False(svc.TryRead(token[..^1] + last, out _));
    }

    [Fact]
    public void TryRead_IdTrocadoComAssinaturaDeOutro_False()
    {
        var svc = NewService();
        var a = svc.Create(Guid.NewGuid()).Split('.');
        var b = svc.Create(Guid.NewGuid()).Split('.');

        Assert.False(svc.TryRead($"{a[0]}.{b[1]}", out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a.b.c")]
    [InlineData("!!!.???")]
    public void TryRead_Lixo_False(string? token) =>
        Assert.False(NewService().TryRead(token, out _));

    [Fact]
    public void TryRead_ChaveDiferente_False()
    {
        var other = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var token = NewService().Create(Guid.NewGuid());

        Assert.False(NewService(other).TryRead(token, out _));
    }

    [Fact]
    public void Create_ChaveMenorQue32Bytes_Lanca() =>
        Assert.Throws<InvalidOperationException>(() =>
            NewService(Convert.ToBase64String(new byte[16])).Create(Guid.NewGuid()));

    [Fact]
    public void Token_SoTemCaracteresUrlSafe() =>
        Assert.Matches(new Regex("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$"), NewService().Create(Guid.NewGuid()));

    [Fact]
    public void BuildUrl_UsaUrlBaseSemBarraDupla()
    {
        var svc = NewService(urlBase: "https://sam.teste/");
        var id = Guid.NewGuid();

        Assert.Equal($"https://sam.teste/Renovacao/{svc.Create(id)}", svc.BuildUrl(id));
    }
}
