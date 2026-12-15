# Resumo diário no Teams — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Às 00:05 (Brasília), de terça a sábado, o SAM posta no Teams (Workflow webhook) um card com criados, renovados pela chefia, vencidos e removidos do dia anterior; na segunda, um card do fim de semana (sábado e domingo); domingo não envia. Lista completa de pessoas.

**Architecture:** Função pura escolhe o período e monta o resumo a partir dos usuários e dos ciclos de aviso; outra função pura transforma o resumo em um ou mais payloads Adaptive Card (dividindo acima de ~25 KB); um sender HTTP tipado posta com retentativas; um BackgroundService agenda no padrão do NotificationWorker.

**Tech Stack:** .NET 10, EF Core/Npgsql, HttpClient tipado, xUnit, System.Text.Json.

**Spec:** `docs/superpowers/specs/2026-12-14-resumo-diario-teams-design.md`

## Global Constraints

- Seção de config `Monitoramento`: `Habilitado` (padrão true), `HoraExecucao` (padrão 0), `WebhookUrl` ("ENV"); valores no `appsettings.Defaults.json`.
- A URL só vem da variável `Monitoramento__WebhookUrl`; nunca logar o valor.
- Dias = calendário de Brasília (`BrasiliaTime`); datas no banco em UTC.
- Agenda: terça–sábado → dia anterior; segunda → sábado+domingo; domingo → não envia.
- Sem tabela nova, sem migração.
- Listas sem limite de nomes; se o payload passar de 25 000 bytes, dividir em mensagens "(parte i/n)" sem cortar nomes.
- Falha de envio: 3 tentativas (espera 2 s, 4 s), loga erro, não lança para fora do worker.
- Categoria de log começando com "SaseAccessManager" (o modal Logs filtra por isso): use `ILogger<T>` de classes no namespace SaseAccessManager.
- Textos em português, como o resto do app.

## Review Focus

- Período sem nenhuma movimentação → card sai com "Nenhuma movimentação…" (teste na Task 2).
- Remoção com status Error (falha no SASE) → ainda conta (vencido ou removido conforme o motivo) (teste na Task 1).
- Fronteira do dia: remoção às 23:59 de Brasília conta; às 00:00 do dia seguinte não (teste na Task 1).
- Nome com aspas/caracteres especiais → JSON válido (serializar com System.Text.Json, nunca concatenar) (teste na Task 2).
- `WebhookUrl` vazia ou "ENV" → nenhuma chamada HTTP, log de aviso (teste na Task 3).

---

### Task 1: Período e resumo

**Files:**
- Modify: `SaseAccessManager/Helper/BrasiliaTime.cs`
- Modify: `SaseAccessManager/Services/IAvisoStore.cs`, `SaseAccessManager/Services/PostgresAvisoStore.cs`, `SaseAccessManager.Tests/Fakes/FakeAvisoStore.cs`
- Create: `SaseAccessManager/Monitoring/ResumoDiario.cs`
- Test: `SaseAccessManager.Tests/ResumoDiarioTests.cs`

**Interfaces:**
- Produces:
  - `BrasiliaTime.PeriodoEmUtc(DateOnly inicio, DateOnly fim) -> (DateTime InicioUtc, DateTime FimUtc)`: 00:00 de `inicio` até 00:00 do dia seguinte a `fim` (exclusivo).
  - `IAvisoStore.GetRenovacoesAsync(DateTime inicioUtc, DateTime fimUtc, CancellationToken ct) -> Task<List<AvisoExpiracao>>`: ciclos com `DH_RENOVACAO` em [inicio, fim).
  - `record ResumoPessoa(string Nome, string Email, string? Detalhe, DateOnly Data)` (Data = dia do movimento em Brasília).
  - `record ResumoDiario(DateOnly Inicio, DateOnly Fim, List<ResumoPessoa> Criados, List<ResumoPessoa> Renovados, List<ResumoPessoa> Vencidos, List<ResumoPessoa> Removidos)` com `bool Vazio` e `bool VariosDias => Inicio != Fim`.
  - `static (DateOnly Inicio, DateOnly Fim)? ResumoDiario.PeriodoParaExecucao(DateOnly hoje)`: domingo → null; segunda → (hoje-2, hoje-1); demais → (hoje-1, hoje-1).
  - `static ResumoDiario ResumoDiario.Montar(DateOnly inicio, DateOnly fim, IEnumerable<TemporarySaseUser> usuarios, IEnumerable<AvisoExpiracao> renovacoes)`. Namespace `SaseAccessManager.Monitoring`.

Regras de `Montar` ("no período" = dentro de `PeriodoEmUtc`; listas ordenadas por data e depois por nome):
- Criados: `DH_CRIACAO` no período. Detalhe = `"chamado {DS_CHAMADO}, vence {BrasiliaTime.Format(DH_EXPIRACAO)}"`, omitindo a parte do chamado se nulo.
- Vencidos: `ST_USUARIO` Removed ou Error, `DH_TENTATIVA_REMOCAO` no período, `DS_MOTIVO_REMOCAO` começando com "Removido automaticamente por expiração". Detalhe null.
- Removidos: mesmo filtro, com outro motivo. Detalhe = motivo, mais " — " + `DS_OBSERVACAO_REMOCAO` se houver.
- Renovados: para cada renovação, o usuário por `ID_USUARIO_SASE` (ignorar se não existir mais). Detalhe = `"por {DS_EMAIL_RENOVADOR}, {NR_DIAS_RENOVACAO} dias"`.
- Nome = `NM_USUARIO` + " " + `NM_SOBRENOME` (trim).

- [ ] **Step 1: Write the failing tests** in `ResumoDiarioTests`:
  - `Criado_NoDia_Aparece_ComChamadoEVencimento`
  - `Vencido_E_Removido_SeparadosPeloMotivo`
  - `RemocaoComStatusErro_TambemConta`
  - `Fronteira_2359Conta_0000DoDiaSeguinteNao`: dia 13/12/2026; 14/12 02:59 UTC conta; 14/12 03:00 UTC não.
  - `Renovado_TrazQuemRenovouEDias_IgnoraUsuarioInexistente`
  - `DiaSemMovimento_Vazio`
  - `FimDeSemana_JuntaSabadoEDomingo`: período 12–13/12/2026 pega movimentos dos dois dias e não pega sexta 11/12.
  - `BrasiliaTime_PeriodoEmUtc`: 13/12/2026 a 13/12/2026 → 13/12 03:00 UTC a 14/12 03:00 UTC.
  - `PeriodoParaExecucao` (theory): seg 14/12/2026 → (12/12, 13/12); dom 13/12 → null; ter 15/12 → (14/12, 14/12); sáb 12/12 → (11/12, 11/12).
- [ ] **Step 2:** Run `dotnet test SaseAccessManager.Tests --filter ResumoDiarioTests`. Expected: compile failure.
- [ ] **Step 3:** Implement `PeriodoEmUtc`, `PeriodoParaExecucao`, `GetRenovacoesAsync` and `ResumoDiario.Montar`. For Postgres, use `AsNoTracking().Where(a => a.DH_RENOVACAO >= inicio && a.DH_RENOVACAO < fim)`. The fake filters its in-memory list.
- [ ] **Step 4:** Run the tests. Expected: all pass, and the full suite stays green.

### Task 2: Card do Teams

**Files:**
- Create: `SaseAccessManager/Monitoring/ResumoDiarioCard.cs`
- Test: `SaseAccessManager.Tests/ResumoDiarioCardTests.cs`

**Interfaces:**
- Consumes: `ResumoDiario` and `ResumoPessoa` (Task 1).
- Produces: `static List<string> ResumoDiarioCard.Montar(ResumoDiario resumo, int maxBytes = 25_000)`, returning JSON payloads ready to POST.

Payload format (Workflow "quando uma solicitação de webhook for recebida"):
`{"type":"message","attachments":[{"contentType":"application/vnd.microsoft.card.adaptive","content":{"$schema":"http://adaptivecards.io/schemas/adaptive-card.json","type":"AdaptiveCard","version":"1.4","msteams":{"width":"Full"},"body":[...]}}]}`

Body:
- Title TextBlock: `"SAM – resumo de dd/MM/yyyy"`. With several days: `"SAM – resumo do fim de semana (dd/MM a dd/MM/yyyy)"`. Append `" (parte i/n)"` when split.
- Totals TextBlock: `"Criados: X · Renovados pela chefia: X · Vencidos: X · Removidos: X"`.
- For each non-empty block: a header TextBlock (`weight: Bolder`) and a TextBlock with `wrap: true`, one line per person: `"• Nome (email) — detalhe"`. With several days, prefix `"dd/MM "` before the name.
- Empty summary: one TextBlock, "Nenhuma movimentação no dia." With several days: "Nenhuma movimentação no fim de semana."
- Splitting: add people in order until the next one would exceed `maxBytes`; repeat the header with "(continuação)".
- Build with `JsonNode`/`System.Text.Json`.

- [ ] **Step 1: Write the failing tests** in `ResumoDiarioCardTests`:
  - `Vazio_UmaMensagem_ComNenhumaMovimentacao`
  - `Normal_UmaMensagem_ComTituloTotaisEPessoas`: parse the JSON and check `attachments[0].contentType` and the texts.
  - `NomeComAspasEBarra_GeraJsonValido`
  - `FimDeSemana_TituloEDataNasLinhas`
  - `Grande_DivideEmPartes_SemPerderNinguem`: 600 people with `maxBytes: 5_000`. Expect more than one payload, each at most 5 000 UTF-8 bytes, titles with "(parte i/n)", and all 600 people present exactly once.
- [ ] **Step 2:** Run the tests. Expected: fail.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the tests. Expected: pass.

### Task 3: Envio, worker e configuração

**Files:**
- Create: `SaseAccessManager/Options/MonitoramentoOptions.cs`, `SaseAccessManager/Monitoring/TeamsWebhookSender.cs`, `SaseAccessManager/Worker/MonitoramentoWorker.cs`
- Modify: `SaseAccessManager/Program.cs`, `SaseAccessManager/appsettings.Defaults.json`
- Test: `SaseAccessManager.Tests/TeamsWebhookSenderTests.cs`

**Interfaces:**
- Consumes: Tasks 1 and 2; `PostgresUserStore.GetAll()`; `IAvisoStore`.
- Produces:
  - `MonitoramentoOptions { const Section = "Monitoramento"; bool Habilitado = true; int HoraExecucao = 0; string WebhookUrl = "ENV"; static bool IsUnset(string?) }`
  - `TeamsWebhookSender(HttpClient, IOptionsMonitor<MonitoramentoOptions>, ILogger<TeamsWebhookSender>)`:
    - Method `Task<bool> EnviarAsync(string payloadJson, CancellationToken ct)`.
    - Property `Func<TimeSpan, CancellationToken, Task> Delay`, replaceable in tests.
    - Any 2xx counts as success.
    - Up to 3 attempts, waiting 2 s and then 4 s. Network exceptions count as failures.
    - On final failure, return false and log an error with the status and a snippet of the body, never the URL.
  - `MonitoramentoWorker : BackgroundService`:
    - Logs "Monitoramento iniciado".
    - Schedules like `NotificationWorker.WaitUntilNextRun`, at `HoraExecucao`:05 Brasília, logging "Próximo resumo do Teams em … (dd/MM/yyyy HH:mm, Brasília)".
    - On each run, in order:
      - If `!Habilitado`, log and return.
      - If the URL is unset, log a warning and return.
      - Compute `periodo = ResumoDiario.PeriodoParaExecucao(BrasiliaTime.Today(UtcNow))`. If it is null, log "Domingo: o resumo fica para segunda (fim de semana)." and return.
      - Build the summary in a scope (`PostgresUserStore`, `IAvisoStore`).
      - Send each payload in order.
      - Log "Resumo de {inicio}–{fim} enviado ao Teams (Criados X, Renovados X, Vencidos X, Removidos X; N mensagem(ns))", or the error.
    - Any exception is logged and never brings the worker down.
    - In DEBUG, does not run at startup, so it does not post to the channel on every F5.
- Program.cs:
  - Add `Configure<MonitoramentoOptions>`, `AddHttpClient<TeamsWebhookSender>()` and `AddHostedService<MonitoramentoWorker>()`.
  - Add a startup log line next to the Grupo Entra one: `"Monitoramento: Habilitado = {H}, hora = {Hora}, webhook configurado = sim/não"`.
- appsettings.Defaults.json: add the section `"Monitoramento": { "Habilitado": true, "HoraExecucao": 0, "WebhookUrl": "ENV" }`.

- [ ] **Step 1: Write the failing tests** in `TeamsWebhookSenderTests`, with a stub `HttpMessageHandler` as in `EntraGroupServiceTests`:
  - `Sucesso202_UmaChamada_True`
  - `Falha500_TentaTresVezes_False`
  - `Falha_DepoisSucesso_True`
  - `UrlNaoConfigurada_NenhumaChamada_False`
- [ ] **Step 2:** Run the tests. Expected: fail.
- [ ] **Step 3:** Implement the options, sender, worker, Program.cs and Defaults changes.
- [ ] **Step 4:** Run `dotnet test SaseAccessManager.Tests`. Expected: all green. Run `dotnet build -c Release`. Expected: no errors.
- [ ] **Step 5: Manual check:** start the app locally (sam-verificacao). In the logs (`/api/logs`), expect "Monitoramento: Habilitado = True, hora = 0, webhook configurado = não" and "Próximo resumo do Teams em …". A real send only happens once the Workflow exists in Teams; the user creates it and supplies the URL through an environment variable.
- [ ] **Step 6: Commit**, only with explicit approval from the user.
