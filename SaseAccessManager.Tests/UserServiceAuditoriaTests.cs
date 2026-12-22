using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SaseAccessManager.Cache;
using SaseAccessManager.Data;
using SaseAccessManager.DTOs;
using SaseAccessManager.Models;
using SaseAccessManager.Services;
using SaseAccessManager.Tests.Fakes;

namespace SaseAccessManager.Tests;

public class UserServiceAuditoriaTests
{
    private sealed class FakeGroupCache : ISaseGroupCache
    {
        public bool Erro { get; set; }
        public bool Trava { get; set; }
        public Task<IReadOnlyList<SaseGroupDto>> GetAsync() => Trava
            ? new TaskCompletionSource<IReadOnlyList<SaseGroupDto>>().Task
            : Erro
            ? throw new HttpRequestException("fora do ar")
            : Task.FromResult<IReadOnlyList<SaseGroupDto>>([new() { Id = "g1", Name = "Financeiro" }, new() { Id = "g2", Name = "TI" }]);
    }

    private sealed class BancoQueFalha : SaveChangesInterceptor
    {
        public bool Falhar { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            Falhar ? throw new InvalidOperationException("banco fora") : new(result);
    }

    private const string Email = "maria@empresa.com.br";
    private const string Chefia = "chefe@x.gov.br";

    private readonly BancoQueFalha _banco = new();
    private readonly AppDbContext _db;
    private readonly HttpContextAccessor _http = new();
    private readonly FakeSaseClient _sase = new();
    private readonly FakeEntraGroupService _entra = new();
    private readonly FakeGroupCache _grupos = new();
    private readonly FakeAuditor _auditor = new();

    public UserServiceAuditoriaTests() => _db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(_banco).Options);

    private UserService Service() => new(new PostgresUserStore(_db), _sase, _entra, _http,
        _auditor, _grupos, NullLogger<UserService>.Instance);

    private AuditoriaEvento Unico => Assert.Single(_auditor.Eventos);

    private async Task<TemporarySaseUser> Cadastrado(UserStatus status = UserStatus.Active)
    {
        var u = new TemporarySaseUser
        {
            ID_USUARIO_SASE = Guid.NewGuid(), DS_EMAIL = Email, NM_USUARIO = "Maria", ST_USUARIO = status,
            DH_CRIACAO = DateTime.UtcNow, DH_EXPIRACAO = DateTime.UtcNow.AddDays(30), ID_USUARIO_PERIMETER = "sase-1",
            DS_GRUPO_ACESSO = ["g1"], DS_EMAIL_CHEFIA_1 = Chefia
        };
        _db.S_USUARIO_SASE.Add(u);
        await _db.SaveChangesAsync();
        return u;
    }

    private Task<Results.OperationResult<TemporarySaseUser>> Criar(string? chefia = Chefia) =>
        Service().Create(Email, "Maria", "Silva", 30, ["g1"], "CH1", chefia);

    [Fact]
    public async Task Create_Sucesso_RegistraCriacao()
    {
        var r = await Criar();

        Assert.True(r.Success);
        Assert.Equal((AuditoriaAcao.Criacao, Email, true, AuditoriaOrigem.Expiracao), (Unico.Acao, Unico.EmailUsuario, Unico.Sucesso, Unico.OrigemAutomatica));
        Assert.Equal(r.Data!.ID_USUARIO_SASE, Unico.UsuarioId);
        Assert.Contains("Grupos: Financeiro; Chamado: CH1; Chefia: chefe@x.gov.br", Unico.Detalhe);
    }

    [Fact]
    public async Task Create_Conflito_RegistraFalhaComMesmaMensagem()
    {
        _sase.AoCriar = _ => (false, true, null, null);

        var r = await Criar();

        Assert.False(r.Success);
        Assert.False(Unico.Sucesso);
        Assert.Equal(r.Error, Unico.Detalhe);
    }

    [Fact]
    public async Task JaExisteAtivoNoSase_IndividualNaoRegistra_LoteRegistraRecusa()
    {
        _sase.AoCriar = _ => (false, true, null, null);
        _sase.Lookup = new(SaseLookupStatus.Active, new SaseUserDto { Id = "s", Email = Email }, null);

        Assert.True((await Criar()).UserAlreadyExistsInSase);
        Assert.Empty(_auditor.Eventos);

        var lote = await Service().CreateBatch([(Email, "Maria", "Silva")], 30, ["g1"], null, Chefia);
        Assert.False(Unico.Sucesso);
        Assert.Equal(lote.Results[0].Error, Unico.Detalhe);
    }

    [Fact]
    public async Task Create_ErroDeFormulario_NaoRegistra()
    {
        Assert.False((await Criar(chefia: "invalida")).Success);
        Assert.Empty(_auditor.Eventos);
    }

    [Fact]
    public async Task Create_ExcecaoNoSase_RegistraFalhaEPropaga()
    {
        _sase.AoCriar = _ => throw new InvalidOperationException("quebrou");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Criar());

        Assert.False(Unico.Sucesso);
        Assert.Contains("quebrou", Unico.Detalhe);
    }

    [Fact]
    public async Task Create_GruposForaDoAr_UsaIds()
    {
        _grupos.Erro = true;
        Assert.True((await Criar()).Success);
        Assert.Contains("Grupos: g1", Unico.Detalhe);
    }

    [Fact]
    public async Task Import_Registra_SucessoEFalhaDoEntra()
    {
        _entra.AoAdicionar = new(EntraGroupStatus.Erro, Error: "HTTP 403");
        await Service().ImportExistingUser(Email, "Maria", null, 30, [], "s", ["g2"], null, Chefia);
        Assert.False(Unico.Sucesso);
        Assert.Contains("HTTP 403", Unico.Detalhe);

        _auditor.Eventos.Clear();
        _entra.AoAdicionar = new(EntraGroupStatus.Ok);
        await Service().ImportExistingUser(Email, "Maria", null, 30, [], "s", ["g2"], null, Chefia);
        Assert.Equal((AuditoriaAcao.Importacao, true), (Unico.Acao, Unico.Sucesso));
        Assert.Contains("Grupos: TI", Unico.Detalhe);
    }

    [Fact]
    public async Task Reactivate_RegistraReativacao()
    {
        var u = await Cadastrado(UserStatus.Removed);
        Assert.True((await Service().Reactivate(u.ID_USUARIO_SASE, 90)).Success);
        Assert.Equal((AuditoriaAcao.Reativacao, true, u.ID_USUARIO_SASE), (Unico.Acao, Unico.Sucesso, Unico.UsuarioId!.Value));
    }

    [Fact]
    public async Task Remove_RegistraMotivoEObservacao_EJaRemovidoNaoRegistra()
    {
        var u = await Cadastrado();
        await Service().Remove(u.ID_USUARIO_SASE, "Removido na tela", "e-mail errado");
        await Service().Remove(u.ID_USUARIO_SASE);

        Assert.Equal((AuditoriaAcao.Remocao, true), (Unico.Acao, Unico.Sucesso));
        Assert.Equal("Removido na tela; Observação: e-mail errado", Unico.Detalhe);
    }

    [Fact]
    public async Task Remove_FalhaNoSase_RegistraErro()
    {
        var u = await Cadastrado();
        _sase.AoRemover = _ => (false, "HTTP 500");
        await Service().Remove(u.ID_USUARIO_SASE, observacao: "obs");
        Assert.False(Unico.Sucesso);
        Assert.Equal("Erro: HTTP 500; Observação: obs", Unico.Detalhe);
    }

    [Fact]
    public async Task Remove_FalhaNoGrupoDoEntra_FicaNoDetalhe()
    {
        var u = await Cadastrado();
        _entra.AoRemover = new(EntraGroupStatus.Erro, Error: "HTTP 403");
        await Service().Remove(u.ID_USUARIO_SASE);
        Assert.True(Unico.Sucesso);
        Assert.Equal("Não saiu do grupo Allow Sase VPN do Entra: HTTP 403", Unico.Detalhe);
    }

    [Fact]
    public async Task UpdateGroups_RegistraNomes_ESemMudancaNaoRegistra()
    {
        await Cadastrado();
        await Service().UpdateGroups(Email, ["g1"]);
        Assert.Empty(_auditor.Eventos);

        await Service().UpdateGroups(Email, ["g2"]);
        Assert.Equal((AuditoriaAcao.Grupos, true, "Incluídos: TI; Retirados: Financeiro"), (Unico.Acao, Unico.Sucesso, Unico.Detalhe));
    }

    [Fact]
    public async Task UpdateGroups_ErroNoSase_RegistraFalha_EMantemRetornoOk()
    {
        await Cadastrado();
        _sase.AoIncluirNoGrupo = _ => (false, "HTTP 500");

        Assert.True((await Service().UpdateGroups(Email, ["g2"])).Success);

        Assert.False(Unico.Sucesso);
        Assert.Equal("Incluídos: TI; Retirados: Financeiro; Erro ao incluir em TI: HTTP 500", Unico.Detalhe);
    }

    [Fact]
    public async Task UpdateExpiration_RegistraAntesEDepois_ESemMudancaNaoRegistra()
    {
        var u = await Cadastrado();
        await Service().UpdateExpiration(u.ID_USUARIO_SASE, 30, null, Chefia);
        Assert.Empty(_auditor.Eventos);

        await Service().UpdateExpiration(u.ID_USUARIO_SASE, 30, "CH2", Chefia);
        Assert.Equal((AuditoriaAcao.Dados, true, "Chamado: (vazio) → CH2"), (Unico.Acao, Unico.Sucesso, Unico.Detalhe));
    }

    [Fact]
    public async Task Create_PelaApi_JaExisteAtivoNoSase_RegistraRecusa()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/api/users";
        _http.HttpContext = ctx;
        _sase.AoCriar = _ => (false, true, null, null);
        _sase.Lookup = new(SaseLookupStatus.Active, new SaseUserDto { Id = "s", Email = Email }, null);

        await Criar();

        Assert.False(Unico.Sucesso);
        Assert.Contains("já existe no SASE", Unico.Detalhe);
    }

    [Fact]
    public async Task Remove_BancoFalhaDepoisDoSase_RegistraQueAContaJaSaiu()
    {
        var u = await Cadastrado();
        _entra.AoRemover = new(EntraGroupStatus.Erro, Error: "HTTP 403");
        _banco.Falhar = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().Remove(u.ID_USUARIO_SASE, "Removido na tela", "obs"));

        Assert.False(Unico.Sucesso);
        Assert.Equal("Erro inesperado: banco fora; Conta já removida do SASE; Removido na tela; Observação: obs; " +
                     "Não saiu do grupo Allow Sase VPN do Entra: HTTP 403", Unico.Detalhe);
    }

    [Fact]
    public async Task UpdateGroups_BancoFalhaDepoisDoSase_RegistraOsGrupos()
    {
        await Cadastrado();
        _banco.Falhar = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().UpdateGroups(Email, ["g2"]));

        Assert.False(Unico.Sucesso);
        Assert.Equal("Erro inesperado: banco fora; Incluídos: TI; Retirados: Financeiro", Unico.Detalhe);
    }

    [Fact]
    public async Task Create_GruposDemoram_NaoPrendeAOperacao()
    {
        _grupos.Trava = true;
        var r = await Criar().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(r.Success);
        Assert.Contains("Grupos: g1", Unico.Detalhe);
    }
}
