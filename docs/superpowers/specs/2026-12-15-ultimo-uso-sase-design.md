# Último uso do SASE na lista de usuários — design

Data: 15/12/2026

## Intenção

Saber há quanto tempo cada usuário não usa o SASE. Objetivo final: remover o acesso de quem não usa há mais de
45 dias. **Nesta etapa o SAM só mostra e filtra.** Remoção automática, e-mails e seção no resumo do Teams ficam
para depois. A decisão sobre o resumo será tomada uns 15 dias após o deploy, quando houver histórico.

## Metas

- Guardar, para cada usuário, a data do último login pelo **agent** e a data do último login pela **Microsoft
  (Entra)**. O Entra cobre o acesso pelo navegador.
- Na tela de usuários:
  - Coluna **"Último uso"**, que é a data mais recente entre as duas fontes, com ordenação.
  - Filtro **"Sem uso há +45 dias (N)"**.

## Fora do escopo (agora)

- Remover, avisar por e-mail ou incluir no resumo do Teams.
- Histórico de logins, porque guardamos só a última data de cada fonte.

## Anti-metas

- Marcar como inativo quem usa todos os dias. Por isso as duas fontes são combinadas. O agent pode manter a sessão
  por semanas sem gerar login novo no Entra, e quem usa o navegador não aparece no campo do agent.
- Apagar uma data já conhecida porque a fonte deixou de informá-la. Uma data só é substituída por outra mais
  recente.

## Restrições

- O Entra guarda os logs de entrada por só 30 dias. Isso exige licença Entra ID P1/P2; sem ela são 7 dias. Por
  isso, o filtro de 45 dias só fica confiável cerca de 15 dias depois de ligar.
- `lastVPNSuccessLoginAt` (API do Harmony SASE) não vem em todos os usuários. Quando não vem, o valor fica como
  "sem informação" e não substitui o que já está gravado.
- Colunas novas entram por script SQL numerado, executado pelo técnico (padrão de `Scripts/0N_*.sql`), sem
  migration do EF.
- Não pode haver segredo no repositório. O app do Graph é o mesmo do grupo do Entra (`EntraGroup`, client
  credentials), e o segredo já está na variável de ambiente do servidor.

## Abordagens consideradas

| | O que é | Prós / contras |
|---|---|---|
| **A — Tela de usuários (escolhida)** | Coluna "Último uso" e filtro "+45 dias" | É onde a remoção vai acontecer, seja manual hoje ou automática depois. O filtro vira a base da automação. |
| B — Resumo do Teams | Seção diária com a lista de inativos | O chefe vê sem abrir o SAM, mas a lista se repete todo dia e não leva a nenhuma ação direta. |
| C — As duas | Tela, mais a contagem no Teams | Fica para reavaliar depois de 15 dias. |

Remover automaticamente, ou avisar antes de remover, também foi considerado. O usuário escolheu "só listar por
enquanto".

## Desenho

### Banco — `Scripts/09_adicionar_ultimo_uso.sql`

```sql
ALTER TABLE s_usuario_sase
    ADD COLUMN dh_ultimo_login_agent TIMESTAMP WITH TIME ZONE NULL,   -- UTC, vindo de lastVPNSuccessLoginAt
    ADD COLUMN dh_ultimo_login_entra TIMESTAMP WITH TIME ZONE NULL;   -- UTC, último login bem-sucedido no app SASE pelo Entra
```

O script inclui `COMMENT ON COLUMN` em cada coluna. O mapeamento é feito no `AppDbContext` e no
`TemporarySaseUser`, com as propriedades `DH_ULTIMO_LOGIN_AGENT` e `DH_ULTIMO_LOGIN_ENTRA`.

**O deploy exige rodar o script antes de subir a versão nova.** Sem as colunas, o EF falha ao ler a tabela.

### Fonte 1: agent, no SyncWorker

- O SyncWorker já baixa todos os usuários do SASE (`GetAllUsersAsync`) e atualiza o perfil de cada um
  (`SyncRoles`).
- O `SaseUserDto` ganha `LastVPNSuccessLoginAt` (`DateTime?`).
- Para cada usuário local não removido, encontrado por `ID_USUARIO_PERIMETER`: se a API trouxe uma data mais
  recente que a gravada, grava a nova.
- Isso é só informação e não remove ninguém. Por isso grava também em modo DRY-RUN (*decisão minha*).

### Fonte 2: Entra, numa coleta noturna

- Componente novo que usa o `EntraGroupTokenProvider` existente.
- Consulta `GET https://graph.microsoft.com/beta/auditLogs/signIns`. A versão beta é necessária para incluir os
  logins não interativos.
- Filtro:
  - `appId eq '{SaseAppId}'`
  - `status/errorCode eq 0`
  - `createdDateTime ge {desde}`
  - `signInEventTypes` inclui `interactiveUser` e `nonInteractiveUser`
- Segue a paginação por `@odata.nextLink`.
- **Ponto de partida (`desde`):** a maior `dh_ultimo_login_entra` já gravada, menos 1 dia de folga, limitada a 30
  dias atrás. Na primeira execução não há nada gravado, então começa 30 dias atrás. Assim, se uma noite falhar, a
  seguinte recupera o período, sem guardar estado extra.
- **Agrupamento:** por `userPrincipalName` em minúsculas, guardando a maior
  `createdDateTime`. O resultado é cruzado com o `DS_EMAIL` dos usuários não removidos, convertido para o UPN do Entra por
  `EntraGroupService.MapearParaUpn` (ex.: `@agro.gov.br` → `@agricultura.gov.br`; externos ficam só com o agent),
  e cada data só é gravada se
  for mais recente que a atual.
- **Horário:** roda uma vez por noite, num worker próprio, depois do SyncWorker.
- **Em caso de 403 ou erro:** grava um log de aviso ("sem permissão AuditLog.Read.All?") e segue. A fonte do
  agent continua funcionando sozinha.
- Ao terminar, grava no log quantos logins leu e quantos usuários foram atualizados.

### Configuração — seção nova em `appsettings.Defaults.json`

```jsonc
"UltimoUso": {
  "Habilitado": true,          // liga a coleta do Entra (a do agent é sempre feita)
  "SaseAppId": "f9ad4fab-8957-479e-8a2a-682e5b445821",  // aplicativo empresarial "SASE" (ID do Aplicativo, não o ID do Objeto)
  "DiasInatividade": 45
}
```

- O appId não é segredo, então pode ficar no repositório.
- Em `appsettings.Development.json`, `Habilitado` fica `false`, seguindo o mesmo cuidado já tomado com o grupo do
  Entra.
- O log de inicialização mostra `Último uso: coleta Entra = sim/não, dias = 45`.

### Tela de usuários

- **Coluna "Último uso"**, depois de "Expira":
  - Mostra `dd/MM/yyyy` e, embaixo, "há N dias".
  - O tooltip mostra as duas datas: "Agent: dd/MM/yyyy HH:mm · Microsoft: dd/MM/yyyy HH:mm", com "—" quando
    faltar uma delas.
  - Sem nenhuma das duas, mostra "sem registro".
  - Passou do limite: o texto aparece com destaque de alerta.
- **Ordenação:** a coluna é ordenável, como "Criado" e "Expira". Quem está "sem registro" entra na ordenação pela
  data de criação.
- **Filtro "Sem uso há +45 dias (N)":**
  - Um botão alternável perto da busca, com a contagem.
  - Entra no filtro quem está Ativo, não é admin e tem a referência mais antiga que `DiasInatividade`.
  - A referência é a data mais recente entre o último uso e a criação. Assim, nem um usuário criado ontem nem um
    reativado hoje (a reativação zera a criação, mas mantém o último uso antigo) aparecem.
  - Admins ficam fora porque não podem ser removidos (*decisão minha*).

```
Email            Nome   ...  Expira      Último uso           Status
joao@agro.gov.br João   ...  10/03/2027  12/12/2026           Ativo
                                         há 3 dias
ana@agro.gov.br  Ana    ...  02/02/2027  24/10/2026 ⚠         Ativo
                                         há 52 dias
```

## Pré-requisitos (fora do código)

1. **Permissão AuditLog.Read.All** (aplicativo), com consentimento de admin, no app registration do SAM-Graph
   (ClientId `ce0349f5-…`, o mesmo do grupo do Entra).
2. **Licença Entra ID P1/P2** no tenant. Ela é necessária para ler os logs de entrada pela API.
3. ~~appId do aplicativo empresarial do SASE~~: `f9ad4fab-8957-479e-8a2a-682e5b445821` (app "SASE"). Licença P1
   confirmada no portal em 16/12/2026.
4. **Técnico roda o script 09** no banco de produção antes do deploy.

## Testes

- Leitura de `lastVPNSuccessLoginAt`: o campo presente vira data UTC, e o campo ausente vira `null`.
- Regra "só substitui por mais recente", nas duas fontes, incluindo o caso de valor `null` vindo da API.
- Coleta do Entra (HTTP falso):
  - URL e filtro corretos.
  - Paginação.
  - Agrupamento por UPN com e-mail normalizado.
  - Cálculo do `desde`: primeira execução, execução normal e limite de 30 dias.
  - 403 não derruba a rotina.
- Regra de inatividade:
  - Usa a data mais recente entre o último uso e a criação (cobre recém-criado e reativado).
  - Ignora admin e não ativo.
  - O limite vem da configuração.

## Fica a critério de quem implementar

- Nome e local exatos das classes novas.
- Horário da coleta, desde que depois do SyncWorker.
- Estilo do destaque de alerta, dentro do CSS existente e sem estilos inline (CSP).
- Atualizar o `Scripts/Dicionario_de_Dados_SAM.docx`, se o técnico usar esse arquivo.
