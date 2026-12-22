# Auditoria: plano de implementação

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** registrar quem fez cada operação no SAM e consultar isso por usuário e no geral.

**Architecture:** os serviços montam um `AuditoriaEvento` ao terminar cada operação e o entregam ao `IAuditor`, que
descobre o autor, grava pelo `IAuditoriaStore` em escopo próprio e nunca lança exceção. Um endpoint de leitura alimenta
as duas modais da lista de usuários.

**Tech Stack:** .NET 10, Razor Pages, EF Core + Npgsql, xUnit, JavaScript puro.

**Spec:** [2026-12-22-auditoria-design.md](../specs/2026-12-22-auditoria-design.md)

## Global Constraints

- Tabela `S_AUDITORIA`; script `Scripts/10_criar_auditoria.sql`; sem migration do EF e sem chave estrangeira.
- Os papéis `R_SASE_ACCESS_ADM` e `R_SASE_ACCESS_APL` recebem só `SELECT, INSERT`.
- Falha na auditoria nunca muda o resultado da operação.
- Datas em UTC no banco e em horário de Brasília na tela.
- Nunca gravar token, segredo ou link de renovação.
- Modo simulação não gera registro.
- Sem commit por tarefa: commit e push só no fim, depois do "Sim, enviar" do usuário.
- Integração com Postgres roda com `SAM_TEST_DB`; a senha nunca é impressa.

## Review Focus

1. Script não executado no banco: operações funcionam e a modal avisa (Tarefas 1 e 5).
2. Exceção no meio da operação: a falha é registrada e a exceção segue (Tarefa 3).
3. Contexto do EF sujo após operação que falhou: a auditoria não grava alterações pendentes do usuário (Tarefa 1).
4. Texto com HTML em observação ou erro: aparece como texto (Tarefa 6).
5. Renovação com página aberta por alguém logado: o autor é a chefia do link (Tarefas 2 e 4).

---

### Task 1: Tabela, entidade e gravação

**Files:**
- Create: `SaseAccessManager/Scripts/10_criar_auditoria.sql`, `SaseAccessManager/Models/Auditoria.cs`,
  `SaseAccessManager/Services/AuditoriaStore.cs`
- Modify: `SaseAccessManager/Data/AppDbContext.cs`, `SaseAccessManager/Program.cs`
- Test: `SaseAccessManager.Tests/Integration/AuditoriaStoreTests.cs`

**Interfaces (Produces):**
- `Auditoria` com as colunas da spec: `ID_AUDITORIA`, `DH_OPERACAO`, `TP_ACAO`, `TP_ORIGEM`, `NM_AUTOR`,
  `DS_EMAIL_AUTOR`, `DS_EMAIL_USUARIO`, `ID_USUARIO_SASE`, `ST_SUCESSO`, `DS_DETALHE`
- `record AuditoriaFiltro(DateTime? InicioUtc, DateTime? FimUtc, string? Acao, bool? Sucesso, string? Busca, int Pagina)`
- `record AuditoriaPagina(IReadOnlyList<Auditoria> Itens, int Total)`; `const int AuditoriaStore.PorPagina = 50`
- `IAuditoriaStore`: `Task GravarAsync(Auditoria a, CancellationToken ct)`,
  `Task<AuditoriaPagina> ListarAsync(AuditoriaFiltro f, CancellationToken ct)`,
  `Task<IReadOnlyList<Auditoria>> HistoricoAsync(string email, CancellationToken ct)`

- [ ] **Step 1:** escrever o script no formato do `08_criar_aviso_expiracao.sql` (BEGIN, tabela, PK, os dois índices da
  spec, comentários, GRANT, COMMIT) e rodá-lo no Postgres local. Esperado: `COMMIT` sem erro.
- [ ] **Step 2:** testes `[PostgresFact]`, com e-mails `@sam-teste.invalid`. Como o papel do SAM não apaga, a limpeza usa a
  conta dona da tabela, a mesma de `SAM_TEST_DB`:
  - `Listar_MaisRecentePrimeiro_EPagina`: 51 registros; página 1 tem 50, página 2 tem 1, `Total` = 51
  - `Listar_FiltraPorPeriodoAcaoResultadoEBusca`: a busca acha por nome do autor, e-mail do autor e e-mail do usuário,
    sem diferenciar maiúsculas; `%` e `_` são literais
  - `Historico_JuntaEmailEUpn`: `x@agro.gov.br` traz também o registro de `x@agricultura.gov.br`, e não o de outra pessoa
  - `Gravar_NaoLevaAlteracoesPendentes`: usuário alterado e não salvo em outro contexto continua intacto no banco
- [ ] **Step 3:** rodar. Esperado: falha de compilação (`AuditoriaStore` não existe).
- [ ] **Step 4:** implementar. O store é singleton e abre um escopo por chamada com `IServiceScopeFactory`. O histórico
  usa `EntraGroupService.MapearParaUpn`.
- [ ] **Step 5:** rodar de novo com `SAM_TEST_DB`. Esperado: tudo passa.

### Task 2: Auditor (autor e proteção contra falha)

**Files:**
- Create: `SaseAccessManager/Services/Auditor.cs`, `SaseAccessManager.Tests/Fakes/FakeAuditor.cs`
- Modify: `SaseAccessManager/Program.cs`
- Test: `SaseAccessManager.Tests/AuditorTests.cs`

**Interfaces:**
- Consumes: `IAuditoriaStore.GravarAsync`
- Produces:
  - `static class AuditoriaAcao`: `Criacao`, `Importacao`, `Grupos`, `Dados`, `Remocao`, `Reativacao`, `Renovacao`,
    `RemocaoSemCadastro`, `EntradaGrupoEntra`, `SaidaGrupoEntra`, e `string Rotulo(string acao, bool sucesso)`
  - `static class AuditoriaOrigem`: `Tela`, `Api`, `Chefia`, `Expiracao`, `Sincronizacao`
  - `record AuditoriaAutor(string Nome, string? Email, string Origem)`
  - `record AuditoriaEvento(string Acao, string EmailUsuario, Guid? UsuarioId, bool Sucesso, string? Detalhe, string OrigemAutomatica, AuditoriaAutor? Autor = null)`
  - `IAuditor`: `Task RegistrarAsync(AuditoriaEvento e)`
  - `FakeAuditor`: `List<AuditoriaEvento> Eventos`

- [ ] **Step 1:** testes:
  - `PessoaLogada_UsaNomeEEmailDoLogin`: claims `name` e `preferred_username`; origem `Tela`
  - `RotaApi_TemOrigemApi`: caminho `/api/users`
  - `SemRequisicao_AutorSistema`: nome `"Sistema"` e origem igual a `OrigemAutomatica`
  - `AutorInformado_TemPrioridade`: chefia vence mesmo com pessoa logada
  - `SemLogin_UsuarioDesconhecido`: caso do `DEBUG`
  - `NormalizaEmailDoUsuario`: grava em minúsculas e sem espaços
  - `FalhaAoGravar_NaoLanca_ELogaAOperacao`: o log de erro contém ação, autor e usuário
  - `Rotulo_FalhaDeCriacao`: `"Criação recusada"`; sucesso: `"Criação"`
- [ ] **Step 2:** rodar `dotnet test --filter AuditorTests`. Esperado: falha de compilação.
- [ ] **Step 3:** implementar e registrar no `Program.cs`. A gravação não usa o token de cancelamento da requisição.
- [ ] **Step 4:** rodar de novo. Esperado: tudo passa.

### Task 3: Operações do UserService

**Files:**
- Create: `SaseAccessManager/Helper/AuditoriaTexto.cs`, `SaseAccessManager.Tests/Fakes/FakeSaseClient.cs`,
  `SaseAccessManager.Tests/Fakes/FakeEntraGroupService.cs`
- Modify: `SaseAccessManager/Services/UserService.cs` (construtor recebe `IAuditor` e `ISaseGroupCache`),
  `SaseAccessManager.Tests/SaseAccessManager.Tests.csproj` (`Microsoft.EntityFrameworkCore.InMemory` 10.0.5, só nos testes)
- Test: `SaseAccessManager.Tests/AuditoriaTextoTests.cs`, `SaseAccessManager.Tests/UserServiceAuditoriaTests.cs`

**Interfaces:**
- Consumes: `IAuditor`, `AuditoriaEvento`, `AuditoriaAcao`
- Produces (`AuditoriaTexto`, funções puras; `nomes` leva o id do grupo ao nome, e id desconhecido aparece como está):
  - `string Concessao(TemporarySaseUser u, IReadOnlyDictionary<string,string> nomes)`
  - `string? Grupos(IEnumerable<string> incluidos, IEnumerable<string> retirados, IReadOnlyDictionary<string,string> nomes)`
  - `string? Dados(DadosAuditados antes, DadosAuditados depois)`, com
    `record DadosAuditados(DateTime ExpiracaoUtc, string? Chamado, string? Chefia1, string? Chefia2)`; `null` = nada mudou

- [ ] **Step 1:** testes de texto. `Dados` com prazo alterado dá `"Prazo: 21/01/2027 → 22/03/2027"`; o prazo é comparado
  por dia de Brasília; valor vazio aparece como `"(vazio)"`; mudanças são separadas por `"; "`.
- [ ] **Step 2:** testes do serviço, com banco em memória e fakes:
  - `Create_Sucesso_RegistraCriacao`; `Create_Conflito_RegistraFalhaComMesmaMensagem`
  - `Create_JaExisteAtivoNoSase_NaoRegistra` (a tela oferece a importação); `CreateBatch_JaExisteNoSase_RegistraRecusa`
  - `Create_ErroDeFormulario_NaoRegistra` (chefia inválida)
  - `Create_ExcecaoNoSase_RegistraFalhaEPropaga`
  - `Import_RegistraImportacao`; `Reactivate_RegistraReativacao`
  - `Remove_RegistraMotivoEObservacao`; `Remove_FalhaNoSase_RegistraErro`; `Remove_JaRemovido_NaoRegistra`
  - `Remove_FalhaNoGrupoDoEntra_FicaNoDetalhe`: sucesso, com aviso no detalhe
  - `UpdateGroups_RegistraNomes`; `UpdateGroups_SemMudanca_NaoRegistra`
  - `UpdateGroups_ErroNoSase_RegistraFalha_EMantemRetornoOk`
  - `UpdateExpiration_RegistraAntesEDepois`; `UpdateExpiration_SemMudanca_NaoRegistra`
- [ ] **Step 3:** rodar os dois arquivos de teste. Esperado: falha de compilação.
- [ ] **Step 4:** implementar. Registra a partir do ponto em que a operação chega ao Entra ou ao SASE. Erro ao buscar os
  nomes dos grupos não interrompe nada: usa os ids. `OrigemAutomatica` é `Expiracao`.
- [ ] **Step 5:** rodar de novo. Esperado: tudo passa.

### Task 4: Renovação e sincronização

**Files:**
- Modify: `SaseAccessManager/Notifications/RenewalService.cs`, `SaseAccessManager/Services/SaseAccessManager.cs`,
  `SaseAccessManager/Services/EntraGroupReconciler.cs` (os três construtores recebem `IAuditor`)
- Test: `SaseAccessManager.Tests/RenewalServiceTests.cs`, `SaseAccessManager.Tests/EntraGroupReconcilerTests.cs`,
  Create `SaseAccessManager.Tests/SaseSyncAuditoriaTests.cs`

**Interfaces:** Consumes: `IAuditor`, `FakeAuditor`, `FakeSaseClient`, `FakeEntraGroupService`

- [ ] **Step 1:** testes:
  - `Renovar_RegistraChefiaComoAutor`: autor é o e-mail do link; detalhe `"90 dias, até 10/03/2027"`
  - `Renovar_LinkInvalidoOuJaRenovado_NaoRegistra`
  - `RemoverOrfaos_UmaLinhaPorConta_ComFalhas`: uma conta removida e uma com erro
  - `AplicarGrupo_RegistraEntradasESaidas`: saída usa o UPN
  - `AplicarGrupo_DryRun_NaoRegistra`; `AplicarGrupo_NaoEncontradoNoEntra_NaoRegistra`
- [ ] **Step 2:** rodar as três classes. Esperado: falha de compilação.
- [ ] **Step 3:** implementar, com `OrigemAutomatica` = `Sincronizacao` nos dois serviços de sincronização. O registro da
  renovação vem depois da gravação e antes dos e-mails.
- [ ] **Step 4:** rodar a suíte completa. Esperado: tudo passa.

### Task 5: Endpoint de consulta

**Files:**
- Create: `SaseAccessManager/Services/AuditoriaConsulta.cs`
- Modify: `SaseAccessManager/Program.cs`
- Test: `SaseAccessManager.Tests/AuditoriaConsultaTests.cs`

**Interfaces (Produces):**
- `GET /api/auditoria?de=&ate=&acao=&resultado=ok|falha&busca=&pagina=` → `{ itens, total, pagina, porPagina }`
- `GET /api/auditoria/historico?email=` → `{ itens }`
- Item: `{ quando, acao, autor, emailAutor, usuario, origem, sucesso, detalhe }`, com `acao` já como rótulo
- Tabela ausente ou banco fora: status 503 e `{ erro: "Auditoria indisponível." }`
- Login exigido fora do `DEBUG`, no mesmo padrão do `/api/logs`

- [ ] **Step 1:** testes de `AuditoriaConsulta`:
  - `De_Ate_ViramPeriodoDeBrasiliaEmUtc`: `2026-12-22` cobre de 03:00 UTC do dia 22 até 03:00 UTC do dia 23
  - `SemPeriodo_UsaUltimos30Dias`; `PaginaInvalida_ViraPrimeira`
  - `Item_FormataHorarioDeBrasilia`: 17:10 UTC aparece como `22/12/2026 14:10`
  - `ErroNoStore_DevolveIndisponivel`
- [ ] **Step 2:** rodar. Esperado: falha de compilação.
- [ ] **Step 3:** implementar. O período usa `BrasiliaTime.PeriodoEmUtc`.
- [ ] **Step 4:** rodar de novo. Esperado: tudo passa.

### Task 6: Modais

**Files:**
- Create: `SaseAccessManager/wwwroot/js/auditoria.js`
- Modify: `SaseAccessManager/Pages/Users/Index.cshtml` e o CSS da página

**Interfaces:** Consumes: os dois endpoints da Tarefa 5

- [ ] **Step 1:** botão **Auditoria** ao lado de Logs e botão **Histórico** na coluna Ações, em qualquer status, inclusive
  Admin.
- [ ] **Step 2:** modal **Histórico: {e-mail}**, com data, ação, autor e detalhe. Vazio: "Nenhuma operação registrada
  desde que a auditoria foi ligada."
- [ ] **Step 3:** modal **Auditoria**, com filtros de período, ação, resultado e busca, paginação e total. Abre nos últimos
  30 dias.
- [ ] **Step 4:** todo texto entra por `textContent`; falhas usam a cor de erro dos logs; o 503 mostra a mensagem
  devolvida.
- [ ] **Step 5:** conferir no navegador com o banco local: histórico, filtros, página 2, falha destacada, observação com
  `<b>x</b>` exibida como texto, e largura de celular. Não criar nem remover usuários reais no SASE: usar registros de
  teste inseridos no banco local e apagá-los no fim. Esperado: sem erro no console.

### Task 7: Fechamento

- [ ] **Step 1:** suíte completa, com `SAM_TEST_DB`. Esperado: 0 falhas e 0 ignorados.
- [ ] **Step 2:** `dotnet build -c Release`. Esperado: 0 erros.
- [ ] **Step 3:** renomear temporariamente a tabela local, abrir as modais e conferir o aviso; desfazer a renomeação.
- [ ] **Step 4:** revisar o diff, apresentar ao usuário e pedir o ok para commit e push, lembrando que o técnico roda o
  script 10 **antes** do deploy.
