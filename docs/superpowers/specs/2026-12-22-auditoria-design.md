# Auditoria das operações do SAM: design

Data: 22/12/2026

## Intenção

Saber quem fez cada operação no SAM, quando e com qual resultado. Exemplos: "quem removeu essa pessoa e por quê?" e
"o que foi feito hoje?". Hoje só a renovação pela chefia guarda o autor, e a janela de logs se perde a cada reinício.

## Metas

- Gravar cada operação que muda o acesso de um usuário, inclusive as automáticas e as que falham.
- Consultar por usuário (botão **Histórico** na linha) e no geral (botão **Auditoria** no topo da lista).

## Fora do escopo

- Recuperar operações anteriores ao deploy.
- Registrar consultas, login e logout.
- Exportar para planilha, incluir no resumo do Teams, criar perfis de acesso ou uma rotina de limpeza.

## Anti-metas

- Uma falha na auditoria impedir ou desfazer uma operação.
- O histórico depender do cadastro. O SAM deixou de apagar os removidos (antes, após 90 dias), mas a auditoria não se
  apoia nisso.
- O registro poder ser editado ou apagado pelo SAM.

## Caminhos considerados

| Caminho | A favor | Contra |
|---|---|---|
| **A. O código registra cada operação (escolhido)** | Guarda a intenção, as falhas e o que só acontece no SASE | Operação nova precisa lembrar de registrar |
| B. Interceptar gravações do EF | Automático | Não vê `ExecuteUpdate` (renovação) nem remoções feitas só no SASE |
| C. Gatilho no PostgreSQL | Pega qualquer gravação | O banco não sabe quem está logado |

## O que é registrado

| Ação | Origem | Detalhes |
|---|---|---|
| Criação | Tela, lote, API | Prazo, grupos, chamado, chefias |
| Importação | Tela | Os mesmos |
| Alteração de grupos | Tela | Grupos adicionados e retirados, pelo nome |
| Alteração de dados | Tela | Antes e depois de prazo, chamado e chefias, só do que mudou |
| Remoção | Tela, API, expiração | Motivo e observação |
| Reativação | Tela | Prazo e grupos |
| Renovação | Link da chefia | Dias e nova data |
| Remoção de conta sem cadastro | Sincronização manual ou automática | Uma linha por conta removida do SASE |
| Entrada e saída do grupo do Entra | Sincronização manual ou automática | Uma linha por pessoa; nada em modo simulação |

- **Lote:** uma linha por usuário.
- **Falhas:** entram as recusas e os erros do SASE e do Entra. O que o próprio SAM barra antes disso (formulário,
  usuário já ativo, remoção de Admin) não entra. Uma
  recusa por conflito grava a mesma mensagem mostrada ao técnico.
- **Grupo do Entra dentro de criar, remover ou reativar:** faz parte da operação e não gera linha própria.
- **Grupos do SASE:** hoje a edição ignora erro do SASE ao incluir ou retirar um grupo. O comportamento não muda, mas a
  auditoria registra a falha e o grupo.
- **Edição na tela:** pode gerar duas linhas, porque grupos e dados são gravados em passos separados. Sem mudança,
  não gera linha.
- **Endpoints de administração:** ficam de fora, porque só existem na versão de desenvolvimento (`DEBUG`).

## Autor

- **Pessoa logada:** nome e e-mail da conta Microsoft. Se o login não trouxer o e-mail, fica só o nome.
- **Chefia:** e-mail da dona do link. O link identifica para quem foi enviado, não quem clicou.
- **Automático:** "Sistema", com a origem (expiração ou sincronização).

## Tabela `S_AUDITORIA`

Segue o prefixo `S_` das tabelas atuais. Script `Scripts/10_criar_auditoria.sql`, rodado pelo técnico **antes** do
deploy.

| Coluna | Tipo | Conteúdo |
|---|---|---|
| `ID_AUDITORIA` | UUID, PK | |
| `DH_OPERACAO` | TIMESTAMPTZ, obrigatória | UTC; a tela mostra o horário de Brasília |
| `TP_ACAO` | VARCHAR(40), obrigatória | Código da ação |
| `TP_ORIGEM` | VARCHAR(20), obrigatória | Tela, API, chefia, expiração ou sincronização |
| `NM_AUTOR` | VARCHAR(200), obrigatória | Nome, e-mail da chefia ou "Sistema" |
| `DS_EMAIL_AUTOR` | VARCHAR(254) | |
| `DS_EMAIL_USUARIO` | VARCHAR(254), obrigatória | Usuário afetado, em minúsculas |
| `ID_USUARIO_SASE` | UUID | Registro no SAM, se houver |
| `ST_SUCESSO` | BOOLEAN, obrigatória | |
| `DS_DETALHE` | TEXT | Texto pronto para leitura |

- **Sem chave estrangeira** para o usuário, para o histórico não depender do cadastro.
- **Índices:** `DH_OPERACAO` e (`DS_EMAIL_USUARIO`, `DH_OPERACAO`).
- **Permissões:** os dois papéis usados nos scripts recebem só `SELECT` e `INSERT`. O dono da tabela
  (`sase_access`) ainda pode alterar e apagar; se a aplicação conectar como dono, a proteção é só o código do SAM, que
  não tem essa função.
- **Dados sensíveis:** nunca gravar token, segredo ou link de renovação.

## Telas

**Histórico do usuário**, aberto por um botão na coluna Ações, em qualquer status. Busca pelo e-mail e pelo login
Microsoft equivalente (agro.gov.br → agricultura.gov.br), então junta os registros de quem foi removido e criado de novo.

```
Histórico: maria.silva@agro.gov.br
22/12/2026 14:10  Removida           João Souza   "criada com e-mail errado"
22/12/2026 13:52  Dados alterados    João Souza   Prazo: 21/01/2027 → 22/03/2027
22/12/2026 13:40  Criação recusada   João Souza   O endereço já é o login de uma conta encerrada…
```

**Auditoria geral**, aberta por um botão ao lado de Logs:

- Mais recentes primeiro, 50 por página.
- Filtros: período (padrão: últimos 30 dias), ação, resultado e busca por autor ou e-mail do usuário.
- Falhas destacadas. É aqui que se acha quem não está mais no cadastro, como contas removidas na
  sincronização e usuários apagados pela limpeza antiga.

As duas são só leitura, seguem o visual das modais atuais e ficam visíveis para todos que acessam o SAM, que não tem
perfis de acesso. A consulta exige login, como o resto do SAM (em `DEBUG` não há login).

## Falhas da auditoria

- A gravação ocorre depois da operação, com contexto de banco próprio, para não interferir no dela.
- Se falhar, a operação vale, o técnico não vê erro e o log registra a operação completa.
- Sem o script no banco, o SAM continua funcionando; as modais avisam que a auditoria está indisponível.

## A cargo de quem implementa

Nomes de classes, formato dos endpoints, textos finais das ações e o layout fino das modais.

## Verificação

- Testes para cada linha de "O que é registrado", incluindo falha, autor automático e modo simulação.
- Teste de que uma falha ao gravar a auditoria não muda o resultado da operação.
- Script e consultas testados no PostgreSQL local, e as duas modais conferidas no navegador.
