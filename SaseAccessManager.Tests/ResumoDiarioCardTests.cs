using System.Text;
using System.Text.Json.Nodes;
using SaseAccessManager.Monitoring;

namespace SaseAccessManager.Tests;

public class ResumoDiarioCardTests
{
    private static readonly DateOnly Dia = new(2026, 12, 13);

    private static ResumoDiario Resumo(DateOnly? inicio = null,
        List<ResumoPessoa>? criados = null, List<ResumoPessoa>? renovados = null,
        List<ResumoPessoa>? vencidos = null, List<ResumoPessoa>? removidos = null, int licencas = 0) =>
        new(inicio ?? Dia, Dia, criados ?? [], renovados ?? [], vencidos ?? [], removidos ?? [], licencas);

    private static ResumoPessoa P(string nome, string? detalhe = null, DateOnly? data = null) =>
        new(nome, nome.ToLowerInvariant().Replace(' ', '.') + "@agro.gov.br", detalhe, data ?? Dia);

    /// <summary>Textos de todos os TextBlocks do card, na ordem.</summary>
    private static List<string> Textos(string payload)
    {
        var json = JsonNode.Parse(payload)!;
        Assert.Equal("message", (string?)json["type"]);
        var att = json["attachments"]![0]!;
        Assert.Equal("application/vnd.microsoft.card.adaptive", (string?)att["contentType"]);
        Assert.Equal("AdaptiveCard", (string?)att["content"]!["type"]);
        return att["content"]!["body"]!.AsArray().Select(b => (string)b!["text"]!).ToList();
    }

    [Fact]
    public void Vazio_UmaMensagem_ComNenhumaMovimentacao()
    {
        var payloads = ResumoDiarioCard.Montar(Resumo());

        var textos = Textos(Assert.Single(payloads));
        Assert.Equal("SAM – resumo de 13/12/2026", textos[0]);
        Assert.Contains("Nenhuma movimentação no dia.", textos);
    }

    [Fact]
    public void Normal_UmaMensagem_ComTituloTotaisEPessoas()
    {
        var resumo = Resumo(
            criados: [P("Ana Souza", "chamado 1, vence 31/12/2026")],
            renovados: [P("Bruno", "por chefe@agro.gov.br, 90 dias")],
            vencidos: [P("Carla"), P("Davi")],
            removidos: [P("Edu", "Saiu do órgão")]);

        var textos = Textos(Assert.Single(ResumoDiarioCard.Montar(resumo)));
        var tudo = string.Join("\n", textos);

        Assert.Equal("SAM – resumo de 13/12/2026", textos[0]);
        Assert.Equal("Licenças ativas: 0", textos[1]);
        Assert.Equal("Criados: 1 · Renovados pela chefia: 1 · Vencidos: 2 · Removidos: 1", textos[2]);
        Assert.Contains("• Ana Souza (ana.souza@agro.gov.br) — chamado 1, vence 31/12/2026", tudo);
        Assert.Contains("• Bruno (bruno@agro.gov.br) — por chefe@agro.gov.br, 90 dias", tudo);
        Assert.Contains("• Carla (carla@agro.gov.br)", tudo);
        Assert.Contains("• Edu (edu@agro.gov.br) — Saiu do órgão", tudo);
        Assert.DoesNotContain("Nenhuma movimentação", tudo);
    }

    [Fact]
    public void NomeComAspasEBarra_GeraJsonValido()
    {
        var resumo = Resumo(removidos: [P("João \"Jota\" \\ D'Ávila", "motivo com \"aspas\"\nlinha")]);

        var tudo = string.Join("\n", Textos(Assert.Single(ResumoDiarioCard.Montar(resumo))));

        Assert.Contains("João \"Jota\" \\ D'Ávila", tudo);
    }

    [Fact]
    public void FimDeSemana_TituloEDataNasLinhas()
    {
        var resumo = Resumo(new DateOnly(2026, 12, 12),
            removidos: [P("Ana", "manual", new DateOnly(2026, 12, 12)), P("Bruno", "manual", Dia)]);

        var textos = Textos(Assert.Single(ResumoDiarioCard.Montar(resumo)));
        var tudo = string.Join("\n", textos);

        Assert.Equal("SAM – resumo do fim de semana (12/12 a 13/12/2026)", textos[0]);
        Assert.Contains("• 12/12 Ana (ana@agro.gov.br) — manual", tudo);
        Assert.Contains("• 13/12 Bruno (bruno@agro.gov.br) — manual", tudo);

        var vazio = Textos(Assert.Single(ResumoDiarioCard.Montar(Resumo(new DateOnly(2026, 12, 12)))));
        Assert.Contains("Nenhuma movimentação no fim de semana.", vazio);
    }

    [Fact]
    public void Grande_DivideEmPartes_SemPerderNinguem()
    {
        var pessoas = Enumerable.Range(1, 600).Select(i => P($"Pessoa {i:000}", "Removido automaticamente")).ToList();
        var resumo = Resumo(vencidos: pessoas.Take(300).ToList(), removidos: pessoas.Skip(300).ToList());

        var payloads = ResumoDiarioCard.Montar(resumo, maxBytes: 5_000);

        Assert.True(payloads.Count > 1);
        var linhas = new List<string>();
        for (var i = 0; i < payloads.Count; i++)
        {
            Assert.True(Encoding.UTF8.GetByteCount(payloads[i]) <= 5_000, $"parte {i + 1} passou do limite");
            var textos = Textos(payloads[i]);
            Assert.Equal($"SAM – resumo de 13/12/2026 (parte {i + 1}/{payloads.Count})", textos[0]);
            linhas.AddRange(textos.SelectMany(t => t.Split('\n')).Where(l => l.StartsWith("• ")));
        }

        Assert.Equal(600, linhas.Count);
        foreach (var p in pessoas)
            Assert.Single(linhas, l => l.StartsWith($"• {p.Nome} ("));
    }

    [Fact]
    public void LicencasAtivas_AparecemMesmoSemMovimentacao()
    {
        var textos = Textos(Assert.Single(ResumoDiarioCard.Montar(Resumo(licencas: 412))));

        Assert.Equal(["SAM – resumo de 13/12/2026", "Licenças ativas: 412", "Nenhuma movimentação no dia."], textos);
    }

    [Fact]
    public void LicencasAtivas_LinhaMaiorQueOLimite_NaoGeraParteVazia()
    {
        var resumo = Resumo(criados: [P("Ana", new string('x', 2000)), P("Bruno")], licencas: 5);

        var payloads = ResumoDiarioCard.Montar(resumo, maxBytes: 1500);

        Assert.All(payloads, p => Assert.Contains(Textos(p), t => t.StartsWith("• ")));
        Assert.All(payloads, p => Assert.Equal("Licenças ativas: 5", Textos(p)[1]));
    }
}
