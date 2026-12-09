# Aviso às chefias antes da expiração — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** O SAM avisa por e-mail as chefias (15 e 3 dias antes) e o usuário antes da expiração, e a chefia pode renovar o acesso por um link assinado, sem login.

**Architecture:** Um `NotificationWorker` (8h, Brasília) chama um `NotificationService`. O serviço decide o que enviar com uma política pura (`NotificationPolicy`), grava ciclos e links em duas tabelas novas (`IAvisoStore`) e envia pelo Graph (`IEmailSender`; em DEBUG, um decorator redireciona tudo para o endereço de teste). Uma Razor Page anônima, `/Renovacao/{token}`, valida o token HMAC e renova por meio do `RenewalService`. O `RenewalService` usa um UPDATE condicional, o que garante uso único e protege contra corrida com o `SyncWorker`.

**Tech Stack:** .NET 10, ASP.NET Core Razor Pages, EF Core + Npgsql (PostgreSQL), MSAL (`Microsoft.Identity.Client`, já transitivo via Microsoft.Identity.Web), Microsoft Graph REST `sendMail`, xUnit (projeto de testes novo).

**Spec:** `docs/superpowers/specs/2026-12-02-aviso-chefias-design.md`

## Global Constraints

- Todos os caminhos abaixo são relativos à raiz do repositório. O projeto web fica em `SaseAccessManager/`.
- Banco: tabelas `s_*` em minúsculo; colunas com prefixos `ID_`/`DS_`/`NM_`/`DH_`/`ST_`/`NR_`; propriedades C# em MAIÚSCULO, iguais à coluna, mapeadas por `HasColumnName` no `AppDbContext`. Mudança de banco só por script SQL numerado (`Scripts/08_...sql`), no estilo do script 02: CREATE, PK, índices, COMMENT, GRANT para `R_SASE_ACCESS_ADM` e `R_SASE_ACCESS_APL`.
- Datas gravadas em UTC (`timestamptz`). Dias, datas exibidas e horário do worker usam o fuso de Brasília (`E. South America Standard Time`, o mesmo ID que o `ExpirationWorker` já usa).
- Valores: aviso a **15** dias; lembrete a **3** dias; worker às **8h**; renovação de **1 a 365** dias, contada a partir da expiração **atual**; presets **30/90/180/365**.
- Em DEBUG nenhum e-mail sai para o destinatário real. Sem `Notificacao:RedirecionarPara` configurado, o envio é **recusado** (exceção).
- O token de renovação nunca aparece em log em Release. Em DEBUG, o link é logado.
- `Notificacao:Habilitado` vale `false` por padrão em `appsettings.json`.
- Página de renovação: CSP com nonce, sem handlers inline, DOM via `createElement`/`textContent`, `\x40` em vez de `@` dentro de JS em `.cshtml`. GET nunca escreve no banco. O `Referrer-Policy: no-referrer` já é global no `Program.cs` e deve continuar.
- Todo dado variável que entra no HTML dos e-mails passa por `HtmlEncoder.Default.Encode`.
- Textos para o usuário em português.

## Review Focus

1. **Chefia 1 igual à chefia 2, ou com caixa/espaços diferentes** → um único e-mail e um único link por endereço normalizado (`Trim().ToLowerInvariant()`). Teste em Task 6.
2. **Chefia abre o link no dia do vencimento, depois que o `ExpirationWorker` das 3h removeu o usuário** → mensagem "acesso já expirado ou removido, abra chamado no AtendeTI", sem nenhuma escrita. Teste em Task 7.
3. **Duplo clique em "Renovar" ou duas chefias renovando ao mesmo tempo** → só uma renovação vale; a segunda vê "já renovado por X". Teste (fake) em Task 7 e verificação manual no Postgres em Task 7.
4. **`Habilitado=true` com `ChaveAssinatura` ou `Remetente` vazios, ou Graph fora do ar** → o worker loga o erro, não marca nada como enviado e não derruba a aplicação; a próxima execução tenta de novo. Teste em Task 6.
5. **Usuário criado com 2 dias de prazo** → recebe só o aviso, nunca aviso e lembrete juntos, e nunca o lembrete depois. Teste em Task 1 e Task 6.

---

### Task 1: Projeto de testes, fuso de Brasília e política de envio

**Files:**
- Create: `SaseAccessManager.Tests/SaseAccessManager.Tests.csproj` (xUnit, `net10.0`, `ProjectReference` para `../SaseAccessManager/SaseAccessManager.csproj`)
- Modify: `SaseAccessManager.slnx` (adicionar o projeto de testes)
- Create: `SaseAccessManager/Helper/BrasiliaTime.cs`
- Create: `SaseAccessManager/Notifications/NotificacaoOptions.cs`
- Create: `SaseAccessManager/Notifications/NotificationPolicy.cs`
- Test: `SaseAccessManager.Tests/NotificationPolicyTests.cs`

**Interfaces:**
- Produces:
  - `public static class BrasiliaTime { DateTime ToBrasilia(DateTime utc); DateOnly Today(DateTime nowUtc); int DiasRestantes(DateTime expiracaoUtc, DateTime nowUtc); string Format(DateTime utc) /* "dd/MM/yyyy" */; }` em que `DiasRestantes` = diferença em dias de calendário de Brasília (pode ser negativa).
  - `public class NotificacaoOptions { public const string Section = "Notificacao"; bool Habilitado; string Remetente = ""; string UrlBase = ""; string ChaveAssinatura = ""; int DiasAviso = 15; int DiasLembrete = 3; int HoraExecucao = 8; string? RedirecionarPara; string? EmailEquipe; }`
  - `public enum NoticeKind { Aviso, Lembrete }`
  - `public static class NotificationPolicy { static bool InWindow(DateTime expiracaoUtc, DateTime nowUtc, NotificacaoOptions o); static NoticeKind? Due(DateTime expiracaoUtc, DateTime nowUtc, DateTime? avisoEnviadoUtc, DateTime? lembreteEnviadoUtc, NotificacaoOptions o); }`

- [ ] **Step 1: Criar o projeto de testes e adicioná-lo ao `.slnx`.** Rodar `dotnet build` na raiz. Esperado: build OK.

- [ ] **Step 2: Escrever os testes que falham**

```csharp
// now = 2026-12-02 11:00 UTC (08:00 Brasília)
[Fact] DiasRestantes_UsaCalendarioDeBrasilia()
    // exp 2026-12-17 02:00 UTC = 16/12 23:00 Brasília → 14
    Assert.Equal(14, BrasiliaTime.DiasRestantes(new(2026,12,17,2,0,0,DateTimeKind.Utc), now));
[Fact] InWindow_15Dias_True / InWindow_16Dias_False / InWindow_JaExpirado_False   // exp <= now → false
[Fact] Due_SemAvisoDentroDaJanela_Aviso()               // 15 dias, aviso null → Aviso
[Fact] Due_AvisoEnviado_AindaMaisDe3Dias_Nada()         // 10 dias, aviso enviado → null
[Fact] Due_3Dias_AvisoEnviadoCom15_Lembrete()           // → Lembrete
[Fact] Due_3Dias_LembreteJaEnviado_Nada()
[Fact] Due_EntrouNaJanelaCom2Dias_SoAviso_NuncaLembrete()
    // aviso null, 2 dias → Aviso; depois aviso enviado com 2 dias restantes, no dia seguinte (1 dia) → null
[Fact] Due_ForaDaJanela_Nada()                          // 20 dias → null
```

- [ ] **Step 3: Rodar** `dotnet test SaseAccessManager.Tests`. Esperado: FAIL (tipos inexistentes).

- [ ] **Step 4: Implementar** `BrasiliaTime`, `NotificacaoOptions` e `NotificationPolicy`. Regra do `Due`: fora da janela → `null`; sem aviso → `Aviso`; lembrete só se `DiasRestantes ≤ DiasLembrete`, lembrete ainda não enviado **e** `DiasRestantes(exp, avisoEnviado) > DiasLembrete`; senão `null`.

- [ ] **Step 5: Rodar** `dotnet test`. Esperado: PASS.

- [ ] **Step 6: Commit** — `feat: política de aviso de expiração e projeto de testes`

---

### Task 2: Tabelas de aviso e link (script 08, entidades, store)

**Files:**
- Create: `SaseAccessManager/Scripts/08_criar_aviso_expiracao.sql`
- Create: `SaseAccessManager/Models/AvisoExpiracao.cs`, `SaseAccessManager/Models/LinkRenovacao.cs`
- Modify: `SaseAccessManager/Data/AppDbContext.cs` (dois `DbSet` e os mapeamentos)
- Create: `SaseAccessManager/Services/IAvisoStore.cs`, `SaseAccessManager/Services/PostgresAvisoStore.cs`
- Modify: `SaseAccessManager/Program.cs` (`AddScoped<IAvisoStore, PostgresAvisoStore>()`)
- Test: `SaseAccessManager.Tests/Fakes/FakeAvisoStore.cs` (fake em memória, usado nas Tasks 6 e 7)

**Interfaces:**
- Produces:
  - `AvisoExpiracao { Guid ID_AVISO_EXPIRACAO; Guid ID_USUARIO_SASE; DateTime DH_EXPIRACAO_REFERENCIA; DateTime? DH_ENVIO_AVISO_USUARIO; DateTime? DH_ENVIO_LEMBRETE_USUARIO; DateTime? DH_RENOVACAO; string? DS_EMAIL_RENOVADOR; int? NR_DIAS_RENOVACAO; }`
  - `LinkRenovacao { Guid ID_LINK_RENOVACAO; Guid ID_AVISO_EXPIRACAO; string DS_EMAIL_CHEFIA; DateTime DH_CRIACAO; DateTime? DH_ENVIO_AVISO; DateTime? DH_ENVIO_LEMBRETE; }`
  - `public record LinkContext(LinkRenovacao Link, AvisoExpiracao Aviso, TemporarySaseUser User);`
  - `public record CycleSummary(Guid UserId, DateTime? PrimeiroAvisoUtc, DateTime? RenovacaoUtc, string? Renovador, int? Dias);`
  - `public enum RenewOutcome { Renewed, AlreadyRenewed, StateChanged }`
  - `public interface IAvisoStore {`
    - `Task<AvisoExpiracao> GetOrCreateCycleAsync(Guid userId, DateTime expiracaoUtc, CancellationToken ct);`
    - `Task<LinkRenovacao> GetOrCreateLinkAsync(Guid avisoId, string emailChefia, DateTime nowUtc, CancellationToken ct);`
    - `Task MarkLinkSentAsync(Guid linkId, NoticeKind kind, DateTime nowUtc, CancellationToken ct);`
    - `Task MarkUserSentAsync(Guid avisoId, NoticeKind kind, DateTime nowUtc, CancellationToken ct);`
    - `Task<LinkContext?> GetLinkContextAsync(Guid linkId, CancellationToken ct);`
    - `Task<RenewOutcome> TryRenewAsync(Guid avisoId, Guid userId, DateTime expiracaoReferenciaUtc, int dias, string emailRenovador, DateTime nowUtc, CancellationToken ct);`
    - `Task<Dictionary<Guid, CycleSummary>> GetLatestCyclesAsync(CancellationToken ct);`
    - `Task<IAsyncDisposable?> TryAcquireRunLockAsync(CancellationToken ct); }`

- [ ] **Step 1: Escrever o script 08.** Criar as duas tabelas com os tipos do spec (`uuid`, `timestamptz`, `varchar(254)`, `integer`). Adicionar `UNIQUE (id_usuario_sase, dh_expiracao_referencia)`, `UNIQUE (id_aviso_expiracao, ds_email_chefia)`, as FKs com `ON DELETE CASCADE`, os COMMENTs de tabela e de cada coluna e os GRANTs. Envolver em `BEGIN; … COMMIT;`, como no script 07.

- [ ] **Step 2: Aplicar no banco local** (`psql -U sase_access -d sase_manager -f Scripts/08_criar_aviso_expiracao.sql`). Esperado: `COMMIT` sem erro. `\d s_aviso_expiracao` mostra as colunas.

- [ ] **Step 3: Criar as entidades, os mapeamentos e o `PostgresAvisoStore`.** Detalhes que o implementador não deduz sozinho:
  - `GetOrCreate*` normaliza o e-mail (`Trim().ToLowerInvariant()`). Em corrida, trata a violação de UNIQUE relendo o registro.
  - `TryRenewAsync` roda numa transação com dois `ExecuteUpdateAsync`:
    1. aviso `WHERE id = @aviso AND DH_RENOVACAO IS NULL` → 0 linhas = `AlreadyRenewed`;
    2. usuário `WHERE id = @user AND DH_EXPIRACAO = @ref AND ST_USUARIO = Active AND DH_EXPIRACAO > @now`, com `SetProperty(u => u.DH_EXPIRACAO, u => u.DH_EXPIRACAO.AddDays(dias))` → 0 linhas = rollback + `StateChanged`.
  - `TryAcquireRunLockAsync`: `Database.OpenConnectionAsync()` + `SELECT pg_try_advisory_lock(73100801)`. Se retornar `false`, fecha a conexão e devolve `null`. O `DisposeAsync` faz `pg_advisory_unlock(73100801)` e fecha a conexão.
  - `GetLatestCyclesAsync`: o ciclo com maior `DH_EXPIRACAO_REFERENCIA` por usuário. `PrimeiroAvisoUtc` = menor data entre `DH_ENVIO_AVISO_USUARIO` e os `DH_ENVIO_AVISO` dos links.

- [ ] **Step 4: Criar o `FakeAvisoStore`** (listas em memória, com a mesma semântica de `TryRenewAsync`: ele recebe a lista de usuários no construtor e altera a `DH_EXPIRACAO` dela). `TryAcquireRunLockAsync` devolve um disposable não nulo, a menos que `LockOcupado = true`.

- [ ] **Step 5: Verificar** com `dotnet build` (OK) e `dotnet run` local: a aplicação sobe, e a grid `/Users` carrega sem erro de mapeamento.

- [ ] **Step 6: Commit** — `feat: tabelas de aviso de expiração e links de renovação`

---

### Task 3: SyncWorker grava só as colunas que altera

**Files:**
- Modify: `SaseAccessManager/Services/PostgresUserStore.cs` (método novo)
- Modify: `SaseAccessManager/Worker/SyncWorker.cs:184-188`

**Interfaces:**
- Produces: `Task PostgresUserStore.UpdateSyncFields(TemporarySaseUser user)`, que grava só `DS_PERFIL_SASE`, `ST_USUARIO`, `DS_ERRO` e `DH_TENTATIVA_REMOCAO` via `ExecuteUpdateAsync`, filtrando por `ID_USUARIO_SASE`.

- [ ] **Step 1: Implementar `UpdateSyncFields`** e trocar a chamada `await store.Update(local);` do `SyncWorker` por `await store.UpdateSyncFields(local);`.

- [ ] **Step 2: Verificar manualmente no banco local.**
  1. Num usuário ativo, alterar `ds_perfil_sase` por SQL, para o sync ter o que corrigir.
  2. Disparar o sync pelo caminho que o `SyncWorker` usa para atualizar perfis (ou rodar a aplicação no horário).
  3. Antes de o sync gravar, mudar `dh_expiracao` por SQL.
  Esperado: o perfil é corrigido e `dh_expiracao` mantém o valor alterado por SQL.

- [ ] **Step 3: Commit** — `fix: sync não sobrescreve expiração alterada em paralelo`

---

### Task 4: Token de renovação

**Files:**
- Create: `SaseAccessManager/Notifications/RenewalTokenService.cs`
- Modify: `SaseAccessManager/Program.cs` (`Configure<NotificacaoOptions>(GetSection("Notificacao"))`, `AddSingleton<RenewalTokenService>()`)
- Test: `SaseAccessManager.Tests/RenewalTokenServiceTests.cs`

**Interfaces:**
- Consumes: `NotificacaoOptions` (Task 1)
- Produces: `public class RenewalTokenService(IOptions<NotificacaoOptions> o) { string Create(Guid linkId); bool TryRead(string? token, out Guid linkId); string BuildUrl(Guid linkId) /* $"{UrlBase.TrimEnd('/')}/Renovacao/{token}" */; }`

- [ ] **Step 1: Escrever os testes que falham**

```csharp
[Fact] Create_TryRead_RoundTrip()            // TryRead(Create(id)) == true, id igual
[Fact] TryRead_AssinaturaAlterada_False()
[Fact] TryRead_IdTrocadoComAssinaturaDeOutro_False()
[Fact] TryRead_Lixo_False()                  // null, "", "abc", "a.b.c"
[Fact] TryRead_ChaveDiferente_False()
[Fact] Create_ChaveMenorQue32Bytes_Lanca()   // InvalidOperationException
[Fact] Token_SoTemCaracteresUrlSafe()        // Regex ^[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+$
```

- [ ] **Step 2: Rodar** `dotnet test --filter RenewalTokenServiceTests`. Esperado: FAIL.

- [ ] **Step 3: Implementar.** Formato: `base64url(linkId.ToByteArray()) + "." + base64url(HMACSHA256(chave, linkId.ToByteArray()))`. A chave é `Convert.FromBase64String(ChaveAssinatura)`. A comparação usa `CryptographicOperations.FixedTimeEquals`. Use `Base64Url` de `System.Buffers.Text`.

- [ ] **Step 4: Rodar** os testes. Esperado: PASS.

- [ ] **Step 5: Commit** — `feat: token assinado de renovação`

---

### Task 5: Envio pelo Graph e redirecionamento em DEBUG

**Files:**
- Create: `SaseAccessManager/Notifications/Email/EmailMessage.cs`, `IEmailSender.cs`, `GraphEmailSender.cs`, `RedirectingEmailSender.cs`
- Modify: `SaseAccessManager/Program.cs` (registro com `#if DEBUG`)
- Modify: `SaseAccessManager/appsettings.json` (seção `Notificacao`, com `Habilitado: false`, `Remetente`/`UrlBase`/`ChaveAssinatura`/`EmailEquipe`: `"ENV"`, `DiasAviso: 15`, `DiasLembrete: 3`, `HoraExecucao: 8`)
- Modify: `SaseAccessManager/appsettings.Development.json` (`Notificacao: { Habilitado: true, UrlBase: "https://localhost:7016", RedirecionarPara: "adalberto.nogueira@agro.gov.br" }`)
- Test: `SaseAccessManager.Tests/RedirectingEmailSenderTests.cs`, `SaseAccessManager.Tests/Fakes/FakeEmailSender.cs`

**Interfaces:**
- Produces:
  - `public record EmailMessage(IReadOnlyList<string> To, string Subject, string HtmlBody);`
  - `public interface IEmailSender { Task SendAsync(EmailMessage message, CancellationToken ct); }` (lança exceção em caso de falha)
  - `public class RedirectingEmailSender(IEmailSender inner, IOptions<NotificacaoOptions> o) : IEmailSender`
  - `FakeEmailSender { List<EmailMessage> Sent; HashSet<string> FailFor; }`: lança `HttpRequestException` se algum destinatário estiver em `FailFor`.

- [ ] **Step 1: Escrever os testes que falham**

```csharp
[Fact] Redireciona_TrocaDestinatarios()
    // To = ["chefia@x.gov.br","outra@x.gov.br"] → inner recebe To = ["teste@x.gov.br"]
    // Subject = "[TESTE → chefia@x.gov.br, outra@x.gov.br] Assunto original"; HtmlBody inalterado
[Fact] SemRedirecionarPara_Recusa()  // RedirecionarPara vazio → InvalidOperationException; inner não chamado
```

- [ ] **Step 2: Rodar.** Esperado: FAIL.

- [ ] **Step 3: Implementar `RedirectingEmailSender`.** Rodar os testes. Esperado: PASS.

- [ ] **Step 4: Implementar `GraphEmailSender`** (registrar com `AddHttpClient`). O MSAL `IConfidentialClientApplication` é construído uma vez (singleton) a partir de `AzureAd:TenantId/ClientId/ClientSecret`, com `AcquireTokenForClient(["https://graph.microsoft.com/.default"])`. O envio é `POST https://graph.microsoft.com/v1.0/users/{Remetente}/sendMail` com `{ message: { subject, body: { contentType: "HTML", content }, toRecipients: [...] }, saveToSentItems: false }`. Sucesso = 202. Em qualquer outro status, lança exceção com o status e o corpo da resposta. Com `Remetente` vazio ou `"ENV"`, lança `InvalidOperationException`.

- [ ] **Step 5: Registrar no `Program.cs`:** em `#if DEBUG`, `IEmailSender` = `RedirectingEmailSender` envolvendo o `GraphEmailSender`; senão, só o `GraphEmailSender`.

- [ ] **Step 6: Verificar** com `dotnet build` e `dotnet test` (PASS).

- [ ] **Step 7: Commit** — `feat: envio de e-mail pelo Graph com redirecionamento em DEBUG`

---

### Task 6: Templates, NotificationService e NotificationWorker

**Files:**
- Create: `SaseAccessManager/Notifications/EmailTemplates.cs`
- Create: `SaseAccessManager/Notifications/NotificationService.cs`
- Create: `SaseAccessManager/Worker/NotificationWorker.cs`
- Modify: `SaseAccessManager/Program.cs` (`AddScoped<NotificationService>()`, `AddHostedService<NotificationWorker>()`)
- Test: `SaseAccessManager.Tests/EmailTemplatesTests.cs`, `SaseAccessManager.Tests/NotificationServiceTests.cs`

**Interfaces:**
- Consumes: `NotificationPolicy`, `BrasiliaTime` (T1), `IAvisoStore` (T2), `RenewalTokenService` (T4), `IEmailSender`, `EmailMessage` (T5)
- Produces:
  - `static class EmailTemplates {`
    - `EmailMessage AvisoChefia(TemporarySaseUser u, string chefia, string url, DateTime nowUtc, NoticeKind kind);`
    - `EmailMessage AvisoUsuario(TemporarySaseUser u, DateTime nowUtc, NoticeKind kind);`
    - `EmailMessage ConfirmacaoRenovacao(TemporarySaseUser u, IReadOnlyList<string> to, string renovador, int dias, DateTime novaExpiracaoUtc);`
    - `EmailMessage AvisoEquipe(string equipe, TemporarySaseUser u, string renovador, int dias, DateTime novaExpiracaoUtc); }`
  - `public class NotificationService { Task RunOnceAsync(IReadOnlyList<TemporarySaseUser> users, DateTime nowUtc, CancellationToken ct); }`

- [ ] **Step 1: Escrever os testes de template que falham**

```csharp
[Fact] AvisoChefia_TemLinkVpnENaoFazerNada()
    // HtmlBody contém url, "rede interna ou pela VPN", "não é necessário fazer nada"; To == [chefia]
    // Subject == $"Acesso VPN de {Nome} {Sobrenome} vence em {dd/MM/yyyy}"
[Fact] AvisoChefia_Lembrete_AssuntoComecaComLembrete()   // StartsWith("Lembrete: ")
[Fact] AvisoUsuario_NaoTemLink()                         // !HtmlBody.Contains("/Renovacao/")
[Fact] Templates_FazemEncodeDoNome()                     // NM_USUARIO = "<script>" → contém "&lt;script&gt;"
[Fact] Confirmacao_TemRenovadorEDataNova()
```

- [ ] **Step 2: Escrever os testes de serviço que falham** (`FakeAvisoStore`, `FakeEmailSender`, `RenewalTokenService` com chave de teste, `now` fixo)

```csharp
[Fact] Aviso15Dias_DuasChefiasEUsuario_TresEmailsSeparados()  // cada chefia com URL própria; usuário sem link
[Fact] SegundaExecucaoNoMesmoCiclo_NaoReenvia()
[Fact] FalhaNaChefia2_ReenviaSoParaEla()                       // FailFor chefia2 → depois remove; 2ª execução envia só chefia2
[Fact] Chefia1IgualChefia2ComCaixaDiferente_UmEmail()          // "Chefe@X.gov.br " e "chefe@x.gov.br"
[Fact] Ignora_SemChefia1_Admin_MaisDe15Dias_Expirado_Removido_CicloRenovado()
[Fact] Lembrete3Dias_MesmaUrlDoAviso()
[Fact] CriadoCom2Dias_SoAviso_NuncaLembrete()                  // rodar com now e now+1 dia
[Fact] ChefiaTrocada_NovaRecebeAviso_AntigaNaoRecebeLembrete()
[Fact] ErroDeEnvio_NaoMarcaComoEnviado()
```

- [ ] **Step 3: Rodar** `dotnet test`. Esperado: FAIL.

- [ ] **Step 4: Implementar `EmailTemplates`.** HTML simples, datas por `BrasiliaTime.Format`, texto institucional. O e-mail da chefia diz que o acesso vence em dd/mm, que ela pode renovar pelo link, que se não for necessário não precisa fazer nada, e que o link só funciona na rede interna ou pela VPN.

- [ ] **Step 5: Implementar `NotificationService.RunOnceAsync`.**
  1. Filtrar os usuários: `Active`, `!IsAdmin`, chefia 1 não vazia e `NotificationPolicy.InWindow`.
  2. Para cada usuário, chamar `GetOrCreateCycleAsync(user.ID_USUARIO_SASE, user.DH_EXPIRACAO)`. Se o ciclo já foi renovado, pular.
  3. Para cada chefia atual distinta (normalizada), fazer `GetOrCreateLinkAsync` → `Due(link datas)` → enviar com `BuildUrl(link.ID)` → `MarkLinkSentAsync`.
  4. Para o usuário, fazer `Due(ciclo datas usuário)` → enviar → `MarkUserSentAsync`.
  5. Tratar cada envio em `try/catch`, logando `ex.GetBaseException().Message` e o destinatário. Em DEBUG, logar a URL gerada.

- [ ] **Step 6: Rodar** `dotnet test`. Esperado: PASS.

- [ ] **Step 7: Implementar o `NotificationWorker`**, no padrão do `ExpirationWorker`.
  - O laço espera até a próxima `HoraExecucao` de Brasília. Em DEBUG, roda uma vez logo ao iniciar.
  - Cada execução segue esta ordem:
    1. Se `!Habilitado`, loga "desabilitado" e pula.
    2. Se `ChaveAssinatura`/`Remetente`/`UrlBase` estiverem vazios ou com `"ENV"`, loga erro e pula.
    3. Cria um escopo e faz `TryAcquireRunLockAsync`; se vier `null`, loga e pula.
    4. Chama `RunOnceAsync(await store.GetAll(), DateTime.UtcNow, ct)`.
  - Tudo fica dentro de `try/catch`, com a causa raiz no log.

- [ ] **Step 8: Verificar localmente** (seção "Como testar localmente" do spec, passos 1 a 3).
  1. No banco local, deixar um usuário com expiração em 10 dias e chefias de teste.
  2. `dotnet run`. Esperado: na caixa de teste chegam 2 ou 3 e-mails, com `[TESTE → …]` no assunto. Se o `Mail.Send` ainda não estiver liberado, o log mostra o erro do Graph e o link.
  3. Rodar de novo. Esperado: nada é reenviado.

- [ ] **Step 9: Commit** — `feat: worker de aviso de expiração às chefias`

---

### Task 7: Página de renovação

**Files:**
- Create: `SaseAccessManager/Notifications/RenewalService.cs`
- Create: `SaseAccessManager/Pages/Renovacao/Index.cshtml`, `Index.cshtml.cs`, `_ViewImports.cshtml`, `_ViewStart.cshtml` (`Layout = null`)
- Create: `SaseAccessManager/wwwroot/css/renovacao.css`
- Modify: `SaseAccessManager/Program.cs` (`AddScoped<RenewalService>()`; no bloco Release do `AddRazorPages`, `options.Conventions.AllowAnonymousToFolder("/Renovacao")`)
- Test: `SaseAccessManager.Tests/RenewalServiceTests.cs`

**Interfaces:**
- Consumes: `IAvisoStore`, `LinkContext`, `RenewOutcome` (T2); `RenewalTokenService` (T4); `IEmailSender` (T5); `EmailTemplates.ConfirmacaoRenovacao/AvisoEquipe` (T6)
- Produces:
  - `public enum RenewalStatus { Valido, LinkInvalido, JaRenovado, PrazoAlterado, AcessoEncerrado, DiasInvalidos, Renovado }`
  - `public record RenewalView(RenewalStatus Status, string? NomeCompleto = null, string? EmailUsuario = null, DateTime? ExpiracaoUtc = null, string? Renovador = null, DateTime? RenovadoEmUtc = null, int? Dias = null);`
  - `public class RenewalService { Task<RenewalView> InspectAsync(string? token, DateTime nowUtc, CancellationToken ct); Task<RenewalView> RenewAsync(string? token, int dias, DateTime nowUtc, CancellationToken ct); }`

- [ ] **Step 1: Escrever os testes que falham**

```csharp
[Fact] Inspect_TokenInvalido_LinkInvalido()
[Fact] Inspect_Valido_MostraNomeEExpiracao()
[Fact] Inspect_NaoEscreveNada()                       // fake store sem alterações; nenhum e-mail
[Fact] Inspect_UsuarioRemovidoOuExpirado_AcessoEncerrado()
[Fact] Inspect_ExpiracaoMudouDesdeOCiclo_PrazoAlterado()
[Fact] Inspect_CicloRenovado_JaRenovado_ComRenovadorEData()
[Fact] Renew_0ou366Dias_DiasInvalidos_SemEscrita()
[Fact] Renew_90Dias_SomaNaExpiracaoAtual()            // exp 10/12 → 10/03; Renovador = e-mail do link
[Fact] Renew_EnviaConfirmacaoParaChefiasEUsuario_EAvisoEquipe()
[Fact] Renew_SemEmailEquipe_NaoEnviaParaEquipe()
[Fact] Renew_SegundaVez_JaRenovado()                  // mesmo token ou o link da outra chefia
[Fact] Renew_FalhaNoEmail_AindaRetornaRenovado()
```

- [ ] **Step 2: Rodar.** Esperado: FAIL.

- [ ] **Step 3: Implementar o `RenewalService`.** Ordem de validação: token → contexto existe → ciclo renovado → usuário `Active` e `DH_EXPIRACAO > now` → `DH_EXPIRACAO == ciclo.DH_EXPIRACAO_REFERENCIA` → dias entre 1 e 365. Mapear `RenewOutcome` para `RenewalStatus`: `AlreadyRenewed` → `JaRenovado` (relendo quem renovou); `StateChanged` → reavaliar entre `AcessoEncerrado` e `PrazoAlterado`. Depois de `Renewed`, enviar as confirmações em `try/catch` e logar "{renovador} renovou {usuário} por {dias} dias até {data}".

- [ ] **Step 4: Rodar** os testes. Esperado: PASS.

- [ ] **Step 5: Implementar a página.**
  - `@page "{token}"`, `[AllowAnonymous]` e `[ValidateAntiForgeryToken]` (padrão dos Razor Pages).
  - `OnGet` → `InspectAsync`. `OnPost(int dias)` → `RenewAsync`.
  - Um único template HTML para todos os `RenewalStatus`.
  - No estado `Valido`, um formulário com os presets 30/90/180/365 (`button type=button data-days`), um input numérico de 1 a 365 e o botão "Renovar".
  - JS com `nonce="@HttpContext.Items["CSP-Nonce"]"`, só para ligar os presets ao input.
  - Mensagens:
    - `AcessoEncerrado`: "Este acesso já expirou ou foi removido. Para um novo acesso, abra um chamado no AtendeTI."
    - `PrazoAlterado`: "O prazo deste acesso já foi alterado pela equipe."
    - `JaRenovado`: "Acesso já renovado por {e-mail} em {data}."
    - `Renovado`: "Acesso renovado até {data}."
  - O CSS reaproveita o visual dos presets de `create.css`, copiando as regras sem importar o arquivo.

- [ ] **Step 6: Verificar localmente** (spec, passos 4 e 5):
  1. Abrir o link do e-mail ou do log. Esperado: a tela mostra o usuário e o formulário; recarregar não altera o banco.
  2. Renovar 30 dias. Esperado: a expiração soma 30 a partir da anterior, e chegam as confirmações e o e-mail da equipe.
  3. Abrir de novo o mesmo link e o da outra chefia. Esperado: "já renovado".
  4. Num usuário novo, alterar o prazo pela tela de edição e abrir o link. Esperado: "prazo alterado".
  5. Remover o usuário e abrir o link. Esperado: "acesso encerrado".
  6. Em dois navegadores, abrir o mesmo formulário e clicar "Renovar" nos dois. Esperado: um "renovado" e um "já renovado"; a expiração somou só uma vez.

- [ ] **Step 7: Verificar a anonimidade em Release** (`dotnet run -c Release` com AzureAd configurado). Esperado: `/Renovacao/{token}` abre sem login, e `/Users` continua exigindo login.

- [ ] **Step 8: Commit** — `feat: página de renovação pela chefia`

---

### Task 8: Indicação na grid

**Files:**
- Modify: `SaseAccessManager/Pages/Users/Index.cshtml.cs` (injetar `IAvisoStore`; `public Dictionary<Guid, CycleSummary> Ciclos` carregado no `OnGet`)
- Modify: `SaseAccessManager/Pages/Users/Index.cshtml:193-217` (célula de expiração)

**Interfaces:**
- Consumes: `IAvisoStore.GetLatestCyclesAsync`, `CycleSummary` (T2); `BrasiliaTime.Format` (T1)

- [ ] **Step 1: Na célula de expiração** de usuários não-Admin, acrescentar ao `title` do span existente a linha "Renovado por {Renovador} em {dd/MM/yyyy} (+{Dias} dias)" quando `RenovacaoUtc` existir. Senão, "Aviso enviado às chefias em {dd/MM/yyyy}" quando `PrimeiroAvisoUtc` existir. Sem filtro novo.

- [ ] **Step 2: Verificar localmente.** O usuário renovado na Task 7 mostra "Renovado por…" no tooltip; o usuário avisado e não renovado mostra "Aviso enviado…"; os demais ficam sem mudança.

- [ ] **Step 3: Commit** — `feat: tooltip de aviso e renovação na grid`

---

## Pré-requisitos de produção (fora do código, Adalberto + admin do Azure)

1. Permissão de aplicação `Mail.Send` com consentimento de admin; app restrito à caixa remetente (Application Access Policy ou RBAC for Applications).
2. Caixa compartilhada remetente criada.
3. Script 08 aplicado em produção.
4. Variáveis no container: `Notificacao__Remetente`, `Notificacao__UrlBase`, `Notificacao__ChaveAssinatura` (32 bytes aleatórios em base64), `Notificacao__EmailEquipe`. Por último, `Notificacao__Habilitado=true`.
