# Aviso às chefias antes da expiração — Design

Data: 2026-12-02 · Status: rascunho para aprovação

## Intenção

Hoje o `ExpirationWorker` remove o usuário do SASE no dia em que o acesso vence, e ninguém é avisado antes. A chefia (ou o próprio usuário) só descobre quando a VPN para de funcionar, e aí precisa abrir chamado novo no AtendeTI.

O SAM passa a avisar por e-mail as chefias cadastradas com antecedência e oferece um link para renovar o acesso sem passar pela equipe. Se a chefia não fizer nada, o acesso expira normalmente — "não renovar" é uma decisão válida, não uma falha.

## Objetivos

- Avisar as chefias 15 dias antes da expiração, com link de renovação.
- Lembrar 3 dias antes, se ninguém renovou, com o mesmo link.
- Avisar o próprio usuário (e-mail informativo, **sem** link).
- Permitir que a chefia renove por um período escolhido (presets 30/90/180/365 ou valor manual, máx. 365 dias), contado **a partir da expiração atual**.
- Confirmar a renovação por e-mail e deixar registrado quem renovou e quando.

## Não-objetivos

- Renovar acesso de quem já expirou ou foi removido (isso continua exigindo chamado no AtendeTI).
- Aviso para usuários sem chefia 1 cadastrada (o preenchimento das chefias está sendo feito à parte).
- Aviso para Admins (nunca expiram).
- Login da chefia, ou qualquer acesso dela às telas atuais do SAM.
- Coleta automática das chefias no ATENDETI/OTRS.

## Anti-objetivos (falhas mesmo que "funcione")

- **Renovar sem clique humano.** O Defender/Safe Links do Outlook abre os links dos e-mails sozinho. Abrir o link (GET) nunca pode renovar.
- **E-mail real saindo de ambiente local.** Mesmo espírito das proteções criadas depois de 11/11.
- **E-mail duplicado** (o mesmo aviso todo dia) ou aviso que some porque um envio falhou e ficou marcado como enviado.
- **O usuário conseguir renovar o próprio acesso** pelo e-mail que ele recebe.
- **Falha no envio de e-mail atrapalhar a remoção de expirados.**

## Restrições

- O SAM só é acessível na rede interna ou pela VPN. O link só funciona nessas condições, e o e-mail precisa dizer isso.
- A Enterprise App no Azure está restrita à equipe. A página de renovação precisa ficar **fora** da autenticação (anônima); a segurança dela depende só do token.
- Mudanças no Nginx dependem de outra equipe. A página nova fica no mesmo host e não deve exigir mudança no proxy.
- Em DEBUG, a autenticação OIDC/Microsoft.Identity.Web **não** é registrada (`#if !DEBUG` no `Program.cs`). O envio de e-mail precisa funcionar localmente sem ela.
- Convenção do banco: tabelas `s_*` em minúsculo, colunas com prefixos `ID_`, `DS_`, `NM_`, `DH_`, `ST_`, mapeadas por `HasColumnName` no `AppDbContext`. Alterações de banco vão como script SQL numerado (`08_...sql`).
- CSP com nonce: a página nova segue as mesmas regras (sem handlers inline, `\x40` no lugar de `@` em JS dentro de `.cshtml`).

## Abordagens consideradas

| | Abordagem | Trade-off |
|---|---|---|
| **A (escolhida)** | `NotificationWorker` novo, rodando às 8h; envio por `HttpClient` direto no endpoint `sendMail` do Graph | E-mail chega no começo do expediente; falha de e-mail isolada da remoção; sem dependência nova |
| B | Passo a mais dentro do `ExpirationWorker` (3h) | Menos código, mas mistura responsabilidades e o erro de e-mail divide o `try` com a remoção; e-mail às 3h da manhã |
| C | Igual à A, mas com o SDK `Microsoft.Graph` | SDK pesado para usar um único endpoint |

Escolhida pelo Adalberto: **A**.

## Decisões tomadas (pelo Adalberto)

- Sem chefia 1 → não envia nada para aquele usuário.
- Envio pelo Microsoft Graph (`Mail.Send`, permissão de aplicação), reaproveitando o app registration do Azure AD. O consentimento de admin é alinhado à parte.
- Roda uma vez por dia.
- Aviso aos 15 dias; lembrete aos 3 dias se ninguém renovou; mesmo link nos dois.
- Usuário com menos de 15 dias restantes (ex.: criado com 7 dias) recebe o aviso na próxima execução.
- Link com token assinado, sem login. Risco de encaminhamento aceito.
- Duração da renovação escolhida pela chefia, mesmos presets da tela de edição, máx. 1 ano. Conta a partir da expiração atual.
- Link de uso único: depois que alguém renova, nenhum link daquele ciclo vale mais.
- O token vale até a data de expiração.
- O usuário recebe cópia do aviso, mas uma versão diferente, sem link.
- Se a chefia for alterada na edição, os links já enviados continuam válidos.
- Depois da renovação, chefias e usuário recebem confirmação por e-mail, e a equipe recebe um e-mail curto dizendo que a chefia renovou e por quanto tempo.
- Em DEBUG, nenhum e-mail vai para o destinatário real: todos são redirecionados para o endereço de teste configurado (o do Adalberto, em `appsettings.Development.json`).
- Banco: tabela(s) nova(s) para avisos e links, não colunas na `s_usuario_sase`.

## Design

### Fluxo

```
08h NotificationWorker
 └─ para cada usuário Active, não-Admin, com chefia 1, expirando em ≤ 15 dias (dia de Brasília)
     ├─ obtém/cria o ciclo de aviso (chave: usuário + DH_EXPIRACAO atual)
     ├─ se ainda não mandou o aviso de 15 dias → manda (chefias com link, usuário sem link)
     └─ se faltam ≤ 3 dias, ninguém renovou e o lembrete não saiu → manda lembrete
         (chefias atuais; chefia sem link ainda ganha um link novo)

Chefia clica no link
 GET  /Renovacao/{token}  → valida token e estado; mostra usuário, expiração atual e o formulário de duração
 POST /Renovacao/{token}  → revalida; renova (expiração atual + N dias); fecha o ciclo; manda confirmações
```

### Ciclo de aviso

Um "ciclo" é um par (usuário, `DH_EXPIRACAO` vigente). Quando a expiração muda — por renovação da chefia ou por edição feita pela equipe — começa um ciclo novo, e o próximo aviso sai naturalmente quando faltarem 15 dias para a nova data.

Ao abrir um link, se a `DH_EXPIRACAO` atual do usuário não for mais a do ciclo do link, o link é recusado com a mensagem "o prazo deste acesso já foi alterado". *(Decisão minha: se a equipe já mexeu no prazo, o link antigo não deve somar mais dias por cima.)*

### Modelo de dados (script `08_criar_aviso_expiracao.sql`)

*Nomes de colunas são proposta minha, seguindo a convenção.*

**`s_aviso_expiracao`** — um registro por ciclo

| Coluna | Tipo | Observação |
|---|---|---|
| `id_aviso_expiracao` | uuid PK | |
| `id_usuario_sase` | uuid FK → `s_usuario_sase` | `ON DELETE CASCADE` (a limpeza de 90 dias apaga junto) |
| `dh_expiracao_referencia` | timestamp | a `DH_EXPIRACAO` do ciclo; único com `id_usuario_sase` |
| `dh_envio_aviso_usuario` | timestamp null | aviso informativo de 15 dias ao usuário |
| `dh_envio_lembrete_usuario` | timestamp null | lembrete de 3 dias ao usuário |
| `dh_renovacao` | timestamp null | preenchido = ciclo fechado (uso único) |
| `ds_email_renovador` | varchar(254) null | chefia que renovou |
| `nr_dias_renovacao` | int null | dias concedidos |

**`s_link_renovacao`** — um registro por chefia por ciclo

| Coluna | Tipo | Observação |
|---|---|---|
| `id_link_renovacao` | uuid PK | vai no token |
| `id_aviso_expiracao` | uuid FK | `ON DELETE CASCADE` |
| `ds_email_chefia` | varchar(254) | para quem o link foi gerado |
| `dh_criacao` | timestamp | |
| `dh_envio_aviso` | timestamp null | aviso de 15 dias entregue a esta chefia |
| `dh_envio_lembrete` | timestamp null | lembrete de 3 dias entregue a esta chefia |

As datas de envio ficam por destinatário, para que uma falha parcial seja reenviada só para quem não recebeu. O registro de quem renovou fica no ciclo. O `ds_email_chefia` do link é a identidade gravada em `ds_email_renovador`.

### Token

`token = base64url(id_link_renovacao) + "." + base64url(HMAC-SHA256(chave, id_link_renovacao))`

- A chave vem da configuração (`Notificacao__ChaveAssinatura`, variável de ambiente, mínimo de 32 bytes). Sem chave configurada, o worker não envia e registra um erro no log.
- O link pode ser gerado de novo a qualquer momento a partir do banco, então o lembrete reaproveita o mesmo link sem guardar o token.
- O e-mail não vai na URL (fica no banco, pelo ID do link).
- A comparação do HMAC usa `CryptographicOperations.FixedTimeEquals`.
- Validade = estado do banco: o link vale se o ciclo existe, não foi renovado, a `DH_EXPIRACAO` do usuário ainda é a do ciclo, o usuário está `Active` e a expiração ainda não passou.

### Página de renovação (`/Renovacao/{token}`)

- Razor Page anônima (`AllowAnonymousToFolder("/Renovacao")` ou `[AllowAnonymous]`), sem layout com menu/links do SAM.
- **GET**: mostra nome e e-mail do usuário, a expiração atual, presets 30/90/180/365 e o campo manual (1–365). Nenhuma escrita no banco.
- **POST**: antiforgery ligado. Revalida tudo, e então, numa transação com atualização condicional (`... WHERE dh_renovacao IS NULL`) para que dois cliques simultâneos não renovem duas vezes:
  - `DH_EXPIRACAO = DH_EXPIRACAO + N dias` (a partir da expiração atual);
  - fecha o ciclo (`dh_renovacao`, `ds_email_renovador`, `nr_dias_renovacao`);
  - registra no log (InMemoryLogger) quem renovou, para quem e por quantos dias.
  - Envia as confirmações depois de gravar. Falha na confirmação não desfaz a renovação; ela só fica registrada no log.
- Estados de erro com mensagens claras: link inválido; já renovado (por quem e quando); prazo alterado pela equipe; acesso já expirado ou removido ("abra um chamado no AtendeTI").
- A renovação não toca no SASE: a expiração existe só no SAM.
- **Escrita concorrente** *(decisão minha)*: `PostgresUserStore.Update` regrava a entidade inteira, e o `SyncWorker` salva usuários que leu no começo da execução. Uma renovação gravada no meio de um sync seria sobrescrita em silêncio. Por isso a renovação atualiza só `dh_expiracao` com um UPDATE pontual (`ExecuteUpdateAsync`). O `SyncWorker` também passa a atualizar só as colunas que ele altera (perfil, status, erro), em vez de chamar `Update` na entidade inteira.
- Headers de segurança e CSP iguais ao resto. `Referrer-Policy: no-referrer` nessa página para o token não vazar.

### E-mails

Todos em HTML simples, em português, montados em código com `HtmlEncoder` em todo dado variável. Remetente: caixa configurada (`Notificacao:Remetente`, de preferência uma caixa compartilhada "não responda").

| E-mail | Para | Conteúdo |
|---|---|---|
| Aviso 15 dias | cada chefia (individual, com o link dela) | usuário, data de expiração, link, "se não for necessário renovar, não faça nada", "o link só funciona na rede interna ou pela VPN" |
| Aviso 15 dias | usuário | informativo: seu acesso vence em X; sua chefia foi avisada e pode renovar; sem link |
| Lembrete 3 dias | cada chefia atual / usuário | igual ao aviso, com "lembrete" no assunto |
| Confirmação | chefias atuais + usuário | renovado por fulano até dd/mm/aaaa |
| Aviso à equipe | `Notificacao:EmailEquipe` | "fulano (chefia) renovou o acesso de X por N dias, nova expiração dd/mm/aaaa". Se a chave não estiver configurada, não envia |

Cada chefia recebe o próprio e-mail (não vão juntas no "Para"), porque o link é individual.

### Envio pelo Graph

- `IEmailSender` com uma implementação `GraphEmailSender`: `HttpClient` + `POST https://graph.microsoft.com/v1.0/users/{remetente}/sendMail`.
- O token de aplicação vem de `ConfidentialClientApplication` (MSAL, já presente como dependência do Microsoft.Identity.Web), com client credentials usando `AzureAd:TenantId/ClientId/ClientSecret`. *(Decisão minha: o `ITokenAcquisition` do Identity.Web não está registrado em DEBUG, e o MSAL direto funciona nos dois modos.)*
- **DEBUG**: um decorator `RedirectingEmailSender` troca todos os destinatários por `Notificacao:RedirecionarPara` e põe no assunto `[TESTE → destinatário original]`. Em DEBUG, se `RedirecionarPara` não estiver configurado, o envio é recusado (fail-safe), nunca enviado ao destinatário real.

### Worker

- `NotificationWorker : BackgroundService`, no mesmo padrão dos outros (escopo por execução, `try/catch` com causa raiz no log).
- Hora configurável (`Notificacao:HoraExecucao`, padrão 8), calculada no fuso de Brasília. *(O `ExpirationWorker` usa `DateTime.Now` do servidor; o worker novo não deve repetir isso.)*
- "Dias restantes" = diferença em dias de calendário de Brasília entre hoje e a `DH_EXPIRACAO`.
- Cada envio é gravado **por destinatário** e **depois** de sair com sucesso. Se falhar, nada é marcado para aquele destinatário, e a próxima execução tenta de novo só para ele.
- Lembrete: sai quando faltam ≤ 3 dias e o ciclo não foi renovado. Se o usuário entrou na janela já com ≤ 3 dias (ex.: criado com 2 dias), manda só o aviso; não manda aviso e lembrete no mesmo dia. *(Decisão minha.)*
- **Teste local**: em DEBUG, o worker roda uma vez logo ao iniciar a aplicação, além do horário normal, para não precisar esperar as 8h. *(Decisão minha.)*
- **Instância única**: a produção roda num só container (pelo que o Adalberto sabe, sem garantia). Como seguro barato, a execução pega um advisory lock do Postgres (`pg_try_advisory_lock`). Se não conseguir, outra instância já está rodando, e esta pula a execução e registra no log. *(Decisão minha.)*
- Liga/desliga por `Notificacao:Habilitado` (padrão `false`, para o deploy não começar a mandar e-mail antes do consentimento no Azure).

### Configuração (seção `Notificacao`)

| Chave | Exemplo | Origem |
|---|---|---|
| `Habilitado` | `true` | env |
| `Remetente` | `sam-nao-responda@agro.gov.br` | env |
| `UrlBase` | `https://sam.agro.gov.br` | env (montar o link) |
| `ChaveAssinatura` | base64, ≥32 bytes | env / user-secrets |
| `DiasAviso` | 15 | appsettings |
| `DiasLembrete` | 3 | appsettings |
| `HoraExecucao` | 8 | appsettings |
| `RedirecionarPara` | e-mail de teste | `appsettings.Development.json` |
| `EmailEquipe` | caixa da equipe | env |

Ambientes: só existem produção (Release) e os testes locais do Adalberto (DEBUG). Não há homologação, então o redirecionamento por `#if DEBUG` basta. O container de produção acessa `graph.microsoft.com` e `login.microsoftonline.com` direto, sem proxy.

### Tela da lista (`/Users`)

Mudança mínima *(proposta minha)*: quando o ciclo atual de um usuário tiver aviso enviado ou renovação, mostrar isso no tooltip da expiração ("Aviso enviado em dd/mm", "Renovado por fulano em dd/mm"). Sem filtro novo.

### Pré-requisitos fora do código (Adalberto + admin do Azure)

1. Permissão de aplicação `Mail.Send` no app registration, com consentimento de admin.
2. **Restringir o app à caixa remetente** (Application Access Policy ou RBAC for Applications no Exchange). Sem isso, o app pode mandar e-mail como qualquer pessoa do tenant.
3. Criar a caixa compartilhada remetente.
4. Gerar a chave de assinatura e colocá-la nas variáveis de ambiente do container.

### Como testar localmente

1. Colocar em user-secrets: `AzureAd:TenantId/ClientId/ClientSecret` (só para obter o token do Graph, porque o login continua desligado em DEBUG) e `Notificacao:ChaveAssinatura`. Em `appsettings.Development.json`: `Habilitado = true`, `UrlBase = https://localhost:<porta>`, `Remetente` e `RedirecionarPara`.
2. No banco local, deixar um usuário ativo com expiração daqui a 10 dias e chefias quaisquer.
3. Subir a aplicação. O worker roda na hora, e os e-mails das chefias e do usuário chegam todos na caixa de teste com `[TESTE → destinatário original]` no assunto.
4. Clicar no link do e-mail da chefia, renovar, e conferir a nova expiração na grid, as confirmações e o e-mail da equipe (também redirecionados).
5. Testar de novo: link já usado, expiração alterada pela tela de edição, usuário removido, e expiração em 2 dias (lembrete).

Depende de o `Mail.Send` já estar liberado no Azure. Antes disso, dá para testar tudo menos o envio: em DEBUG o link gerado é escrito no log (nunca em Release, porque o modal "Logs" mostraria tokens válidos para a equipe), e a página de renovação funciona.

## Deixado para o construtor

- Texto final dos e-mails e da página (tom institucional, em português).
- Layout da página de renovação, reaproveitando o CSS de presets do `create.css`.
- Testes: cálculo de dias restantes em Brasília, decisão de envio (aviso, lembrete, nada), validação de token, renovação concorrente.
