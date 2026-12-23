# Resumo diário do SAM no Teams — design

## Intenção
Pedido da chefia: todo dia à meia-noite, o SAM posta no canal da equipe no Teams
um resumo do dia anterior, para acompanhar o movimento sem abrir o sistema.

## Quando sai e qual período cobre (calendário de Brasília)
| Execução (00:05) | Período |
|---|---|
| terça a sábado | o dia anterior (segunda a sexta) |
| domingo | não envia |
| segunda | o fim de semana (sábado e domingo) |

## O que a mensagem traz
Um card "SAM – resumo de dd/MM/yyyy" (no fim de semana: "SAM – resumo do fim de
semana (dd/MM a dd/MM/yyyy)", com a data de cada movimento na linha) com quatro blocos, cada um com o total e a
lista **completa** de pessoas (sem limite):

| Bloco | Origem no banco | Por pessoa |
|---|---|---|
| Criados | `S_USUARIO_SASE.DH_CRIACAO` no dia (inclui reativações e importações, que regravam a data) | nome, e-mail, chamado, vencimento |
| Renovados pela chefia | `S_AVISO_EXPIRACAO.DH_RENOVACAO` no dia | nome, e-mail, quem renovou, dias |
| Vencidos | `ST_USUARIO` Removed/Error com `DH_TENTATIVA_REMOCAO` no dia e motivo "Removido automaticamente por expiração…" | nome, e-mail |
| Removidos | idem, com qualquer outro motivo (remoção manual) | nome, e-mail, motivo |

Dia sem movimento: o card sai igual, com "nenhuma movimentação", para mostrar
que o monitoramento está vivo.

No topo de todo card sai "Licenças ativas: N": usuários com status Ativo no SAM no momento do envio.

## Regras
- Roda às 00:05 de Brasília (`Monitoramento:HoraExecucao`, padrão 0), mesmo padrão
  de agendamento do NotificationWorker; loga o próximo horário.
- Sem tabela nova: tudo vem das colunas existentes.
- Envio por **Workflow do Teams** ("Postar em um canal quando uma solicitação de
  webhook for recebida"), payload Adaptive Card. O conector antigo "Webhook de
  entrada" está sendo desativado pela Microsoft.
- A URL é segredo: só na variável `Monitoramento__WebhookUrl` (no arquivo: "ENV").
  Sem ela, o worker loga e não envia.
- Mensagem grande demais para um card (limite ~28 KB do Teams): divide em várias
  mensagens ("parte 1/2"…), sem cortar nomes.
- Falha no envio: tenta de novo (3 vezes, com espera crescente), loga erro; nunca
  afeta o resto do SAM. Não reenvia o dia perdido.
- Config em `appsettings.Defaults.json`, seção `Monitoramento`: `Habilitado`
  (true), `HoraExecucao` (0), `WebhookUrl` ("ENV").

## Abordagens consideradas
1. **Consultar as colunas existentes (escolhida):** nada de migração; a precisão
   é suficiente para um resumo diário.
2. Tabela de eventos/auditoria gravada a cada ação: histórico exato, mas exige
   migração e mexe em todos os fluxos — desproporcional para o pedido.
3. Ler os logs em memória: perdidos a cada reinício. Descartado.

## Limitações conhecidas (aceitas)
- Quem foi removido ontem e reativado hoje antes da meia-noite aparece só como
  criado (a reativação regrava as datas).
- Não registra quem criou o usuário (não há coluna para isso); mostra o chamado.

## Não faz parte
- Envio por e-mail, outros horários, relatórios semanais, botão de reenvio.
