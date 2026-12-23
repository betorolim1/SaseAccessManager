using System.Text;
using System.Text.Json.Nodes;

namespace SaseAccessManager.Monitoring
{
    /// <summary>
    /// Transforma o resumo em payloads para o Workflow do Teams ("quando uma solicitação de webhook for recebida"),
    /// cada um com um Adaptive Card. Acima de <c>maxBytes</c> divide em partes, sem cortar nomes.
    /// </summary>
    public static class ResumoDiarioCard
    {
        // Reserva de espaço para o sufixo " (parte i/n)" do título
        private const string SufixoReserva = " (parte 999/999)";

        public static List<string> Montar(ResumoDiario resumo, int maxBytes = 25_000)
        {
            var titulo = resumo.VariosDias
                ? $"SAM – resumo do fim de semana ({resumo.Inicio:dd/MM} a {resumo.Fim:dd/MM/yyyy})"
                : $"SAM – resumo de {resumo.Fim:dd/MM/yyyy}";

            var licencas = $"Licenças ativas: {resumo.LicencasAtivas}";

            if (resumo.Vazio)
            {
                var vazio = resumo.VariosDias ? "Nenhuma movimentação no fim de semana." : "Nenhuma movimentação no dia.";
                return [Payload(titulo, [Texto(licencas), Texto(vazio)])];
            }

            var totais = $"Criados: {resumo.Criados.Count} · Renovados pela chefia: {resumo.Renovados.Count} · " +
                         $"Vencidos: {resumo.Vencidos.Count} · Removidos: {resumo.Removidos.Count}";

            var secoes = new (string Nome, List<ResumoPessoa> Pessoas)[]
            {
                ("Criados", resumo.Criados),
                ("Renovados pela chefia", resumo.Renovados),
                ("Vencidos", resumo.Vencidos),
                ("Removidos", resumo.Removidos)
            };

            var partes = new List<List<JsonObject>>();
            List<JsonObject> NovaParte() { var p = new List<JsonObject> { Texto(licencas), Texto(totais) }; partes.Add(p); return p; }

            var atual = NovaParte();
            var linhasFixas = atual.Count;
            foreach (var (nome, pessoas) in secoes.Where(s => s.Pessoas.Count > 0))
            {
                var secaoNestaParte = false;
                foreach (var pessoa in pessoas)
                {
                    var linha = Texto(Linha(pessoa, resumo.VariosDias), espacamento: "None");
                    var cabecalho = secaoNestaParte ? null : Cabecalho(nome, pessoas.Count, continuacao: false);

                    if (!Cabe(titulo, atual, cabecalho, linha, maxBytes) && atual.Count > linhasFixas)
                    {
                        atual = NovaParte();
                        cabecalho = Cabecalho(nome, pessoas.Count, continuacao: secaoNestaParte || cabecalho == null);
                    }

                    if (cabecalho != null)
                        atual.Add(cabecalho);
                    atual.Add(linha);
                    secaoNestaParte = true;
                }
            }

            if (partes.Count == 1)
                return [Payload(titulo, partes[0])];

            return partes.Select((p, i) => Payload($"{titulo} (parte {i + 1}/{partes.Count})", p)).ToList();
        }

        private static string Linha(ResumoPessoa p, bool comData)
        {
            var sb = new StringBuilder("• ");
            if (comData)
                sb.Append(p.Data.ToString("dd/MM")).Append(' ');
            sb.Append(p.Nome).Append(" (").Append(p.Email).Append(')');
            if (!string.IsNullOrWhiteSpace(p.Detalhe))
                sb.Append(" — ").Append(p.Detalhe);
            return sb.ToString();
        }

        private static bool Cabe(string titulo, List<JsonObject> parte, JsonObject? cabecalho, JsonObject linha, int maxBytes)
        {
            var teste = new List<JsonObject>(parte);
            if (cabecalho != null)
                teste.Add(cabecalho);
            teste.Add(linha);
            return Encoding.UTF8.GetByteCount(Payload(titulo + SufixoReserva, teste)) <= maxBytes;
        }

        private static JsonObject Cabecalho(string nome, int total, bool continuacao) => new()
        {
            ["type"] = "TextBlock",
            ["text"] = continuacao ? $"{nome} ({total}) (continuação)" : $"{nome} ({total})",
            ["weight"] = "Bolder",
            ["spacing"] = "Medium",
            ["wrap"] = true
        };

        private static JsonObject Texto(string texto, string? espacamento = null)
        {
            var obj = new JsonObject { ["type"] = "TextBlock", ["text"] = texto, ["wrap"] = true };
            if (espacamento != null)
                obj["spacing"] = espacamento;
            return obj;
        }

        private static string Payload(string titulo, List<JsonObject> corpo)
        {
            var body = new JsonArray
            {
                new JsonObject { ["type"] = "TextBlock", ["text"] = titulo, ["size"] = "Large", ["weight"] = "Bolder", ["wrap"] = true }
            };
            foreach (var item in corpo)
                body.Add(item.DeepClone());

            var payload = new JsonObject
            {
                ["type"] = "message",
                ["attachments"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["contentType"] = "application/vnd.microsoft.card.adaptive",
                        ["content"] = new JsonObject
                        {
                            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
                            ["type"] = "AdaptiveCard",
                            ["version"] = "1.4",
                            ["msteams"] = new JsonObject { ["width"] = "Full" },
                            ["body"] = body
                        }
                    }
                }
            };
            return payload.ToJsonString();
        }
    }
}
