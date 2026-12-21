# Último uso do SASE — Plano de implementação

> **Para agentes:** SUB-SKILL OBRIGATÓRIO: use superpowers:subagent-driven-development ou superpowers:executing-plans
> para executar este plano tarefa por tarefa. Os passos usam checkbox (`- [ ]`).

**Objetivo:** gravar a data do último login de cada usuário no SASE, pelo agent e pela Microsoft. Mostrar essa
data na tela de usuários, numa coluna ordenável, com o filtro "Sem uso há +45 dias".

**Arquitetura:**
- Duas colunas novas em `s_usuario_sase`.
- **Agent:** o SyncWorker já baixa os usuários do SASE 4×/dia (0, 6, 12 e 18h) e passa a gravar
  `lastVPNSuccessLoginAt`.
- **Microsoft:** um worker novo, `UltimoUsoWorker`, lê uma vez por noite os logins bem-sucedidos no app "SASE"
  pelo Graph (`beta/auditLogs/signIns`), com o mesmo token do SAM-Graph.
- **Gravação:** as duas fontes gravam por `ExecuteUpdate`, com a condição "só se mais recente".
- **Regra:** a regra de inatividade fica numa classe estática pura. A tela a usa para a coluna e para um novo chip
  de status.

**Tecnologias:** .NET 10, Razor Pages, EF Core e Npgsql (PostgreSQL), MSAL client credentials, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-15-ultimo-uso-sase-design.md`

## Restrições globais

- **Escopo:** só mostrar e filtrar. Nada é removido, nenhum e-mail é enviado e o resumo do Teams não muda.
- **appId do app "SASE":** `f9ad4fab-8957-479e-8a2a-682e5b445821`. O Sase-p81 não tem logins e fica de fora.
- **Limite de inatividade:** `DiasInatividade` = **45**, configurável.
- **Colunas novas:**
  - Nomes: `dh_ultimo_login_agent` e `dh_ultimo_login_entra`.
  - Tipo: `TIMESTAMP WITH TIME ZONE NULL`, o padrão das outras colunas `dh_*`. O design dizia `TIMESTAMP`;
    seguimos o projeto.
  - Valores em UTC, com `DateTimeKind.Utc`.
- **Script SQL:** as colunas entram por `SaseAccessManager/Scripts/09_adicionar_ultimo_uso.sql`. Sem migration
  do EF, no mesmo padrão do `07_*.sql`.
- **Regra de gravação:** uma data só é substituída por outra mais recente. Ausente ou `null` nunca apaga.
- **Nada de segredo** no repositório. O appId não é segredo.
- **Em Development:** `UltimoUso:Habilitado = false`.
- **CSS/CSP:** sem estilos inline. O CSS vai em `wwwroot/css/users/index.css`.
- **Fins de linha:** preservar os de cada arquivo. `.cs` e `Index.cshtml` são CRLF.
- **Commit:** nada de commit ou push por tarefa. O usuário aprova o commit no fim ("Sim, enviar"), num commit único
  na `main` que inclui o spec e este plano.
- **Banco local:** o script 09 precisa rodar no Postgres local antes de subir o SAM localmente. Peça ao usuário,
  porque precisa de psql e da senha.

## Foco da revisão

1. **E-mail do SAM ≠ UPN.** `fulano@agro.gov.br` no SAM loga como `fulano@agricultura.gov.br`. O cruzamento usa
   `EntraGroupService.MapearParaUpn`. Externos (retorno `null`) não recebem data do Entra. Teste na Tarefa 4.
2. **Diferença de maiúsculas no UPN** retornado pelo Graph: comparar sem diferenciar. Teste na Tarefa 4.
3. **`DateTimeKind`:** o Npgsql recusa gravar um `DateTime` que não seja UTC em `timestamptz`. As datas do JSON do
   SASE e do Graph precisam sair com `Kind == Utc`. Testes nas Tarefas 3 e 4.
4. **Permissão AuditLog.Read.All ainda não concedida** (403): a coleta registra um aviso e termina sem exceção. O
   SyncWorker e o agent não são afetados. Teste na Tarefa 4.
5. **Usuário removido, ou sem `ID_USUARIO_PERIMETER`:** é ignorado pelas duas fontes e nunca aparece no chip de
   inativos. Testes nas Tarefas 2, 3 e 4.

---

### Tarefa 1: Colunas, modelo e gravação "só se mais recente"

**Arquivos:**
- Criar: `SaseAccessManager/Scripts/09_adicionar_ultimo_uso.sql`
- Alterar: `SaseAccessManager/Models/TemporarySaseUser.cs`, `SaseAccessManager/Data/AppDbContext.cs`,
  `SaseAccessManager/Services/PostgresUserStore.cs`
- Teste: `SaseAccessManager.Tests/Integration/PostgresUserStoreTests.cs`

**Interfaces:**
- Produz:
  - `TemporarySaseUser.DH_ULTIMO_LOGIN_AGENT : DateTime?` e `TemporarySaseUser.DH_ULTIMO_LOGIN_ENTRA : DateTime?`
  - `PostgresUserStore.RegistrarLoginAgent(Guid id, DateTime dataUtc) : Task<bool>`
  - `PostgresUserStore.RegistrarLoginEntra(Guid id, DateTime dataUtc) : Task<bool>`
  - O retorno é `true` quando gravou.

- [ ] **Passo 1: Escrever o script 09.** Mesmo formato do `07_adicionar_chefia_imediata.sql`:
  - Cabeçalho com o comando `psql`, e o SQL entre `BEGIN`/`COMMIT`.
  - `ADD COLUMN dh_ultimo_login_agent TIMESTAMP WITH TIME ZONE NULL` e `dh_ultimo_login_entra` (idem).
  - `COMMENT ON COLUMN` com estes textos:
    - agent: `'Último login bem-sucedido pelo agent do Harmony SASE (lastVPNSuccessLoginAt), UTC'`
    - entra: `'Último login bem-sucedido no app SASE pela Microsoft (logs de entrada do Entra), UTC'`
- [ ] **Passo 2: Escrever os testes de integração que falham**, em `PostgresUserStoreTests`:

```csharp
[PostgresFact]
public async Task RegistrarLoginAgent_SoGravaSeMaisRecente()
{
    var u = await Pg.CreateUserAsync(DateTime.UtcNow.AddDays(10));
    await using var db = Pg.NewContext();
    var store = new PostgresUserStore(db);
    var d1 = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    Assert.True(await store.RegistrarLoginAgent(u.ID_USUARIO_SASE, d1));
    Assert.False(await store.RegistrarLoginAgent(u.ID_USUARIO_SASE, d1.AddDays(-1)));   // mais antiga: ignora
    Assert.False(await store.RegistrarLoginAgent(u.ID_USUARIO_SASE, d1));               // igual: ignora
    Assert.True(await store.RegistrarLoginAgent(u.ID_USUARIO_SASE, d1.AddHours(1)));

    var after = await Pg.GetUserAsync(u.ID_USUARIO_SASE);
    Assert.Equal(d1.AddHours(1), after.DH_ULTIMO_LOGIN_AGENT);
    Assert.Null(after.DH_ULTIMO_LOGIN_ENTRA);
}
```

  Escrever também `RegistrarLoginEntra_SoGravaSeMaisRecente`, no mesmo formato, para a coluna do Entra.

- [ ] **Passo 3: Rodar e ver falhar.**
  - Comando: `dotnet test SaseAccessManager.Tests --filter "FullyQualifiedName~PostgresUserStoreTests"`
  - Esperado: erro de compilação CS1061 (`RegistrarLoginAgent` não existe).
  - Sem `SAM_TEST_DB`, depois de compilar os testes ficam "Ignorado". Isso é aceitável. Se o usuário tiver o banco
    local com o script 09, eles rodam.
- [ ] **Passo 4: Implementar.**
  - Propriedades no modelo, com `/// <summary>`.
  - Mapeamento em `AppDbContext`: `HasColumnName("dh_ultimo_login_agent")` / `"dh_ultimo_login_entra"`.
  - Os dois métodos com `ExecuteUpdateAsync`, condicionando o `Where` a `id` e
    `(coluna == null || coluna < dataUtc)`, e retornando `linhas > 0`. A condição fica no SQL para não sobrescrever
    um valor mais novo gravado em paralelo.
- [ ] **Passo 5: Rodar todos os testes.**
  - Comando: `dotnet test SaseAccessManager.Tests`
  - Esperado: 0 falhas (146 aprovados, mais os integrados ignorados).

### Tarefa 2: Configuração e regra de inatividade

**Arquivos:**
- Criar: `SaseAccessManager/Options/UltimoUsoOptions.cs`, `SaseAccessManager/Helper/UltimoUso.cs`
- Alterar: `SaseAccessManager/appsettings.Defaults.json`, `SaseAccessManager/appsettings.Development.json`,
  `SaseAccessManager/Program.cs`
- Teste: criar `SaseAccessManager.Tests/UltimoUsoTests.cs`; alterar `AppSettingsDefaultsTests.cs`

**Interfaces:**
- Consome: as propriedades da Tarefa 1.
- Produz:
  - `UltimoUsoOptions`:
    - `const string Section = "UltimoUso"`
    - `bool Habilitado = true`
    - `string SaseAppId = ""`
    - `int DiasInatividade = 45`
    - `static bool IsUnset(string?)`, igual ao `EntraGroupOptions.IsUnset`
  - `UltimoUso.Ultimo(TemporarySaseUser u) : (DateTime? DataUtc, string? Fonte)`:
    - `Fonte` vale `"agent"`, `"Microsoft"` ou `null`.
    - Retorna a maior das duas datas. Em empate, `"agent"`.
  - `UltimoUso.Referencia(TemporarySaseUser u) : DateTime` = `Ultimo(u).DataUtc ?? u.DH_CRIACAO`
  - `UltimoUso.Inativo(TemporarySaseUser u, int dias, DateTime agoraUtc) : bool` = Ativo, não admin e
    `agoraUtc - Referencia(u) > dias` (em dias).

- [ ] **Passo 1: Escrever os testes que falham** em `UltimoUsoTests`. Use um builder local `Novo(criacao, agent,
  entra, status = Active, perfil = "User")`.
  - `Ultimo_PegaAMaisRecente`: agent 10/12 e entra 12/12 → (12/12, "Microsoft"); o inverso → "agent".
  - `Ultimo_SemDatas_Null`: → (null, null).
  - `Inativo_SemUso_UsaCriacao`: criado há 46 dias, sem datas → `true`; criado há 10 dias → `false`.
  - `Inativo_UsoRecenteVence`: criado há 200 dias, entra há 3 dias → `false`.
  - `Inativo_Limite`: referência há exatamente 45 dias → `false`; há 45 dias e 1 hora → `true`.
  - `Inativo_IgnoraAdminERemovidoEErro`: perfil `"Admin"`, status `Removed` e status `Error`, todos com 100 dias
    sem uso → `false`.
- [ ] **Passo 2: Rodar e ver falhar.**
  - Comando: `dotnet test SaseAccessManager.Tests --filter "FullyQualifiedName~UltimoUsoTests"`
  - Esperado: erro de compilação (`UltimoUso` não existe).
- [ ] **Passo 3: Implementar** `UltimoUsoOptions` e `UltimoUso`.
- [ ] **Passo 4: Configuração.**
  - Em `appsettings.Defaults.json`, seção `UltimoUso`: `Habilitado: true`,
    `SaseAppId: "f9ad4fab-8957-479e-8a2a-682e5b445821"`, `DiasInatividade: 45`. Comentários no estilo das outras
    seções: o que é cada campo, e que a coleta pelo Entra exige AuditLog.Read.All no SAM-Graph e licença P1.
  - Em `appsettings.Development.json`: `"UltimoUso": { "Habilitado": false }`, com comentário.
  - Em `Program.cs`:
    - `Configure<UltimoUsoOptions>(GetSection(UltimoUsoOptions.Section))`.
    - Log de inicialização na categoria `"SaseAccessManager.UltimoUso"`:
      `"Último uso: coleta Entra = {sim/não}, app SASE configurado = {sim/não}, dias de inatividade = {N}"`.
- [ ] **Passo 5: Teste da configuração padrão.** Em `AppSettingsDefaultsTests`, no estilo dos testes que já
  existem, verificar que o Defaults real tem `UltimoUso:DiasInatividade = 45` e o `SaseAppId` acima. Rodar
  `dotnet test SaseAccessManager.Tests`. Esperado: 0 falhas.

### Tarefa 3: Fonte agent (SyncWorker)

**Arquivos:**
- Alterar: `SaseAccessManager/DTOs/SaseUserDto.cs`, `SaseAccessManager/Worker/SyncWorker.cs`
- Criar: `SaseAccessManager/Services/UltimoUsoAgent.cs`
- Teste: criar `SaseAccessManager.Tests/UltimoUsoAgentTests.cs`

**Interfaces:**
- Consome: `PostgresUserStore.RegistrarLoginAgent` (Tarefa 1).
- Produz:
  - `SaseUserDto.LastVPNSuccessLoginAt : DateTime?`
  - `UltimoUsoAgent.Calcular(IEnumerable<TemporarySaseUser> locais, IEnumerable<SaseUserDto> sase) :
    List<(Guid Id, DateTime DataUtc)>`
  - O resultado traz só usuários não removidos com `ID_USUARIO_PERIMETER`, encontrados no SASE (comparação sem
    diferenciar maiúsculas), cuja data veio na API e é mais recente que a gravada.
  - A data sai convertida para UTC.

- [ ] **Passo 1: Escrever os testes que falham.**
  - `Dto_LeCampo`: desserializar com `JsonOptions.Default`
    `{"data":[{"id":"p1","email":"a@x","firstName":"A","lastName":"B","lastVPNSuccessLoginAt":"2026-12-15T17:18:31.826Z"}]}`
    como `SaseUserSearchResponse`. Esperado:
    `Data[0].LastVPNSuccessLoginAt == new DateTime(2026,12,15,17,18,31,826, DateTimeKind.Utc)` e
    `Kind == DateTimeKind.Utc`.
  - `Dto_CampoAusente_Null`: o mesmo JSON sem o campo → `null`.
  - `Calcular_SoMaisRecentes`: casos com local sem data e API com data → entra; local mais novo que a API → fica
    fora; API sem data → fica fora.
  - `Calcular_IgnoraRemovidoESemPerimeter`: removido com data na API → fora; `ID_USUARIO_PERIMETER` nulo → fora.
  - `Calcular_IdSemDiferenciarMaiusculas`: local `"ABC"` e API `"abc"` → entra.
- [ ] **Passo 2: Rodar e ver falhar.**
  - Comando: `dotnet test SaseAccessManager.Tests --filter "FullyQualifiedName~UltimoUsoAgentTests"`
  - Esperado: erro de compilação.
- [ ] **Passo 3: Implementar** a propriedade no DTO e o `UltimoUsoAgent.Calcular`. Se `Kind` vier `Unspecified`,
  trate como UTC; se vier `Local`, use `ToUniversalTime()`.
- [ ] **Passo 4: Ligar no SyncWorker.**
  - Em `ExecuteSync`, logo depois de `SyncRoles`, chamar
    `await SyncUltimoLoginAgent(store, localUsers, saseUsers)`.
  - Esse método percorre o resultado de `Calcular` chamando `store.RegistrarLoginAgent` e registra
    `"Último login no agent atualizado para {N} usuário(s)."`.
  - Grava mesmo com `DryRun`, porque é só informação. Deixe isso num comentário.
  - Uma falha nesse passo não pode impedir os passos seguintes do sync: use `try/catch` com `LogError`, como já é
    feito no worker.
- [ ] **Passo 5: Rodar todos os testes.** Comando: `dotnet test SaseAccessManager.Tests`. Esperado: 0 falhas.

### Tarefa 4: Fonte Microsoft (coleta noturna pelo Graph)

**Arquivos:**
- Criar: `SaseAccessManager/Services/EntraSignInCollector.cs`, `SaseAccessManager/Worker/UltimoUsoWorker.cs`
- Alterar: `SaseAccessManager/Program.cs`
- Teste: criar `SaseAccessManager.Tests/EntraSignInCollectorTests.cs`

**Interfaces:**
- Consome:
  - `IEntraGroupTokenProvider`
  - `EntraGroupService.MapearParaUpn(string?) : string?`
  - `UltimoUsoOptions` (Tarefa 2)
  - `PostgresUserStore.RegistrarLoginEntra` (Tarefa 1)
- Produz:
  - `EntraSignInCollector(HttpClient, IEntraGroupTokenProvider, IOptionsMonitor<UltimoUsoOptions>,
    ILogger<EntraSignInCollector>)`, com a propriedade `Func<TimeSpan, CancellationToken, Task> Delay`
    (substituível nos testes, como no `EntraGroupService`).
  - `Task<Dictionary<string, DateTime>?> LerAsync(DateTime desdeUtc, CancellationToken ct)`:
    - Retorna UPN em minúsculas → maior `createdDateTime` em UTC.
    - Retorna `null` em 401/403: registra o aviso
      `"Último uso: sem permissão para ler os logs de entrada (falta AuditLog.Read.All no SAM-Graph?). Só o agent será usado."`.
    - Retorna `null` com `Habilitado = false` ou `SaseAppId` não configurado, sem nenhuma chamada.
  - `static DateTime CalcularDesde(DateTime? maiorGravadaUtc, DateTime agoraUtc)` =
    `max(maiorGravadaUtc - 1 dia, agoraUtc - 30 dias)`. Sem valor gravado, `agoraUtc - 30 dias`.
  - `static List<(Guid Id, DateTime DataUtc)> Cruzar(IEnumerable<TemporarySaseUser> locais, IReadOnlyDictionary<string, DateTime> porUpn)`:
    - Só não removidos.
    - Chave `MapearParaUpn(DS_EMAIL)`, sem diferenciar maiúsculas.
    - Só datas mais recentes que `DH_ULTIMO_LOGIN_ENTRA`.

- [ ] **Passo 1: Escrever os testes que falham.** Use o `RouteHandler`/`StubToken`/`Monitor` copiados do
  `EntraGroupServiceTests`. Respostas JSON no formato `{"value":[{"userPrincipalName":"..","createdDateTime":".."}],"@odata.nextLink":".."}`.
  - `Ler_MontaUrlEFiltro`: a primeira URL (já com unescape) começa com
    `https://graph.microsoft.com/beta/auditLogs/signIns?` e contém:
    - `appId eq 'f9ad4fab-8957-479e-8a2a-682e5b445821'`
    - `status/errorCode eq 0`
    - `createdDateTime ge 2026-11-16T00:00:00Z`
    - `signInEventTypes/any(t: t eq 'interactiveUser' or t eq 'nonInteractiveUser')`
  - `Ler_SeguePaginacaoEAgrupaPorUpn`: página 1 com `A@agricultura.gov.br` em 10/12, e nextLink; página 2 com
    `a@agricultura.gov.br` em 12/12 e `b@mpa.gov.br` em 11/12. Esperado: 2 chamadas,
    `["a@agricultura.gov.br"] == 12/12 UTC` e `Kind == Utc`.
  - `Ler_403_RetornaNullSemExcecao`: 403 → `null`.
  - `Ler_Desabilitado_NenhumaChamada`: com `Habilitado = false` → `null` e 0 requisições. Mesmo resultado com
    `SaseAppId = ""`.
  - `Ler_429_RespeitaRetryAfter`: 429 com `Retry-After: 2` e depois 200 → `esperas == [2s]`.
  - `CalcularDesde`, com agora = 16/12 03:00:
    - `null` → 16/11 03:00
    - 15/12 → 14/12
    - 01/10 → 16/11 03:00 (limite de 30 dias)
  - `Cruzar_MapeiaDominioDoSam`: local `fulano@agro.gov.br` + chave `fulano@agricultura.gov.br` → entra.
    Externo `x@empresa.com.br` → fora.
  - `Cruzar_SoMaisRecenteEIgnoraRemovido`.
- [ ] **Passo 2: Rodar e ver falhar.**
  - Comando: `dotnet test SaseAccessManager.Tests --filter "FullyQualifiedName~EntraSignInCollectorTests"`
  - Esperado: erro de compilação.
- [ ] **Passo 3: Implementar o `EntraSignInCollector`.**
  - Montagem da URL:
    - `$filter` = `appId eq '{id}' and createdDateTime ge {desde:yyyy-MM-ddTHH:mm:ssZ} and status/errorCode eq 0 and signInEventTypes/any(t: t eq 'interactiveUser' or t eq 'nonInteractiveUser')`
    - `$top=500`, com o filtro passado por `Uri.EscapeDataString`.
  - Segue `@odata.nextLink` até acabar.
  - Repete em 429/503 respeitando o `Retry-After`, entre 1 e 60 s, no máximo 4 tentativas, igual ao
    `EntraGroupService.SendAsync`.
  - Outro status ≠ 2xx gera `HttpRequestException` com status e um trecho de até 300 caracteres do corpo.
  - Nunca registrar o token no log.
- [ ] **Passo 4: Implementar o `UltimoUsoWorker`** (BackgroundService).
  - Roda todo dia às **01:00 de Brasília**, com o mesmo padrão de agendamento do `MonitoramentoWorker`. Registra
    `"Próxima coleta de último uso em …"`. Não roda na inicialização.
  - A cada execução, num scope:
    1. `store.GetAll()`
    2. `desde = CalcularDesde(max DH_ULTIMO_LOGIN_ENTRA)`
    3. `LerAsync`
    4. Se não for `null`: `Cruzar` e `RegistrarLoginEntra` para cada item.
    5. Log `"Último uso (Microsoft): {L} login(s) lidos desde {desde:dd/MM HH:mm}, {N} usuário(s) atualizados."`
  - Exceções viram `LogError` com `GetBaseException().Message`, e o worker continua no dia seguinte.
  - Em `Program.cs`, registrar `AddHttpClient<EntraSignInCollector>()` e `AddHostedService<UltimoUsoWorker>()`.
- [ ] **Passo 5: Rodar todos os testes.** Comando: `dotnet test SaseAccessManager.Tests`. Esperado: 0 falhas.

### Tarefa 5: Tela de usuários (coluna, ordenação e chip)

**Arquivos:**
- Alterar: `SaseAccessManager/Pages/Users/Index.cshtml`, `SaseAccessManager/Pages/Users/Index.cshtml.cs`,
  `SaseAccessManager/wwwroot/css/users/index.css`

**Interfaces:**
- Consome: `UltimoUso.Ultimo` / `Referencia` / `Inativo` e `UltimoUsoOptions.DiasInatividade` (Tarefa 2).
- Produz: `IndexModel.DiasInatividade : int`, lido de `IOptions<UltimoUsoOptions>` no construtor.

- [ ] **Passo 1: Coluna "Último uso"**, `th-sortable`, `data-sort="uso"`, entre "Expira em" e "Chamado".
  - A célula tem `data-uso="{segundos Unix de Referencia(u)}"`.
  - **Com data:** `dd/MM/yyyy` (`ToLocalTime()`, como a coluna "Criado em") e, embaixo, um `<small>` com "hoje"
    ou "há N dias" (N = dias inteiros desde a data).
  - **Tooltip (`title`):** `"Agent: dd/MM/yyyy HH:mm · Microsoft: dd/MM/yyyy HH:mm"`, com `—` na fonte que
    faltar.
  - **Sem data:** `<span class="uso-none">sem registro</span>`.
  - **Removidos:** `—`, como em "Expira em".
  - **Inativos:** quando `Inativo(...)`, a célula recebe a classe `uso-inativo` e um `⚠` antes da data.
- [ ] **Passo 2: Linha e chip.**
  - Linha com `Inativo(...)` recebe a classe `row-inactive`, junto de `RowClass`/`row-expiring`.
  - Novo chip depois de "A expirar":
    - `<button type="button" class="status-chip chip-inactive" data-filter="row-inactive" title="Ativos sem usar o SASE há mais de @DiasInatividade dias (último uso, ou criação se nunca usou)">Sem uso +@DiasInatividade d <strong>@inactiveCount</strong></button>`
    - `inactiveCount` é calculado no bloco `@{ }` do topo, junto dos outros contadores.
  - O filtro JS já funciona pela classe da linha, então não precisa mudar.
  - Corrigir `colspan="7"` para o novo total de colunas na linha de "Nenhum usuário encontrado".
- [ ] **Passo 3: Ordenação.** Em `sortTable`, acrescentar o ramo `field === 'uso'`, lendo `[data-uso]`. Removidos
  continuam no fim.
- [ ] **Passo 4: CSS.**
  - `.chip-inactive`: mesmo padrão do `.chip-expiring` (bolinha `::before` e `strong`), com uma cor de alerta
    diferente da de "a expirar".
  - `.uso-inativo`: cor de alerta. `.uso-none`: cor apagada, como `.expire-na`.
  - `small` da coluna: tamanho menor, numa linha própria.
- [ ] **Passo 5: Verificar no navegador.** Pré-requisito: o script 09 rodado no banco local.
  - Prepare dados com SQL no banco local. Peça ao usuário, ou use psql se disponível:
    - um usuário com `dh_ultimo_login_agent = now() - interval '3 days'`;
    - um com `dh_ultimo_login_entra = now() - interval '60 days'`;
    - os outros sem data. Os de teste local foram criados recentemente, então não ficam inativos.
  - Suba o SAM (`preview_start` "sam-verificacao") e confira:
    - a coluna mostra "há 3 dias", "há 60 dias ⚠" e "sem registro";
    - o chip conta 1 e filtra só esse usuário;
    - ordenar por "Último uso" funciona nos dois sentidos;
    - não há erro no console nem violação de CSP.
  - Tire um screenshot como prova. Depois desfaça os dados de teste.
- [ ] **Passo 6: Testes e build Release.**
  - Comandos: `dotnet test SaseAccessManager.Tests` e
    `dotnet build SaseAccessManager/SaseAccessManager.csproj -c Release`.
  - Esperado: 0 falhas, e 0 erros com só os 2 avisos `CS8601` que já existiam.

### Fechamento

- [ ] Atualizar o spec: o tipo das colunas passou a ser `TIMESTAMP WITH TIME ZONE`, e o cruzamento é por
  `MapearParaUpn`, não pelo `EmailNormalizer`.
- [ ] Mostrar o diff ao usuário e pedir aprovação do commit único na `main`, com o spec e o plano incluídos.
- [ ] Lembrar o usuário do que vem antes e depois do deploy:
  1. o técnico roda o script 09 **antes** de subir a versão;
  2. conceder AuditLog.Read.All ao SAM-Graph;
  3. depois do deploy, conferir nos logs "Último login no agent atualizado…" e, na manhã seguinte,
     "Último uso (Microsoft): …".
