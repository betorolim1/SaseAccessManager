# Aviso às chefias: status e próximos passos

Atualizado em 04/12/2026. Branch: `feat/aviso-chefias` (ainda sem PR para o `main`).

Este arquivo complementa o design (`specs/2026-12-02-aviso-chefias-design.md`) e o plano
(`plans/2026-12-02-aviso-chefias.md`). Ele registra o que foi decidido e feito depois deles,
o que falta para ligar em produção e como montar o ambiente local num computador novo.

## Feito

- As 8 tarefas do plano estão implementadas: worker, Graph, token, página `/Renovacao`, script 08 e tooltip na grid.
- Os 87 testes passam, incluindo os 8 de integração com o Postgres (`SAM_TEST_DB`, ver abaixo).
- Teste ponta a ponta local sem envio real: o link aparece no log, a renovação funciona,
  o link já usado é recusado, o prazo alterado pela equipe é recusado e o token adulterado é recusado.
- Depois do plano (commit `10245af`):
  - **Trava de envios**: `Notificacao:LimiteEnviosPorExecucao` limita os avisos e lembretes por execução.
    O que passa do limite fica para a próxima execução, sem marca de envio.
    Em DEBUG vale 5 se não estiver configurado (`Program.cs`, `PostConfigure`). Em produção, sem limite por padrão.
  - **Selo na coluna "Expira em"**: só ícone, ↻ (verde, renovado) ou ✉ (azul, avisado).
    O tooltip usa o mesmo elemento e o mesmo estilo do tooltip de Grupos: quem renovou, quando e quantos dias.
    O texto nativo "Renovado por…" saiu do `title`.

## Decisões tomadas nesta etapa

- **Não agrupar por chefia.** Cada usuário gera um e-mail para cada chefia, com um link individual.
  Uma chefia com muitos subordinados vencendo no mesmo dia recebe vários e-mails. Isso é aceito.
- E-mail pedindo a chefia imediata aos usuários sem chefia: prazo de resposta **11/12/2026**.
  Fornecedores externos informam o fiscal do contrato. Quem não tiver chefia não recebe aviso.

## Falta para ligar em produção

### Azure / M365 (com o admin)
- [ ] Permissão de aplicação `Mail.Send` no App Registration do SAM, com consentimento de admin.
- [ ] Restringir o app à caixa remetente (Application Access Policy ou RBAC for Applications).
      Sem isso, o app pode enviar e-mail como qualquer caixa do tenant.
- [ ] Criar a caixa remetente (compartilhada, "não responda"). Caixa compartilhada não consome licença.

### Banco de produção (DBeaver)
- [ ] Rodar `SaseAccessManager/Scripts/08_criar_aviso_expiracao.sql`.
- [ ] Corrigir as chefias de teste antigas que apontam para o Gmail pessoal (Danielle Santos, Fabio Botelho, Katiucha Araujo):
      ```sql
      SELECT nm_usuario, nm_sobrenome, ds_email, ds_email_chefia_1, ds_email_chefia_2
      FROM s_usuario_sase
      WHERE st_usuario = 'Active'
        AND (ds_email_chefia_1 ILIKE '%gmail.com' OR ds_email_chefia_2 ILIKE '%gmail.com');
      ```

### Variáveis de ambiente do container
As de `AzureAd__*` (TenantId, ClientId, ClientSecret) já existem e são reaproveitadas pelo Graph.
- [ ] `Notificacao__Remetente`: a caixa remetente.
- [ ] `Notificacao__UrlBase`: a URL do SAM em produção (é a base do link).
- [ ] `Notificacao__ChaveAssinatura`: 32 bytes aleatórios em base64. Trocar a chave invalida os links já enviados.
- [ ] `Notificacao__EmailEquipe` (opcional): recebe um aviso a cada renovação.
- [ ] `Notificacao__LimiteEnviosPorExecucao` (opcional): por exemplo 50 no começo. Na primeira execução saem todos
      os que vencem em até 15 dias de uma vez.
- [ ] `Notificacao__Habilitado=true`: **por último**, quando todo o resto estiver pronto.

### Código e deploy
- [ ] Abrir o PR `feat/aviso-chefias` → `main`, fazer o merge e publicar pelo Jenkins.

### Testes que ainda faltam
- [ ] **Envio real pelo Graph**, depois do `Mail.Send`: local, com `AzureAd:TenantId/ClientId/ClientSecret` nos user-secrets.
      Em DEBUG tudo vai para `Notificacao:RedirecionarPara`, com `[TESTE → destinatário]` no assunto. Revisar o texto dos e-mails.
- [ ] **Página `/Renovacao` com o login ligado (Release)**. Em DEBUG a autenticação fica desligada, então isso nunca foi testado.
      O código libera a página (`AllowAnonymousToFolder("/Renovacao")` + `[AllowAnonymous]`).
      Depois do deploy, abrir um link numa janela anônima e confirmar que a página e o CSS aparecem sem pedir login da Microsoft.

## Ambiente local num computador novo

### Banco
1. Iniciar o serviço do PostgreSQL. Ligar o serviço exige PowerShell como administrador:
   `Start-Service postgresql-x64-19` (o nome muda com a versão).
2. Em `SaseAccessManager/Scripts`, rodar o 01 como `postgres` (pede a senha de instalação do Postgres):
   ```powershell
   psql -h localhost -U postgres -f 01_preparar_ambiente.sql
   ```
   Ele cria a role `sase_access` com a senha do `appsettings.json` e o banco `sase_manager`.
   **Atenção:** o script apaga o banco `sase_manager` se ele já existir.
3. Rodar do 02 ao 08 como `sase_access`, em ordem:
   ```powershell
   $env:PGPASSWORD='SaseLocal123'; Get-ChildItem 0[2-8]_*.sql | Sort-Object Name | ForEach-Object { psql -h localhost -U sase_access -d sase_manager -v ON_ERROR_STOP=1 -q -f $_.FullName }
   ```

### Configuração de Notificacao (user-secrets)
O projeto tem `UserSecretsId`. Rode no terminal, na pasta `SaseAccessManager`:
```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
dotnet user-secrets set "Notificacao:ChaveAssinatura" ([Convert]::ToBase64String($b))
dotnet user-secrets set "Notificacao:Remetente" "<sua caixa institucional>"
dotnet user-secrets set "Notificacao:UrlBase" "http://localhost:5000"
```
O `appsettings.Development.json` já liga `Habilitado` e define `RedirecionarPara`.

> **Pegadinha:** o app desktop do Claude roda isolado num contêiner do Windows. Um `dotnet user-secrets set`
> executado pelo Claude grava em `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\...`, e não no `%APPDATA%` real.
> A aplicação que você roda no seu terminal não enxerga esse arquivo. Rode os comandos de user-secrets você mesmo,
> ou copie o `secrets.json` dessa pasta para `%APPDATA%\Microsoft\UserSecrets\<UserSecretsId>\`.

### Subir e testar
```powershell
dotnet run --project SaseAccessManager --launch-profile http
```
- Em DEBUG, o worker de aviso roda logo ao iniciar. O link aparece no console e no modal **Logs**:
  `[DEBUG] Link de renovação de <usuário> para <chefia>: http://localhost:5000/Renovacao/...`
- Sem `AzureAd` configurado, o envio falha ("Falha ao enviar…"). Isso é esperado: nada fica marcado e o link aparece de novo
  na próxima vez que a aplicação subir.
- A `Sase:ApiKey` local é o texto `"ENV"`, então as chamadas ao SASE voltam com 401 e nada é lido nem alterado lá.
- Usuários de teste (e-mails `@sam-local.invalid`), com o prazo que quiser:
  ```sql
  INSERT INTO s_usuario_sase (id_usuario_sase, ds_email, nm_usuario, nm_sobrenome, dh_criacao, dh_expiracao,
    st_usuario, ds_grupo_acesso, ds_perfil_sase, ds_email_chefia_1)
  VALUES (gen_random_uuid(), 'ana.teste@sam-local.invalid', 'Ana', 'Teste', now(), now() + interval '10 days',
    'Active', '[]', 'User', 'chefia.um@sam-local.invalid');
  ```
  Para limpar: `DELETE FROM s_usuario_sase WHERE ds_email LIKE '%@sam-local.invalid';` (apaga também os avisos e links, em cascata).

### Testes automatizados
```powershell
$env:SAM_TEST_DB='Host=localhost;Port=5432;Database=sase_manager;Username=sase_access;Password=SaseLocal123'
dotnet test SaseAccessManager.Tests
```
Sem `SAM_TEST_DB`, os 8 testes de integração são pulados. Eles só criam e apagam usuários `@sam-teste.invalid`.
Com a aplicação rodando, o `bin` fica travado. Use `--artifacts-path <outra pasta>` no `dotnet test`.
