using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SaseAccessManager.Models;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests;

public class AuditorTests
{
    private sealed class FakeStore : IAuditoriaStore
    {
        public Auditoria? Gravada { get; private set; }
        public Exception? Erro { get; set; }

        public Task GravarAsync(Auditoria registro, CancellationToken ct)
        {
            if (Erro != null) throw Erro;
            Gravada = registro;
            return Task.CompletedTask;
        }

        public Task<AuditoriaPagina> ListarAsync(AuditoriaFiltro filtro, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Auditoria>> HistoricoAsync(string email, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ListaLogger : ILogger<Auditor>
    {
        public List<(LogLevel Nivel, string Texto)> Linhas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel l, EventId id, TState s, Exception? ex, Func<TState, Exception?, string> f) => Linhas.Add((l, f(s, ex)));
    }

    private readonly FakeStore _store = new();
    private readonly ListaLogger _log = new();

    private static readonly AuditoriaEvento Evento =
        new(AuditoriaAcao.Remocao, "a@x.gov.br", Guid.NewGuid(), true, "Motivo: teste", AuditoriaOrigem.Expiracao);

    private static HttpContext Requisicao(string caminho = "/Users", params Claim[] claims)
    {
        var ctx = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, claims.Length > 0 ? "teste" : null)) };
        ctx.Request.Path = caminho;
        return ctx;
    }

    private static readonly Claim[] Joao = [new("name", "João Souza"), new("preferred_username", "joao@agro.gov.br")];

    private async Task<Auditoria> Registrar(AuditoriaEvento e, HttpContext? ctx)
    {
        await new Auditor(_store, new HttpContextAccessor { HttpContext = ctx }, _log).RegistrarAsync(e);
        return _store.Gravada!;
    }

    [Fact]
    public async Task PessoaLogada_UsaNomeEEmailDoLogin()
    {
        var a = await Registrar(Evento, Requisicao(claims: Joao));

        Assert.Equal(("João Souza", "joao@agro.gov.br", "Tela"), (a.NM_AUTOR, a.DS_EMAIL_AUTOR, a.TP_ORIGEM));
        Assert.Equal(("Remocao", true, "Motivo: teste", Evento.UsuarioId), (a.TP_ACAO, a.ST_SUCESSO, a.DS_DETALHE, a.ID_USUARIO_SASE));
        Assert.Equal(DateTimeKind.Utc, a.DH_OPERACAO.Kind);
    }

    [Fact]
    public async Task RotaApi_TemOrigemApi() =>
        Assert.Equal("Api", (await Registrar(Evento, Requisicao("/api/users", Joao))).TP_ORIGEM);

    [Fact]
    public async Task SemRequisicao_AutorSistema()
    {
        var a = await Registrar(Evento, null);
        Assert.Equal(("Sistema", null, "Expiracao"), (a.NM_AUTOR, a.DS_EMAIL_AUTOR, a.TP_ORIGEM));
    }

    [Fact]
    public async Task AutorInformado_TemPrioridade()
    {
        var chefia = new AuditoriaAutor("chefe@x.gov.br", "chefe@x.gov.br", AuditoriaOrigem.Chefia);
        var a = await Registrar(Evento with { Autor = chefia }, Requisicao("/Renovacao", Joao));
        Assert.Equal(("chefe@x.gov.br", "Chefia"), (a.NM_AUTOR, a.TP_ORIGEM));
    }

    [Fact]
    public async Task SemLogin_UsuarioDesconhecido() =>
        Assert.Equal("usuário desconhecido", (await Registrar(Evento, Requisicao())).NM_AUTOR);

    [Fact]
    public async Task NormalizaEmailDoUsuario() =>
        Assert.Equal("maria@x.gov.br", (await Registrar(Evento with { EmailUsuario = " Maria@X.gov.br " }, null)).DS_EMAIL_USUARIO);

    [Fact]
    public async Task FalhaAoGravar_NaoLanca_ELogaAOperacao()
    {
        _store.Erro = new InvalidOperationException("tabela não existe");

        await Registrar(Evento, Requisicao(claims: Joao));

        var (nivel, texto) = Assert.Single(_log.Linhas);
        Assert.Equal(LogLevel.Error, nivel);
        Assert.Contains("Remocao", texto);
        Assert.Contains("a@x.gov.br", texto);
        Assert.Contains("João Souza", texto);
    }

    [Fact]
    public void Rotulo_FalhaDeCriacao()
    {
        Assert.Equal("Criação recusada", AuditoriaAcao.Rotulo(AuditoriaAcao.Criacao, false));
        Assert.Equal("Criação", AuditoriaAcao.Rotulo(AuditoriaAcao.Criacao, true));
    }
}
