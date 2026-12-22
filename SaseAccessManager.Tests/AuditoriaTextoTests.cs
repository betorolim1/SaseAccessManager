using SaseAccessManager.Helper;
using SaseAccessManager.Models;

namespace SaseAccessManager.Tests;

public class AuditoriaTextoTests
{
    private static readonly Dictionary<string, string> Nomes = new() { ["g1"] = "Financeiro", ["g2"] = "TI" };
    private static readonly DadosAuditados Antes = new(new(2027, 1, 21, 15, 0, 0, DateTimeKind.Utc), "CH1", "c1@x.gov.br", null);

    [Fact]
    public void Dados_MostraSoOQueMudou()
    {
        Assert.Equal("Prazo: 21/01/2027 → 22/03/2027",
            AuditoriaTexto.Dados(Antes, Antes with { ExpiracaoUtc = new(2027, 3, 22, 15, 0, 0, DateTimeKind.Utc) }));
        Assert.Equal("Chamado: CH1 → (vazio); 2ª chefia: (vazio) → c2@x.gov.br",
            AuditoriaTexto.Dados(Antes, Antes with { Chamado = "", Chefia2 = "c2@x.gov.br" }));
    }

    [Fact]
    public void Dados_MesmoDiaDeBrasilia_NaoMudou()
    {
        // 22/01 02:00 UTC ainda é 21/01 em Brasília
        Assert.Null(AuditoriaTexto.Dados(Antes, Antes with { ExpiracaoUtc = new(2027, 1, 22, 2, 0, 0, DateTimeKind.Utc), Chefia2 = " " }));
    }

    [Fact]
    public void Grupos_UsaNomes_EIdQuandoDesconhecido()
    {
        Assert.Equal("Incluídos: Financeiro, g9; Retirados: TI", AuditoriaTexto.Grupos(["g1", "g9"], ["g2"], Nomes));
        Assert.Null(AuditoriaTexto.Grupos([], [], Nomes));
    }

    [Fact]
    public void Concessao_OmiteVazios()
    {
        var u = new TemporarySaseUser
        {
            DH_EXPIRACAO = Antes.ExpiracaoUtc, DS_GRUPO_ACESSO = ["g1"], DS_CHAMADO = " ", DS_EMAIL_CHEFIA_1 = "c1@x.gov.br"
        };
        Assert.Equal("Prazo: 21/01/2027; Grupos: Financeiro; Chefia: c1@x.gov.br", AuditoriaTexto.Concessao(u, Nomes));
    }
}
